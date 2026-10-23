using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using VirtualCompany.Infrastructure.Observability;
using VirtualCompany.Application.Security;
using VirtualCompany.Application.Auth;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Finance;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyAccountingApiTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Real_approval_and_outbox_export_keeps_binding_and_reconciliation_evidence(bool ambiguous)
    {
        using var factory = new AccountingFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "accounting-export-owner"); using var owner = client;
        var companyId = company.CompanyId; var connectionId = Guid.NewGuid(); var journalId = Guid.NewGuid();
        await factory.ExecuteScopeAsync(async scope =>
        {
            using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(companyId);
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var encryption = scope.ServiceProvider.GetRequiredService<IFieldEncryptionService>();
            var actor = (await db.CompanyMemberships.SingleAsync(x => x.CompanyId == companyId)).UserId!.Value;
            var now = DateTime.UtcNow; var period = Guid.NewGuid(); var account = Guid.NewGuid(); var offset = Guid.NewGuid();
            var connection = new FortnoxConnection(connectionId, companyId, actor, now);
            connection.StoreEncryptedTokens(encryption.Encrypt(companyId, "fortnox:access_token", "controlled-access"),
                encryption.Encrypt(companyId, "fortnox:refresh_token", "controlled-refresh"), now.AddHours(2), ["companyinformation", "bookkeeping"], "controlled-tenant", now);
            db.Add(connection);
            db.FiscalPeriods.Add(new(period, companyId, "Test export period", now.AddDays(-10), now.AddDays(10)));
            db.AccountingAuthorityPeriods.Add(new(Guid.NewGuid(), companyId, DateOnly.FromDateTime(now.AddDays(-10)), null,
                AccountingAuthorityValues.InternalLedger, null, actor, "Controlled export", now));
            db.FinanceAccounts.AddRange(new FinanceAccount(account, companyId, "1930", "Bank", "asset", "SEK", 0, now),
                new FinanceAccount(offset, companyId, "3000", "Revenue", "income", "SEK", 0, now));
            db.LedgerEntries.Add(new(journalId, companyId, period, "A1", now, "posted", "Controlled journal", postingDate: DateOnly.FromDateTime(now), baseCurrency: "SEK"));
            db.LedgerEntryLines.AddRange(new LedgerEntryLine(Guid.NewGuid(), companyId, journalId, account, 100, 0, "SEK", "Debit"),
                new LedgerEntryLine(Guid.NewGuid(), companyId, journalId, offset, 0, 100, "SEK", "Credit"));
            await db.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<IOptionsMonitor<TestCompanyAccountingOptions>>().CurrentValue.FortnoxOrganisations.Add(new()
            { CompanyId = companyId, ConnectionId = connectionId, DatabaseNumber = "12345", OrganisationNumber = "TEST-ORG", EvidenceReference = "controlled-test-environment" });
        });
        var route = $"/api/test-companies/{companyId}/accounting";
        var bound = await owner.PutAsJsonAsync(route + "/binding", new BindTestCompanyAccountingRequest("fortnox", connectionId, 0));
        Assert.True(bound.IsSuccessStatusCode, await bound.Content.ReadAsStringAsync());
        var queued = await owner.PostAsJsonAsync(route + "/exports", new QueueTestCompanyAccountingExportRequest(journalId, 1));
        Assert.True(queued.IsSuccessStatusCode, await queued.Content.ReadAsStringAsync());
        var operation = (await queued.Content.ReadFromJsonAsync<TestCompanyAccountingOperationDto>())!;
        Assert.NotNull(operation.ApprovalId);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync(route + $"/exports/{operation.ExportId}/execute", null)).StatusCode);
        factory.Handler.Ambiguous = ambiguous;
        var approvalRead = await owner.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/companies/{companyId}/approvals/{operation.ApprovalId}");
        var approvalResponse = await owner.PostAsJsonAsync($"/api/companies/{companyId}/approvals/{operation.ApprovalId}/decisions",
            new { decision = "approve", stepId = approvalRead.GetProperty("steps")[0].GetProperty("id").GetGuid(), comment = "Reviewed controlled export" });
        Assert.True(approvalResponse.IsSuccessStatusCode, await approvalResponse.Content.ReadAsStringAsync() + "\n" +
            string.Join("\n", factory.Errors.Entries.Select(x => x.Exception?.ToString())));
        Assert.Equal(0, factory.Handler.Writes);
        var execute = await owner.PostAsync(route + $"/exports/{operation.ExportId}/execute", null);
        Assert.True(execute.StatusCode == HttpStatusCode.Accepted, await execute.Content.ReadAsStringAsync());
        for (var i = 0; i < 2; i++)
            await factory.ExecuteScopeAsync(async scope => await scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(default));
        var result = Assert.Single((await owner.GetFromJsonAsync<TestCompanyAccountingOperationDto[]>(route + "/operations"))!);
        Assert.True(result.Status == (ambiguous ? "reconciliation_required" : "exported"),
            System.Text.Json.JsonSerializer.Serialize(result) + "\n" + string.Join("\n", factory.ExecutionErrors.Entries.Select(x => x.Exception?.ToString())));
        if (!ambiguous) Assert.False(string.IsNullOrWhiteSpace(result.ProviderReference));
        Assert.Equal(1, factory.Handler.Writes);
        await factory.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var attempts = await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.Kind == "send").ToListAsync();
            Assert.Single(attempts);
            Assert.Equal(ambiguous ? "reconciliation_required" : "completed", attempts[0].State);
        });
    }

    private sealed class AccountingFactory : TestWebApplicationFactory
    {
        public AccountingHandler Handler { get; } = new();
        public ScopeCapturingLogger<GlobalExceptionHandler> Errors { get; } = new();
        public ScopeCapturingLogger<FortnoxOutboundActionExecutor> ExecutionErrors { get; } = new();
        public AccountingFactory() : base(TimeProvider.System, new Dictionary<string, string?> { ["TestCompanies:CreationEnabled"] = "true" }) { }
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<ILogger<GlobalExceptionHandler>>(Errors);
                services.AddSingleton<ILogger<FortnoxOutboundActionExecutor>>(ExecutionErrors);
                services.PostConfigure<FortnoxOptions>(o => { o.Enabled = true; o.ClientId = "controlled"; o.ClientSecret = "controlled"; o.RedirectUri = "https://example.invalid/callback"; });
                services.AddHttpClient(TestCompanyAccountingPolicy.MetadataClient).ConfigurePrimaryHttpMessageHandler(() => Handler);
                services.AddHttpClient<IFortnoxApiClient, FortnoxApiClient>().ConfigurePrimaryHttpMessageHandler(() => Handler);
            });
        }
    }
    private sealed class AccountingHandler : HttpMessageHandler
    {
        public int Writes; public bool Ambiguous;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"CompanyInformation\":{\"DatabaseNumber\":12345,\"OrganizationNumber\":\"TEST-ORG\"}}") });
            Writes++;
            return Task.FromResult(new HttpResponseMessage(Ambiguous ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
                { Content = new StringContent("{\"Voucher\":{\"VoucherNumber\":1,\"VoucherSeries\":\"A\",\"Year\":2026}}") });
        }
    }

    [Fact]
    public async Task Owner_reads_truthful_unavailable_capability_and_setup_cannot_authorise_unknown_provider()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "accounting-owner"); using var owner = client;
        var route = $"/api/test-companies/{company.CompanyId}/accounting";
        var setup = await owner.GetFromJsonAsync<TestCompanyAccountingSetupDto>(route);
        Assert.NotNull(setup); Assert.Single(setup.Providers); Assert.Equal("fortnox", setup.Providers[0].Provider);
        Assert.False(setup.Providers[0].Available); Assert.Null(setup.Binding);
        Assert.Empty(await owner.GetFromJsonAsync<TestCompanyAccountingOperationDto[]>(route + "/operations") ?? []);
        var unsupported = await owner.PutAsJsonAsync(route + "/binding", new BindTestCompanyAccountingRequest("unknown", Guid.NewGuid(), 0));
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        var missing = await owner.PutAsJsonAsync(route + "/binding", new BindTestCompanyAccountingRequest("fortnox", Guid.NewGuid(), 0));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("test_environment_unavailable", await missing.Content.ReadAsStringAsync());
        var export = await owner.PostAsJsonAsync(route + "/exports", new QueueTestCompanyAccountingExportRequest(Guid.NewGuid(), 0));
        Assert.Equal(HttpStatusCode.BadRequest, export.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Single(scope.ServiceProvider.GetServices<ITestCompanyProviderBindingVerifier>().Where(x => x.Provider == "fortnox"));
        Assert.Single(scope.ServiceProvider.GetServices<ITestCompanyResetParticipant>().Where(x => x.Key == "accounting-test-organisation"));
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ITestCompanyAccountingDispatcher>());
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.Empty(await db.AccountingProviderExports.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync());
        Assert.Empty(factory.Handler.Requests);
    }

    [Fact]
    public async Task Foreign_and_unauthenticated_callers_cannot_read_bind_revoke_or_queue()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "accounting-target-owner"); using var owner = client;
        using var foreign = TestCompanyProvisioningTests.Client(factory, "accounting-outsider");
        foreign.DefaultRequestHeaders.Add("X-Company-Id", company.CompanyId.ToString());
        var route = $"/api/test-companies/{company.CompanyId}/accounting";
        foreach (var response in new[] {
            await foreign.GetAsync(route), await foreign.GetAsync(route + "/operations"),
            await foreign.PutAsJsonAsync(route + "/binding", new BindTestCompanyAccountingRequest("fortnox", Guid.NewGuid(), 0)),
            await foreign.PostAsJsonAsync(route + "/binding/revoke", new RevokeTestCompanyAccountingRequest(1)),
            await foreign.PostAsJsonAsync(route + "/exports", new QueueTestCompanyAccountingExportRequest(Guid.NewGuid(), 1)),
            await foreign.PostAsync(route + $"/exports/{Guid.NewGuid()}/execute", null) })
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);
    }
}
