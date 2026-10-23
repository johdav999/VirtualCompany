using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Security;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Finance.Tests;

public sealed class TestCompanyAccountingTests
{
    [Fact]
    public async Task Owner_binding_verifies_metadata_persists_identity_and_revokes_with_revision()
    {
        await using var f = await Fixture.Create();
        var binding = await f.Service.BindAsync(f.CompanyId, new("fortnox", f.ConnectionId, 0), default);
        Assert.Equal("12345", binding.OrganisationId); Assert.Equal(1, binding.Revision);
        Assert.Single(f.Http.Requests); Assert.Equal("GET", f.Http.Requests[0].Method);
        f.Db.ChangeTracker.Clear();
        Assert.True((await f.Service.GetAsync(f.CompanyId, default)).Binding!.Ready);
        Assert.Single(f.Http.Requests); // pure read
        await f.Service.RevokeAsync(f.CompanyId, new(1), default);
        Assert.False((await f.Service.GetAsync(f.CompanyId, default)).Binding!.Ready);
        Assert.Equal(2, (await f.Service.GetAsync(f.CompanyId, default)).Binding!.Revision);
        await Assert.ThrowsAsync<TestCompanyException>(() => f.Service.RevokeAsync(f.CompanyId, new(1), default));
    }

    [Theory]
    [InlineData("unsupported")]
    [InlineData("unapproved")]
    [InlineData("foreign")]
    [InlineData("owner")]
    [InlineData("endpoint")]
    public async Task Setup_refuses_unapproved_or_foreign_context_without_HTTP(string change)
    {
        await using var f = await Fixture.Create();
        if (change == "unapproved") f.Settings.FortnoxOrganisations.Clear();
        if (change == "owner") f.Users.Id = Guid.NewGuid();
        if (change == "endpoint") f.Options.ApiBaseUrl = "https://untrusted.invalid/3/";
        var error = await Record.ExceptionAsync(() => f.Service.BindAsync(f.CompanyId,
            new(change == "unsupported" ? "visma" : "fortnox", change == "foreign" ? Guid.NewGuid() : f.ConnectionId, 0), default));
        Assert.True(error is TestCompanyException or UnauthorizedAccessException);
        Assert.Empty(f.Http.Requests);
    }

    [Fact]
    public async Task Organisation_metadata_mismatch_cannot_create_a_binding()
    {
        await using var f = await Fixture.Create(); f.Http.Database = "999";
        var ex = await Assert.ThrowsAsync<TestCompanyException>(() => f.Bind());
        Assert.EndsWith("organisation_mismatch", ex.Code);
        Assert.Empty(await f.Db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().ToListAsync());
    }

    [Theory]
    [InlineData("credentials")]
    [InlineData("revoked")]
    [InlineData("approval")]
    [InlineData("authority")]
    [InlineData("endpoint")]
    [InlineData("foreign")]
    [InlineData("owner")]
    [InlineData("fenced")]
    [InlineData("rebound")]
    [InlineData("unapproved")]
    [InlineData("legacy")]
    [InlineData("live")]
    [InlineData("binding_provider")]
    [InlineData("operation")]
    public async Task Direct_adapter_denies_changed_context_before_HTTP(string change)
    {
        await using var f = await Fixture.Create(); await f.Bind(); await f.SeedExport(); f.Http.Requests.Clear();
        switch (change)
        {
            case "live": f.Db.Entry(await f.Db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().SingleAsync()).Property(x => x.Environment).CurrentValue = "live"; break;
            case "binding_provider": f.Db.Entry(await f.Db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().SingleAsync()).Property(x => x.Provider).CurrentValue = "unknown"; break;
            case "operation": f.Db.Entry(await f.Db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().SingleAsync()).Property(x => x.AllowedOperation).CurrentValue = "payment"; break;
            case "credentials": f.Connection.StoreRefreshedTokens("rotated", "refresh", DateTime.UtcNow.AddHours(2), null, DateTime.UtcNow); break;
            case "revoked": (await f.Db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().SingleAsync()).Revoke(); break;
            case "approval": f.Approval!.MarkRevoked(); break;
            case "authority": f.Authority.Allowed = false; break;
            case "endpoint": f.Options.ApiBaseUrl = "https://untrusted.invalid/3/"; break;
            case "owner": f.Membership.UpdateStatus(CompanyMembershipStatus.Revoked); break;
            case "fenced": f.Boundary.Fenced = true; break;
            case "rebound": await f.Service.BindAsync(f.CompanyId, new("fortnox", f.ConnectionId, 1), default); f.Http.Requests.Clear(); break;
            case "unapproved": f.Settings.FortnoxOrganisations.Clear(); break;
            case "legacy": f.Db.Remove(await f.Db.Set<TestCompanyAccountingExportIntent>().IgnoreQueryFilters().SingleAsync()); break;
        }
        await f.Db.SaveChangesAsync();
        var context = f.Context with { CompanyId = change == "foreign" ? Guid.NewGuid() : f.CompanyId };
        await Assert.ThrowsAsync<TestCompanyException>(() => f.Client().PostDirectAsync<JsonNode, JsonNode>(context, "vouchers", f.Payload, default));
        Assert.Empty(f.Http.Requests);
    }

