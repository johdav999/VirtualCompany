using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Security;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Auditing;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Finance.Tests;

public sealed partial class VatReturnServiceTests
{
    [Fact]
    public async Task Hmrc_quarter_review_queue_receipt_is_idempotent_and_does_not_finalize_live_return()
    {
        await using var f = await Fixture.CreateAsync(british: true);
        var (service, provider, outbox) = await SandboxAsync(f);
        var period = await f.Service.CreateFilingPeriodAsync(new(f.CompanyId, "2026-Q3", new(2026, 7, 1), new(2026, 9, 30), "GBP", null, f.UserId), default);
        await f.AddSalesAsync("quarter-sale", 1000.55m, 200.11m); await f.AddPurchaseAsync("quarter-purchase", 100.15m, 20.03m);
        var vat = await f.Service.CalculateAsync(new(f.CompanyId, period.Id, null, "quarter", f.UserId), default);
        var review = await service.ReviewAsync(f.CompanyId, f.UserId, new(vat.Id, "26A3", Browser()), default);
        Assert.Equal(180.08m, review.Boxes["5"]); Assert.Equal(1000m, review.Boxes["6"]);
        var queue = new HmrcSandboxQueueRequest(vat.Id, "26A3", review.ReviewHash, true, Browser());
        var submitted = await service.QueueAsync(f.CompanyId, f.UserId, queue, default);
        Assert.Equal(submitted.Id, (await service.QueueAsync(f.CompanyId, f.UserId, queue, default)).Id);
        Assert.Single(outbox.Messages); Assert.Equal(0, provider.Posts);
        await service.DispatchAsync(f.CompanyId, submitted.Id, default);
        await service.DispatchAsync(f.CompanyId, submitted.Id, default);
        Assert.Equal(1, provider.Posts);
        var receipt = Assert.Single(await service.SubmissionsAsync(f.CompanyId, f.UserId, default));
        Assert.Equal("accepted", receipt.Status); Assert.Equal("receipt-1", receipt.ReceiptId);
        Assert.Equal("calculated", (await f.Service.GetAsync(new(f.CompanyId, vat.Id), default)).Status);
        using var payload = JsonDocument.Parse(provider.Payload!);
        Assert.Equal(180.08m, payload.RootElement.GetProperty("netVatDue").GetDecimal());
        Assert.True(payload.RootElement.GetProperty("finalised").GetBoolean());
    }

    [Fact]
    public async Task Hmrc_unknown_outcome_is_never_resent_and_reconciliation_compares_all_boxes()
    {
        await using var f = await Fixture.CreateAsync(british: true);
        var (service, provider, _) = await SandboxAsync(f); provider.Ambiguous = true;
        var vat = await QuarterAsync(f);
        var review = await service.ReviewAsync(f.CompanyId, f.UserId, new(vat.Id, "26A3", Browser()), default);
        var queued = await service.QueueAsync(f.CompanyId, f.UserId, new(vat.Id, "26A3", review.ReviewHash, true, Browser()), default);
        await service.DispatchAsync(f.CompanyId, queued.Id, default); await service.DispatchAsync(f.CompanyId, queued.Id, default);
        Assert.Equal(1, provider.Posts); Assert.Equal("reconciliation_required", (await service.SubmissionsAsync(f.CompanyId, f.UserId, default))[0].Status);
        var result = await service.ReconcileAsync(f.CompanyId, f.UserId, queued.Id, Browser(), default);
        Assert.Equal("reconciled", result.Status); Assert.Null(result.ReceiptId);
        Assert.False(HmrcSandboxEvidence.Matches(provider.Payload!, provider.Payload!.Replace("\"vatDueSales\":0", "\"vatDueSales\":1")));
    }

