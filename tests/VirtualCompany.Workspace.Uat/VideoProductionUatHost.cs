using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Sales;
using VirtualCompany.Application.Marketing;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection.Extensions;

// Disposable composed API host with real VideoAIAgent HTTP rendering and fixture-only companies.
internal static class VideoProductionUatHost
{
    public static async Task RunAsync(string[] args)
    {
        using var factory = new VideoFactory();
        var company = Guid.Parse("71717171-7171-7171-7171-717171717171");
        var other = Guid.Parse("72727272-7272-7272-7272-727272727272");
        var brief = Guid.Parse("73737373-7373-7373-7373-737373737373");
        await factory.SeedAsync(db =>
        {
            var owner = new User(Guid.NewGuid(), "video-owner@example.com", "Video Owner", "dev-header", "video-owner");
            db.Users.Add(owner);
            foreach (var id in new[] { company, other })
            {
                var c = new Company(id, id == company ? "Prosa" : "Other company");
                c.UpdateWorkspaceProfile(c.Name, null, null, "Europe/Stockholm", "SEK", "en-GB", "SE");
                c.CompleteOnboarding(1, null, "{}");
                c.SetFinanceSeedStatus(FinanceSeedingState.Seeded, DateTime.UtcNow, DateTime.UtcNow);
                db.Companies.Add(c);
                var member = new CompanyMembership(Guid.NewGuid(), id, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active);
                db.CompanyMemberships.Add(member);
                db.CompanyResponsibilityAssignments.Add(new(Guid.NewGuid(), id, ResponsibilityArea.Marketing,
                    ResponsibilityAssignmentKind.Primary, member.Id, null, AgentAutonomyLevel.Level1, null, null));
            }
            db.MarketingContentBriefs.Add(new(brief, company, "Discover Prosa", "Write your next story", "Swedish authors", "social", "sv", "Clear", "Discover Prosa", null, null, null, owner.Id, null,
                keyMessage: "Your next story starts here"));
            if (Environment.GetEnvironmentVariable("VIDEO_PUBLICATION_UAT") == "1")
            {
                var b = db.MarketingContentBriefs.Local.Single(); b.Submit(); b.Review(true);
                var connection = Guid.NewGuid(); const string cap = "{\"actions\":[\"publish_facebook_video\"]}";
                db.MarketingChannelConnections.Add(new(connection, company, "meta", "fixture", "Fixture Meta — no external delivery", cap, $"companies/{company:N}/marketing/meta/fixture", owner.Id));
                db.MarketingChannelDestinations.Add(new(Guid.NewGuid(), company, connection, "123", "Fixture Page — no external delivery", "facebook_page", cap, null));
            }
            return Task.CompletedTask;
        });
        using var api = factory.CreateClient(new() { AllowAutoRedirect = false });
        api.DefaultRequestHeaders.Add("X-Dev-Auth-Subject", "video-owner");
        api.DefaultRequestHeaders.Add("X-Dev-Auth-Email", "video-owner@example.com");
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.Run(async context =>
        {
            if (context.Request.Path == "/_uat/video/repair-connection" && context.Request.Method == "POST" &&
                Environment.GetEnvironmentVariable("VIDEO_PUBLICATION_UAT") == "1" && context.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip))
            {
                await factory.ExecuteDbContextAsync(async db =>
                {
                    foreach (var connection in await db.MarketingChannelConnections.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync()) connection.RecordHealth(true, null);
                    await db.SaveChangesAsync();
                });
                context.Response.StatusCode = 204; return;
            }
            if (context.Request.Path == "/_uat/video/profile")
            { await Results.Ok(new { company, other, brief, realRendering = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VIDEO_RETAINED_UAT_MP4")), retainedMediaFixture = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VIDEO_RETAINED_UAT_MP4")), publicationProvider = "fixture only when VIDEO_PUBLICATION_UAT=1", database = "disposable SQLite fixture", scenario = FixtureVideoPublisher.Scenario }).ExecuteAsync(context); return; }
            using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString);
            if (context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding")) request.Content = new StreamContent(context.Request.Body);
            foreach (var header in context.Request.Headers.Where(x => !string.Equals(x.Key, "Host", StringComparison.OrdinalIgnoreCase)))
                if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()) && request.Content is not null)
                    request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            using var response = await api.SendAsync(request, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            foreach (var header in response.Headers.Concat(response.Content.Headers)) context.Response.Headers[header.Key] = header.Value.ToArray();
            context.Response.Headers.Remove("transfer-encoding");
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        });
        var worker = Task.Run(async () =>
        {
            while (!app.Lifetime.ApplicationStopping.IsCancellationRequested)
            {
                try { await factory.ExecuteScopeAsync(s => s.ServiceProvider.GetRequiredService<MarketingVideoWorker>().RunAsync(app.Lifetime.ApplicationStopping));
                    if (Environment.GetEnvironmentVariable("VIDEO_PUBLICATION_UAT") == "1") await factory.ExecuteScopeAsync(s => s.ServiceProvider.GetRequiredService<IMarketingChannelDispatchService>().DispatchDueAsync(DateTime.UtcNow, 10, app.Lifetime.ApplicationStopping)); }
                catch (OperationCanceledException) { break; }
                catch (Exception e) { Console.Error.WriteLine($"Video UAT reconciliation: {e.GetType().Name}: {e.Message}"); }
                await Task.Delay(1000, app.Lifetime.ApplicationStopping);
            }
        });
        await app.RunAsync();
        try { await worker; } catch (OperationCanceledException) { }
    }
    private sealed class VideoFactory : TestWebApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseContentRoot(Path.GetFullPath("src/VirtualCompany.Api"));
            builder.ConfigureServices(services =>
            {
                if (Environment.GetEnvironmentVariable("VIDEO_PUBLICATION_UAT") == "1")
                {
                    services.RemoveAll<IMarketingChannelPublisher>(); services.AddSingleton<IMarketingChannelPublisher, FixtureVideoPublisher>();
                    services.RemoveAll<IMarketingAssetSafetyScanner>(); services.AddSingleton<IMarketingAssetSafetyScanner, FixtureScanner>();
                    if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VIDEO_RETAINED_UAT_MP4")))
                    { services.RemoveAll<IVideoProductionClient>(); services.AddSingleton<IVideoProductionClient, RetainedVideoFixture>(); }
                }
            });
            builder.ConfigureServices(services => services.Configure<MarketingVideoOptions>(o =>
            {
                o.Enabled = true; o.AllowAiProduction = false;
                o.BaseUrl = Environment.GetEnvironmentVariable("VIDEO_PRODUCTION_UAT_URL") ?? "http://127.0.0.1:4318/";
            }));
        }
    }
}

