using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VirtualCompany.CaptureTransport;
using VirtualCompany.Application.Marketing;

namespace VirtualCompany.Api.Controllers;

public sealed class CaptureBridgeRelay(IConfiguration configuration) : IMarketingRenderEvidenceSource
{
    private sealed class Connection(WebSocket socket)
    {
        public WebSocket Socket { get; } = socket;
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ConcurrentDictionary<Guid, Connection> connections = new();
    private static readonly JsonSerializerOptions EvidenceJson = new(JsonSerializerDefaults.Web);

    public async Task<MarketingRenderEvidence> ReadAsync(Guid companyId, Guid jobId, Guid actorId, CancellationToken ct)
    {
        var call = new CaptureCall("job-preview", jobId, Actor: actorId);
        using var buffer = new MemoryStream();
        var context = new DefaultHttpContext();
        context.Response.Body = buffer;
        var dispatch = await ForwardAsync(companyId, call, context, ct);
        ct.ThrowIfCancellationRequested();
        if (dispatch.HttpStatus == 404) throw new KeyNotFoundException();
        if (dispatch.HttpStatus == 409) throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.ExportChanged);
        if (dispatch.Outcome != CaptureDispatchOutcome.Accepted || buffer.Length is <= 0 or > 600000)
            throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.ExportUnavailable);
        buffer.Position = 0;
        try { return await JsonSerializer.DeserializeAsync<MarketingRenderEvidence>(buffer, EvidenceJson, ct)
            ?? throw new JsonException(); }
        catch (JsonException) { throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.ExportUnavailable); }
    }

    public bool CanConnect(Guid company, string? auth)
    {
        var hash = configuration[$"MarketingCapture:Workstations:{company:D}:TokenSha256"];
        if (hash?.Length != 64 || !hash.All(Uri.IsHexDigit) || auth?.StartsWith("Bearer ", StringComparison.Ordinal) != true
            || auth.Length is < 39 or > 520) return false;
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(hash), SHA256.HashData(Encoding.UTF8.GetBytes(auth[7..])));
    }

    public async Task ConnectAsync(Guid company, WebSocket socket, CancellationToken ct)
    {
        var connection = new Connection(socket);
        // A newly authenticated outbound connection can recover a half-open
        // socket left by a sleeping workstation. Its pending request reconciles by key.
        while (!connections.TryAdd(company, connection))
            if (connections.TryGetValue(company, out var previous) && connections.TryUpdate(company, connection, previous))
            {
                previous.Closed.TrySetResult();
                break;
            }
        try { await connection.Closed.Task.WaitAsync(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            connections.TryRemove(KeyValuePair.Create(company, connection));
            socket.Abort();
        }
    }

    public async Task<CaptureDispatchResult> ForwardAsync(Guid company, CaptureCall call, HttpContext context, CancellationToken ct)
    {
        if (!connections.TryGetValue(company, out var connection))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return new(CaptureDispatchOutcome.NotDispatched, context.Response.StatusCode);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(6));
        try { await connection.Gate.WaitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return new(CaptureDispatchOutcome.NotDispatched, context.Response.StatusCode);
        }
        try
        {
            var socket = connection.Socket;
            await CaptureProtocol.SendHeaderAsync(socket, call, timeout.Token);
            await CaptureProtocol.SendBodyAsync(socket, call.HasInput ? context.Request.Body : Stream.Null, call.InputLimit, timeout.Token);
            var reply = await CaptureProtocol.ReadHeaderAsync<CaptureReply>(socket, timeout.Token);
            if (reply.Status is < 200 or > 599) throw new InvalidDataException("Invalid bridge status.");
            var success = reply.Status < 300;
            if (success && reply.MediaType != (call.Operation == "video" ? "video/mp4" : "application/json"))
                throw new InvalidDataException("Invalid response type.");
            if (success && call.Operation == "video") SetVideoHeaders(call, reply, context.Response);
            context.Response.StatusCode = reply.Status;
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            if (success) context.Response.ContentType = reply.MediaType;
            var videoBytes = success && call.Operation == "video" ? reply.Bytes : null;
            var received = await CaptureProtocol.ReceiveBodyAsync(socket, success ? context.Response.Body : Stream.Null,
                videoBytes ?? call.OutputLimit, timeout.Token);
            if (videoBytes.HasValue && received != videoBytes.Value)
                throw new InvalidDataException("Incomplete video body.");
            var outcome = success ? CaptureDispatchOutcome.Accepted : reply.Status is >= 400 and < 500
                ? CaptureDispatchOutcome.Rejected : CaptureDispatchOutcome.OutcomeUnknown;
            return new(outcome, reply.Status);
        }
        catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException or JsonException or InvalidOperationException or InvalidDataException)
        {
            connection.Closed.TrySetResult();
            if (context.Response.HasStarted) context.Abort();
            else
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
            }
            return new(CaptureDispatchOutcome.OutcomeUnknown, context.Response.HasStarted ? null : context.Response.StatusCode);
        }
        finally { connection.Gate.Release(); }
    }

    private static void SetVideoHeaders(CaptureCall call, CaptureReply reply, HttpResponse response)
    {
        if (reply.Status is not (200 or 206) || reply.Bytes is not long bytes || bytes <= 0 || bytes > call.OutputLimit)
            throw new InvalidDataException("Invalid video response length.");
        if (reply.Status == 206)
        {
            if (call.Range is null || !ContentRangeHeaderValue.TryParse(reply.ContentRange, out var range) ||
                !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                range.From is not long from || range.To is not long to || range.Length is not long total ||
                total < 1 || to >= total || to < from || to - from + 1 != bytes)
                throw new InvalidDataException("Invalid video content range.");
            var requested = RangeHeaderValue.Parse(call.Range).Ranges.Single();
            long expectedFrom = requested.From ?? Math.Max(0, total - requested.To!.Value);
            long expectedTo = requested.From.HasValue && requested.To.HasValue ? Math.Min(total - 1, requested.To.Value) : total - 1;
            if (from != expectedFrom || to != expectedTo) throw new InvalidDataException("Unexpected video content range.");
            response.Headers.ContentRange = range.ToString();
        }
        response.ContentLength = bytes;
        response.Headers.AcceptRanges = "bytes";
    }
}