    [Fact]
    public async Task Direct_adapter_validates_payload_and_current_metadata_then_submits_exactly_once()
    {
        await using var f = await Fixture.Create(); await f.Bind(); await f.SeedExport(); f.Http.Requests.Clear();
        await Assert.ThrowsAsync<TestCompanyException>(() => f.Client().PostDirectAsync<JsonNode, JsonNode>(f.Context, "vouchers", JsonNode.Parse("{\"changed\":true}")!, default));
        Assert.Empty(f.Http.Requests);
        var response = await f.Client().PostDirectAsync<JsonNode, JsonNode>(f.Context, "vouchers", f.Payload, default);
        Assert.NotNull(response); Assert.Equal(new[] { "GET", "POST" }, f.Http.Requests.Select(x => x.Method));
    }

    [Theory]
    [InlineData("GET", "accounts")]
    [InlineData("POST", "supplierinvoicepayments")]
    [InlineData("POST", "/vouchers")]
    [InlineData("POST", "https://untrusted.invalid/vouchers")]
    public async Task Binding_does_not_authorise_general_provider_routes(string method, string path)
    {
        await using var f = await Fixture.Create(); await f.Bind(); await f.SeedExport(); f.Http.Requests.Clear();
        await Assert.ThrowsAsync<TestCompanyException>(() => f.Policy.CheckRouteAsync(f.Context, method, path, TestCompanyAccountingPolicy.Endpoint, default));
        Assert.Empty(f.Http.Requests);
    }

    [Fact]
    public async Task Revocation_during_metadata_round_trip_blocks_the_write()
    {
        await using var f = await Fixture.Create(); await f.Bind(); await f.SeedExport(); f.Http.Requests.Clear();
        f.Http.OnMetadata = async () => { (await f.Db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().SingleAsync()).Revoke(); await f.Db.SaveChangesAsync(); };
        await Assert.ThrowsAsync<TestCompanyException>(() => f.Client().PostDirectAsync<JsonNode, JsonNode>(f.Context, "vouchers", f.Payload, default));
        Assert.Single(f.Http.Requests); Assert.Equal("GET", f.Http.Requests[0].Method);
    }

    [Fact]
    public async Task Ambiguous_submission_is_not_retried_by_HTTP_client()
    {
        await using var f = await Fixture.Create(); await f.Bind(); await f.SeedExport(); f.Http.Requests.Clear();
        f.Http.WriteStatus = HttpStatusCode.ServiceUnavailable;
        await Assert.ThrowsAsync<FortnoxApiException>(() => f.Client().PostDirectAsync<JsonNode, JsonNode>(f.Context, "vouchers", f.Payload, default));
        Assert.Equal(1, f.Http.Requests.Count(x => x.Method == "POST")); Assert.True(f.Boundary.Ambiguous);
    }