    [Fact]
    public async Task Hmrc_declaration_stale_review_and_foreign_company_are_blocked_before_dispatch()
    {
        await using var f = await Fixture.CreateAsync(british: true); var (service, provider, _) = await SandboxAsync(f);
        var vat = await QuarterAsync(f);
        var review = await service.ReviewAsync(f.CompanyId, f.UserId, new(vat.Id, "26A3", Browser()), default);
        var request = new HmrcSandboxQueueRequest(vat.Id, "26A3", review.ReviewHash, false, Browser());
        Assert.Equal("hmrc_declaration_required", (await Assert.ThrowsAsync<VatReturnOperationException>(() => service.QueueAsync(f.CompanyId, f.UserId, request, default))).Code);
        var queued = await service.QueueAsync(f.CompanyId, f.UserId, request with { DeclarationAccepted = true }, default);
        await f.AddSalesAsync("late-sale", 100m, 20m);
        await service.DispatchAsync(f.CompanyId, queued.Id, default);
        Assert.Equal("blocked", (await service.SubmissionsAsync(f.CompanyId, f.UserId, default))[0].Status); Assert.Equal(0, provider.Posts);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.StatusAsync(Guid.NewGuid(), f.UserId, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.QueueAsync(Guid.NewGuid(), f.UserId, request, default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.DispatchAsync(Guid.NewGuid(), queued.Id, default));
    }

    [Fact]
    public async Task Hmrc_oauth_state_is_bound_to_company_actor_and_consumed_once()
    {
        await using var f = await Fixture.CreateAsync(british: true); var (service, provider, _) = await SandboxAsync(f);
        var start = await service.ConnectAsync(f.CompanyId, f.UserId, new("123456789"), default);
        var query = new Uri(start.AuthorizationUrl).Query.TrimStart('?').Split('&').Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => Uri.UnescapeDataString(x[1]));
        Assert.StartsWith(HmrcSandboxClient.AuthorizeOrigin, start.AuthorizationUrl); Assert.Equal("S256", query["code_challenge_method"]);
        Assert.DoesNotContain("secret", start.AuthorizationUrl);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CompleteAsync(f.CompanyId, Guid.NewGuid(), new(query["state"], "code"), default));
        await Assert.ThrowsAsync<VatReturnOperationException>(() => service.CompleteAsync(f.CompanyId, f.UserId, new("wrong", "code"), default));
        Assert.True((await service.CompleteAsync(f.CompanyId, f.UserId, new(query["state"], "code"), default)).IsConnected);
        await Assert.ThrowsAsync<VatReturnOperationException>(() => service.CompleteAsync(f.CompanyId, f.UserId, new(query["state"], "code"), default));
        Assert.Equal(1, provider.Exchanges);
        Assert.NotEqual("test-access", (await f.Context.HmrcSandboxConnections.SingleAsync()).ProtectedAccessToken);
        Assert.False((await service.DisconnectAsync(f.CompanyId, f.UserId, default)).IsConnected);
    }

    private static Task<VatReturnDto> QuarterAsync(Fixture f) => QuarterCoreAsync(f);
    private static async Task<VatReturnDto> QuarterCoreAsync(Fixture f)
    {
        var period = await f.Service.CreateFilingPeriodAsync(new(f.CompanyId, "2026-Q3", new(2026, 7, 1), new(2026, 9, 30), "GBP", null, f.UserId), default);
        return await f.Service.CalculateAsync(new(f.CompanyId, period.Id, null, "quarter-empty", f.UserId), default);
    }
    private static HmrcBrowserEvidence Browser() => new() { DeviceId = Guid.NewGuid().ToString(), UserAgent = "Test browser", Timezone = "UTC+00:00", ScreenWidth = 1440, ScreenHeight = 900, WindowWidth = 1400, WindowHeight = 800, ColourDepth = 24, ScalingFactor = 1, CapturedUtc = new(2026, 8, 24, 12, 0, 0, DateTimeKind.Utc) };
    private static async Task<(HmrcSandboxService, SandboxProvider, SandboxOutbox)> SandboxAsync(Fixture f)
    {
        f.Context.Users.Add(new User(f.UserId, "pilot@example.test", "Pilot", "test", f.UserId.ToString()));
        f.Context.CompanyMemberships.Add(new CompanyMembership(Guid.NewGuid(), f.CompanyId, f.UserId, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        var connection = new HmrcSandboxConnection(f.CompanyId); connection.Begin("123456789", "hash", "verifier", f.UserId, Browser().CapturedUtc.AddMinutes(10));
        var encryption = new SandboxEncryption(); connection.ConsumeState(); connection.Connect(encryption.Encrypt(f.CompanyId, "hmrc-sandbox-access", "test-access"), Browser().CapturedUtc.AddHours(4));
        f.Context.HmrcSandboxConnections.Add(connection); await f.Context.SaveChangesAsync();
        var provider = new SandboxProvider(); var outbox = new SandboxOutbox();
        var service = new HmrcSandboxService(f.Context, new MembershipResolver(f.CompanyId, f.UserId), new CurrentUser(f.UserId), encryption, provider,
            f.Service, outbox, new AuditEventWriter(f.Context), Options.Create(new HmrcSandboxOptions { Enabled = true, ClientId = "id", ClientSecret = "secret", RedirectUri = "https://example.test/callback" }), new FixedClock(Browser().CapturedUtc));
        return (service, provider, outbox);
    }
    private sealed class SandboxEncryption : IFieldEncryptionService
    {
        public string Encrypt(Guid companyId, string purpose, string plaintext) => companyId + ":" + purpose + ":" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));
        public string Decrypt(Guid companyId, string purpose, string ciphertext) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(ciphertext[(companyId + ":" + purpose + ":").Length..]));
    }
    private sealed class SandboxOutbox : ICompanyOutboxEnqueuer
    {
        public List<object> Messages { get; } = [];
        public void Enqueue(Guid companyId, string topic, object payload, string? correlationId = null, DateTime? availableAtUtc = null, string? idempotencyKey = null, string? messageType = null, string? causationId = null, IReadOnlyDictionary<string,string?>? headers = null) => Messages.Add(payload);
    }
    private sealed class SandboxProvider : IHmrcSandboxClient
    {
        public int Posts; public int Exchanges; public bool Ambiguous; public string? Payload;
        public Task<HmrcSandboxToken> ExchangeAsync(string code, string verifier, CancellationToken ct) { Exchanges++; return Task.FromResult(new HmrcSandboxToken("test-access", 14400)); }
        public Task<IReadOnlyList<HmrcSandboxObligation>> ObligationsAsync(string token, string vrn, DateOnly from, DateOnly to, IReadOnlyDictionary<string,string> headers, CancellationToken ct) => Task.FromResult<IReadOnlyList<HmrcSandboxObligation>>([new("26A3", new(2026, 7, 1), new(2026, 9, 30), new(2026, 11, 7), "O")]);
        public Task<HmrcSandboxReceipt> SubmitAsync(string token, string vrn, string payload, IReadOnlyDictionary<string,string> headers, CancellationToken ct) { Posts++; Payload = payload; if (Ambiguous) throw new HttpRequestException("lost response"); return Task.FromResult(new HmrcSandboxReceipt("receipt-1", "bundle-1")); }
        public Task<string> RetrieveAsync(string token, string vrn, string periodKey, IReadOnlyDictionary<string,string> headers, CancellationToken ct) => Task.FromResult(Payload!);
    }
}