// Disposable acceptance doubles. These registrations never run in the normal API host.
internal sealed class FixtureScanner : IMarketingAssetSafetyScanner
{
    public Task<MarketingAssetScanResult> ScanAsync(MarketingAssetScanRequest request, CancellationToken ct) => Task.FromResult(new MarketingAssetScanResult("fixture-not-security-acceptance", "fixture", "test-only", "passed", "fixture", "{}", DateTime.UtcNow));
}
internal sealed class FixtureVideoPublisher : IMarketingChannelPublisher, IMarketingVideoChannelPublisher
{
    public static string Scenario
    {
        get
        {
            var path=Environment.GetEnvironmentVariable("VIDEO_PUBLICATION_SCENARIO_FILE");
            var value=path is not null && File.Exists(path) ? File.ReadAllText(path).Trim() : "success";
            return value is "success" or "authorization_expired" or "verification_expired" or "rate_limit" or "unknown" or "processing" ? value : "unknown";
        }
    }
    public string Provider => "meta";
    public Task<MarketingChannelDispatchResult> PublishAsync(string d, string a, string p, string s, CancellationToken ct) => throw new InvalidOperationException("Fixture video only");
    public Task<MarketingChannelDispatchResult> PublishVideoAsync(string d, string c, byte[] b, string s, CancellationToken ct) => Task.FromResult(Scenario switch {
        "authorization_expired" => new MarketingChannelDispatchResult("failed",null,"reauthorization_required","Fixture credential expired; no external delivery",true),
        "rate_limit" => new MarketingChannelDispatchResult("retryable",null,"rate_limited","Fixture rate limit; no external delivery"),
        "unknown" => new MarketingChannelDispatchResult("ambiguous",null,"provider_outcome_unknown","Fixture lost upload response; no external delivery"),
        _ => new MarketingChannelDispatchResult("succeeded","fixture-video-123","fixture","Fixture accepted bytes; no external delivery") });
    public Task<MarketingChannelDispatchResult> ReconcileVideoAsync(string r, string s, CancellationToken ct) => Task.FromResult(Scenario switch {
        "verification_expired" => new MarketingChannelDispatchResult("failed",r,"reauthorization_required","Fixture verification credential expired",true),
        "processing" => new MarketingChannelDispatchResult("ambiguous",r,"video_processing","Fixture still processing"),
        _ => new MarketingChannelDispatchResult("succeeded",r,"fixture","Fixture verification; no external delivery") });
    public Task<MarketingChannelDispatchResult> ReconcileAsync(string d, string r, string s, CancellationToken ct) => ReconcileVideoAsync(r,s,ct);
}

// Replays a previously rendered acceptance artifact; does not claim to perform rendering.
internal sealed class RetainedVideoFixture : IVideoProductionClient
{
    private readonly byte[] content=File.ReadAllBytes(Environment.GetEnvironmentVariable("VIDEO_RETAINED_UAT_MP4")!);
    private readonly Dictionary<string,Guid> jobs=[];
    public Task<VideoProductionStatus> SubmitAsync(string input,string key,CancellationToken ct)
    { if(!jobs.TryGetValue(key,out var id))jobs[key]=id=Guid.NewGuid();return GetAsync(id,ct); }
    public Task<VideoProductionStatus> GetAsync(Guid id,CancellationToken ct)=>Task.FromResult(new VideoProductionStatus(id,"succeeded",100,null,
        Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(),true,"{\"technicalQaPassed\":true,\"retainedArtifactFixture\":true,\"shipReady\":false}"));
    public Task CancelAsync(Guid id,CancellationToken ct)=>Task.CompletedTask;
    public Task<byte[]> DownloadAsync(Guid id,CancellationToken ct)=>Task.FromResult(content);
}