    [Fact]
    public async Task Reset_preserves_external_history_and_foreign_company_preview_does_not_leak_it()
    {
        await using var f = await Fixture.Create(); await f.Bind(); await f.SeedExport();
        var reset = new TestCompanyAccountingResetParticipant(f.Db);
        Assert.False((await reset.PreviewAsync(new(f.CompanyId, 0, f.Users.Id, "reset"), default)).Supported);
        Assert.True((await reset.PreviewAsync(new(Guid.NewGuid(), 0, f.Users.Id, "reset"), default)).Supported);
        await f.Service.RevokeAsync(f.CompanyId, new(1), default);
        await Assert.ThrowsAsync<TestCompanyException>(() => reset.RestoreAsync(new(f.CompanyId, 0, f.Users.Id, "reset"), Guid.NewGuid(), "restore", default));
        Assert.Single(await f.Db.AccountingProviderExports.IgnoreQueryFilters().ToListAsync());
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public Guid CompanyId = Guid.NewGuid(), ConnectionId = Guid.NewGuid();
        public readonly Users Users = new(); public readonly Boundary Boundary = new(); public readonly Authority Authority = new();
        public readonly TestCompanyAccountingOptions Settings = new(); public readonly FortnoxOptions Options = new() { Enabled = true, ApiMaxRetries = 3 };
        public readonly Handler Http = new(); public readonly SqliteConnection Sql = new("Data Source=:memory:;Foreign Keys=True");
        public VirtualCompanyDbContext Db = null!; public TestCompanyAccountingPolicy Policy = null!; public TestCompanyAccountingService Service = null!;
        public FortnoxConnection Connection = null!; public CompanyMembership Membership = null!; public ApprovalRequest? Approval;
        public JsonNode Payload = JsonNode.Parse("{\"Voucher\":{\"Description\":\"Controlled contract test\"}}")!;
        public FortnoxRequestContext Context = null!;
        public static async Task<Fixture> Create()
        {
            var f = new Fixture(); await f.Sql.OpenAsync();
            f.Db = new(new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlite(f.Sql).Options);
            await f.Db.Database.EnsureCreatedAsync();
            var company = new Company(f.CompanyId, "Accounting test"); company.MarkAsTestCompany();
            f.Membership = new(Guid.NewGuid(), f.CompanyId, f.Users.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active);
            f.Connection = new(f.ConnectionId, f.CompanyId, f.Users.Id, DateTime.UtcNow);
            f.Connection.StoreEncryptedTokens("access", "refresh", DateTime.UtcNow.AddHours(2), ["companyinformation", "bookkeeping"], "tenant", DateTime.UtcNow);
            f.Db.AddRange(company, new User(f.Users.Id, "owner@example.invalid", "Owner", "test", "owner"), f.Membership,
                new TestCompanyProfile(f.CompanyId, Guid.NewGuid(), f.Users.Id, "test", "hash", "{}"), f.Connection);
            await f.Db.SaveChangesAsync();
            f.Settings.FortnoxOrganisations.Add(new() { CompanyId = f.CompanyId, ConnectionId = f.ConnectionId, DatabaseNumber = "12345", OrganisationNumber = "TEST-ORG", EvidenceReference = "controlled-provider-portal-evidence" });
            f.Policy = new(f.Db, new Monitor<TestCompanyAccountingOptions>(f.Settings), new Monitor<FortnoxOptions>(f.Options), new Encryption(), new Clients(f.Http), f.Boundary, f.Authority);
            f.Service = new(f.Db, f.Users, f.Policy, f.Boundary, null!, null!, new Audit(), TimeProvider.System);
            return f;
        }
        public Task Bind() => Service.BindAsync(CompanyId, new("fortnox", ConnectionId, 0), default);
        public async Task SeedExport()
        {
            var now = DateTime.UtcNow; var period = Guid.NewGuid(); var journal = Guid.NewGuid(); var write = Guid.NewGuid(); var export = Guid.NewGuid();
            Db.FiscalPeriods.Add(new(period, CompanyId, "Period", now.AddDays(-10), now.AddDays(10)));
            Db.LedgerEntries.Add(new(journal, CompanyId, period, "A1", now, "posted", postingDate: DateOnly.FromDateTime(now)));
            Db.AccountingAuthorityPeriods.Add(new(Authority.Id, CompanyId, DateOnly.FromDateTime(now.AddDays(-10)), null, AccountingAuthorityValues.InternalLedger, null, Users.Id, "Test", now));
            Approval = ApprovalRequest.CreateForTarget(Guid.NewGuid(), CompanyId, ApprovalTargetEntityType.FinanceIntegrationWrite, write, "user", Users.Id,
                "finance_integration_write", new Dictionary<string, JsonNode?> { ["payloadHash"] = FortnoxWritePayloadSanitizer.CreatePayloadHash(Payload) }, null, null,
                [new ApprovalStepDefinition(1, ApprovalStepApproverType.Role, "Owner")]);
            Approval.ApproveCurrentStep(Approval.Steps.Single().Id, Users.Id, "Approved fixture"); Db.Add(Approval);
            var command = new FinanceIntegrationWriteCommandRecord(write, CompanyId, ConnectionId, Users.Id, "voucher_create", "POST", "vouchers", "Test database",
                "Voucher", FortnoxWritePayloadSanitizer.CreatePayloadHash(Payload), Payload.ToJsonString(), null, now);
            command.AttachApproval(Approval.Id, now); command.MarkApproved(Approval.Id, Users.Id, now); Db.Add(command);
            var e = new AccountingProviderExport(export, CompanyId, Authority.Id, journal, "fortnox", "ledger_entry", journal.ToString(), "1", "export_committed_voucher", export.ToString(), write, Users.Id, now);
            e.AttachApproval(Approval.Id, now); Db.Add(e);
            Db.Add(new TestCompanyAccountingExportIntent(await Db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().SingleAsync(), export, write, Users.Id, now, 1));
            await Db.SaveChangesAsync(); Context = new(CompanyId, ConnectionId, ApprovedApprovalId: Approval.Id, ActorUserId: Users.Id, WriteRequestId: write);
        }
        public FortnoxApiClient Client() => new(new HttpClient(Http) { BaseAddress = new(TestCompanyAccountingPolicy.Endpoint) }, new OAuth(),
            new Monitor<FortnoxOptions>(Options), NullLogger<FortnoxApiClient>.Instance, TimeProvider.System, testCompanyGuard: new Guard(Boundary), accountingTestGate: Policy);
        public async ValueTask DisposeAsync() { await Db.DisposeAsync(); await Sql.DisposeAsync(); }
    }
    private sealed class Handler : HttpMessageHandler
    {
        public List<(string Method, string Uri)> Requests = []; public string Database = "12345";
        public HttpStatusCode WriteStatus = HttpStatusCode.OK; public Func<Task>? OnMetadata;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.Method.Method, request.RequestUri!.AbsoluteUri));
            if (request.Method == HttpMethod.Get)
            {
                if (OnMetadata is not null) await OnMetadata();
                return new(HttpStatusCode.OK) { Content = new StringContent($"{{\"CompanyInformation\":{{\"DatabaseNumber\":{Database},\"OrganizationNumber\":\"TEST-ORG\"}}}}") };
            }
            return new(WriteStatus) { Content = new StringContent("{\"Voucher\":{\"VoucherNumber\":1,\"VoucherSeries\":\"A\"}}") };
        }
    }
    private sealed class Clients(Handler handler) : IHttpClientFactory { public HttpClient CreateClient(string name) => new(handler, false); }
    private sealed class Monitor<T>(T value) : IOptionsMonitor<T> { public T CurrentValue => value; public T Get(string? name) => value; public IDisposable? OnChange(Action<T, string?> listener) => null; }
    private sealed class Encryption : IFieldEncryptionService { public string Encrypt(Guid c, string p, string s) => s; public string Decrypt(Guid c, string p, string s) => s; }
    private sealed class Audit : IAuditEventWriter { public Task WriteAsync(AuditEventWriteRequest request, CancellationToken ct) => Task.CompletedTask; }
    private sealed class Users : ICurrentUserCompanyService
    {
        public Guid Id = Guid.NewGuid();
        public Task<CurrentUserDto?> GetCurrentUserAsync(CancellationToken ct) => Task.FromResult<CurrentUserDto?>(new(Id, "owner@example.invalid", "Owner", "test", "owner"));
        public Task<CurrentUserContextDto?> GetCurrentUserContextAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<CompanyMembershipDto>> GetMembershipsAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<ResolvedCompanyContextDto?> GetResolvedActiveCompanyAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<CompanyAccessDto?> GetCompanyAccessAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<CompanyDashboardEntryDto?> GetDashboardEntryAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> CanAccessCompanyAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class Authority : IAccountingAuthorityPolicy
    {
        public Guid Id = Guid.NewGuid(); public bool Allowed = true;
        public Task<AccountingAuthorityPolicyDecision> EvaluateAsync(EvaluateAccountingAuthorityQuery request, CancellationToken ct) =>
            Task.FromResult(new AccountingAuthorityPolicyDecision(request.CompanyId, request.AccountingDate, request.Operation, AccountingAuthorityValues.InternalLedger, request.ProviderKey, Id, Allowed, null, "Controlled authority"));
    }
    private sealed class Boundary : ITestCompanyExecutionBoundary
    {
        public bool Fenced, Ambiguous;
        public Task CheckAsync(Guid c, long g, CancellationToken ct) => Fenced ? Task.FromException(TestCompanyAccountingPolicy.Denied("generation_fenced")) : Task.CompletedTask;
        public async Task<T> ExecuteAsync<T>(TestCompanyExecutionEnvelope e, string kind, Func<CancellationToken, Task<T>> action, CancellationToken ct)
        { await CheckAsync(e.CompanyId, e.Generation, ct); try { return await action(ct); } catch (Exception ex) { Ambiguous = kind == "send" && ex is not TestCompanyException; throw; } }
        public async Task ExecuteAsync(TestCompanyExecutionEnvelope e, string kind, Func<CancellationToken, Task> action, CancellationToken ct) => await ExecuteAsync(e, kind, async token => { await action(token); return true; }, ct);
        public Task ConfirmSubmissionAsync(Guid c, long g, string k, string r, CancellationToken ct) => throw new NotSupportedException();
        public Task FenceAsync(Guid c, long g, Guid u, CancellationToken ct) => throw new NotSupportedException();
        public Task<TestCompanyExecutionDiagnosticsDto> GetAsync(Guid c, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class Guard(Boundary boundary) : ITestCompanyExternalActionGuard
    {
        public ITestCompanyExecutionBoundary ExecutionBoundary => boundary;
        public Task<bool> IsBlockedAsync(Guid c, CancellationToken ct) => Task.FromResult(true);
        public Task<TestCompanyActionDecision> EvaluateDispatchAsync(Guid c, TestCompanyActionKind k, CancellationToken ct) => Task.FromResult(new TestCompanyActionDecision(false, "test", "Denied"));
        public Task<TestCompanyActionDecision> EvaluateEmailAsync(TestCompanyEmailExecutionContext context, string? credential, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class OAuth : IFortnoxOAuthService
    {
        public Task<FortnoxOAuthStartResult> BuildAuthorizationUrlAsync(StartFortnoxOAuthConnectionCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<FortnoxOAuthCompletionResult> HandleCallbackAsync(CompleteFortnoxOAuthConnectionCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<FortnoxAccessTokenResult> GetValidAccessTokenAsync(RefreshFortnoxAccessTokenCommand c, CancellationToken ct) => Task.FromResult(FortnoxAccessTokenResult.Success("access", DateTime.UtcNow.AddHours(1)));
        public Task<FortnoxConnectionStatusResult> GetStatusAsync(GetFortnoxConnectionStatusQuery q, CancellationToken ct) => throw new NotSupportedException();
        public Task MarkNeedsReconnectAsync(Guid c, Guid id, string r, CancellationToken ct) => Task.CompletedTask;
    }
}
