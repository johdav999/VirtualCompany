using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Support;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportDiscordGatewayService(IServiceScopeFactory scopes, IOptionsMonitor<SupportDiscordOptions> options,
    ILogger<SupportDiscordGatewayService> logger) : BackgroundService
{
    private string? session;
    private string gateway = "wss://gateway.discord.gg/";
    private long sequence = -1;
    private long? Sequence { get { var value = Interlocked.Read(ref sequence); return value < 0 ? null : value; } }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!options.CurrentValue.Configured) { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); continue; }
            try
            {
                using var scope = scopes.CreateScope();
                await using var leader = await SupportDiscordCompanyLock.AcquireAsync(scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(), Guid.Empty, stoppingToken, 0);
                await ConnectAsync(stoppingToken); failures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (SupportDiscordException ex) when (ex.Code == "discord_busy") { }
            catch (GatewaySetupException)
            {
                session = null; Interlocked.Exchange(ref sequence, -1);
                await ReportSetupFailureAsync(stoppingToken);
                logger.LogWarning("Discord Gateway refused the app configuration. Check the bot token and Message Content intent.");
                failures = 5;
            }
            catch (GatewaySessionExpiredException) { session = null; Interlocked.Exchange(ref sequence, -1); gateway = "wss://gateway.discord.gg/"; }
            catch (Exception ex) { logger.LogWarning("Discord Gateway reconnecting; category {Category}.", ex.GetType().Name); failures = Math.Min(5, failures + 1); }
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 2 << failures)), stoppingToken);
        }
    }
    private async Task ConnectAsync(CancellationToken ct)
    {
        using var socket = new ClientWebSocket();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var sendGate = new SemaphoreSlim(1, 1);
        await socket.ConnectAsync(new Uri(gateway.TrimEnd('/') + "/?v=10&encoding=json"), ct);
        var hello = await ReadAsync(socket, ct);
        if (hello["op"]?.GetValue<int>() != 10) throw new WebSocketException("Discord did not start a Gateway session.");
        var interval = Math.Clamp(hello["d"]?["heartbeat_interval"]?.GetValue<int>() ?? 45000, 1000, 60000);
        var config = options.CurrentValue;
        await SendAsync(socket, sendGate, session is null
            ? new JsonObject { ["op"] = 2, ["d"] = new JsonObject { ["token"] = config.BotToken, ["intents"] = 33281, ["properties"] = new JsonObject { ["os"] = "windows", ["browser"] = "virtual-company", ["device"] = "virtual-company" } } }
            : new JsonObject { ["op"] = 6, ["d"] = new JsonObject { ["token"] = config.BotToken, ["session_id"] = session, ["seq"] = Sequence } }, ct);
        var acknowledged = 1;
        var heartbeat = Task.Run(async () =>
        {
            try
            {
                while (!linked.IsCancellationRequested)
                {
                    await Task.Delay(interval, linked.Token);
                    if (Interlocked.Exchange(ref acknowledged, 0) == 0) { socket.Abort(); return; }
                    await SendAsync(socket, sendGate, new JsonObject { ["op"] = 1, ["d"] = Sequence }, linked.Token);
                }
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            catch (WebSocketException) { socket.Abort(); }
        }, linked.Token);
        try
        {
            while (!ct.IsCancellationRequested && options.CurrentValue.Configured && options.CurrentValue.BotToken == config.BotToken)
            {
                var frame = await ReadAsync(socket, ct);
                var nextSequence = frame["s"]?.GetValue<long>();
                switch (frame["op"]?.GetValue<int>())
                {
                    case 11: Interlocked.Exchange(ref acknowledged, 1); break;
                    case 1: await SendAsync(socket, sendGate, new JsonObject { ["op"] = 1, ["d"] = Sequence }, ct); break;
                    case 7: return;
                    case 9:
                        if (frame["d"]?.GetValue<bool>() != true) { session = null; Interlocked.Exchange(ref sequence, -1); gateway = "wss://gateway.discord.gg/"; }
                        return;
                    case 0:
                        var name = frame["t"]?.GetValue<string>(); var data = frame["d"] as JsonObject;
                        if (data is null) break;
                        if (name == "READY")
                        {
                            session = data["session_id"]?.GetValue<string>();
                            var resume = data["resume_gateway_url"]?.GetValue<string>();
                            if (Uri.TryCreate(resume, UriKind.Absolute, out var uri) && uri.Scheme == "wss" && string.IsNullOrEmpty(uri.UserInfo) &&
                                (uri.Host == "gateway.discord.gg" || uri.Host.EndsWith(".discord.gg", StringComparison.Ordinal)) && uri.Port == 443) gateway = resume!;
                        }
                        else if (name is "MESSAGE_CREATE" or "MESSAGE_UPDATE" or "MESSAGE_DELETE" or "MESSAGE_DELETE_BULK")
                        {
                            using var scope = scopes.CreateScope();
                            await scope.ServiceProvider.GetRequiredService<ISupportDiscordProcessor>().ReceiveGatewayAsync(name, data, ct);
                        }
                        break;
                }
                // Resume only after the corresponding event is durably staged.
                if (nextSequence.HasValue) Interlocked.Exchange(ref sequence, nextSequence.Value);
            }
        }
        finally { linked.Cancel(); socket.Abort(); await heartbeat; }
    }
    private async Task ReportSetupFailureAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var companies = await db.SupportDiscordConnections.IgnoreQueryFilters().AsNoTracking().Where(x => x.Enabled).Select(x => x.CompanyId).Take(50).ToListAsync(ct);
        foreach (var company in companies)
        {
            using var companyScope = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company);
            var row = await db.SupportDiscordConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company, ct);
            row.Failed("Discord message sync is unavailable. A platform administrator must check the bot token and enable the app's Message Content intent, then refresh this connection.");
            await db.SaveChangesAsync(ct); db.ChangeTracker.Clear();
        }
    }
    private static async Task<JsonObject> ReadAsync(ClientWebSocket socket, CancellationToken ct)
    {
        using var buffer = new MemoryStream(); var bytes = new byte[8192];
        while (true)
        {
            var frame = await socket.ReceiveAsync(bytes.AsMemory(), ct);
            if (frame.MessageType == WebSocketMessageType.Close)
            {
                var code = (int?)socket.CloseStatus;
                if (code is 4004 or 4013 or 4014) throw new GatewaySetupException();
                if (code is 4007 or 4009) throw new GatewaySessionExpiredException();
                throw new WebSocketException("Discord Gateway session closed.");
            }
            if (frame.MessageType != WebSocketMessageType.Text || buffer.Length + frame.Count > 1048576) throw new WebSocketException("Discord Gateway frame was not valid.");
            buffer.Write(bytes, 0, frame.Count);
            if (frame.EndOfMessage) return JsonNode.Parse(buffer.ToArray()) as JsonObject ?? throw new WebSocketException("Discord Gateway payload was not valid.");
        }
    }
    private static async Task SendAsync(ClientWebSocket socket, SemaphoreSlim gate, JsonObject frame, CancellationToken ct)
    { await gate.WaitAsync(ct); try { await socket.SendAsync(Encoding.UTF8.GetBytes(frame.ToJsonString()).AsMemory(), WebSocketMessageType.Text, true, ct); } finally { gate.Release(); } }
    private sealed class GatewaySetupException : Exception { }
    private sealed class GatewaySessionExpiredException : Exception { }
}