public sealed class HmrcSandboxClientTests
{
    [Fact]
    public void Fraud_headers_reject_stale_browser_evidence_without_inventing_public_network_facts()
    {
        var now = new DateTime(2026, 8, 24, 12, 0, 0, DateTimeKind.Utc);
        var browser = new HmrcBrowserEvidence { DeviceId = Guid.NewGuid().ToString(), UserAgent = "browser", Timezone = "UTC+01:00",
            ScreenWidth = 1440, ScreenHeight = 900, WindowWidth = 1200, WindowHeight = 800, ScalingFactor = 1, ColourDepth = 24,
            PublicIp = "127.0.0.1", PublicPort = 1234, CapturedUtc = now };
        var headers = HmrcSandboxEvidence.Headers(browser, Guid.NewGuid(), new HmrcSandboxOptions(), now);
        Assert.Equal("WEB_APP_VIA_SERVER", headers["Gov-Client-Connection-Method"]);
        Assert.DoesNotContain("Gov-Client-Public-IP", headers.Keys); Assert.DoesNotContain("Gov-Client-Multi-Factor", headers.Keys);
        browser.CapturedUtc = now.AddMinutes(-6);
        Assert.Equal("hmrc_browser_evidence_required", Assert.Throws<VatReturnOperationException>(() => HmrcSandboxEvidence.Headers(browser, Guid.NewGuid(), new(), now)).Code);
    }

    [Fact]
    public async Task Adapter_uses_only_sandbox_exact_payload_headers_and_retains_receipt()
    {
        var handler = new Handler(); var client = new HmrcSandboxClient(new HttpClient(handler), Options.Create(new HmrcSandboxOptions { Enabled = true, ClientId = "id", ClientSecret = "secret", RedirectUri = "https://example.test/callback" }));
        var receipt = await client.SubmitAsync("access", "123456789", "{\"finalised\":true}", new Dictionary<string,string> { ["Gov-Client-Connection-Method"] = "WEB_APP_VIA_SERVER" }, default);
        Assert.Equal("https://test-api.service.hmrc.gov.uk/organisations/vat/123456789/returns", handler.Uri);
        Assert.Equal("{\"finalised\":true}", handler.Body); Assert.Equal("bundle", receipt.FormBundleNumber);
        Assert.Equal("application/vnd.hmrc.1.0+json", handler.Accept);
    }
    private sealed class Handler : HttpMessageHandler
    {
        public string? Uri; public string? Body; public string? Accept;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { Uri = request.RequestUri!.AbsoluteUri; Body = await request.Content!.ReadAsStringAsync(ct); Accept = request.Headers.Accept.ToString(); return new(HttpStatusCode.Created) { Content = new StringContent("{\"formBundleNumber\":\"bundle\"}") }; }
    }
}
