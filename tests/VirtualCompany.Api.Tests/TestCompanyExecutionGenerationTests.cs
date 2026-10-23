using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyExecutionGenerationTests
{
    [Fact]
    public async Task Fence_blocks_queued_population_direct_fixture_inbox_and_provider_but_retains_owner_reads()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "generation-owner"); using var owner = client;
        var run = await TestCompanyPopulationTests.QueueAsync(owner, company.CompanyId);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var actor = await OwnerAsync(db, company.CompanyId);
        var execution = scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>();
        await execution.FenceAsync(company.CompanyId, 0, actor, default);
        var failure = await Assert.ThrowsAsync<TestCompanyException>(() => scope.ServiceProvider.GetRequiredService<ITestCompanyPopulationDispatcher>()
            .ProcessAsync(new(company.CompanyId, run.Id, "finance_setup"), default));
        Assert.Equal("test_company_generation_fenced", failure.Code);
        await Assert.ThrowsAsync<TestCompanyException>(() => scope.ServiceProvider.GetRequiredService<ITestCompanyFixtureService>()
            .ApplyAsync(company.CompanyId, actor, TestCompanyPopulationTests.Request("direct"), "SEK", "finance_setup", default));
        await Assert.ThrowsAsync<TestCompanyException>(() => scope.ServiceProvider.GetRequiredService<ITestCompanySupplierBillDispatcher>()
            .ProcessAsync(new(company.CompanyId, Guid.NewGuid()), default));
        await Assert.ThrowsAsync<TestCompanyException>(() => scope.ServiceProvider.GetRequiredService<ITestCompanyCustomerInvoiceDispatcher>()
            .ProcessAsync(new(company.CompanyId, Guid.NewGuid()), default));
        await Assert.ThrowsAsync<TestCompanyException>(() => scope.ServiceProvider.GetRequiredService<ICustomerInvoiceDeliveryDispatcher>()
            .DeliverAsync(company.CompanyId, Guid.NewGuid(), default));
        await Assert.ThrowsAsync<TestCompanyException>(() => scope.ServiceProvider.GetRequiredService<IConnectedMailboxInboxScanOrchestrator>()
            .ExecuteConnectedMailboxScanAsync(new(company.CompanyId, actor, Guid.NewGuid(), MailboxProvider.Gmail), default));
        var provider = scope.ServiceProvider.GetRequiredService<IMailboxProviderRegistry>().Resolve(MailboxProvider.Gmail);
        var providerDenial = await Assert.ThrowsAsync<MailboxProviderExecutionException>(() => provider.SendReplyAsync("unused",
            new(company.CompanyId, Guid.NewGuid(), "gmail", "original", null, null, "recipient@example.invalid", null, "Test", "Body", "fenced-send"), default));
        Assert.Equal("test_company_generation_fenced", providerDenial.Code);
        Assert.Empty(factory.Handler.Requests);
        var guard = scope.ServiceProvider.GetRequiredService<ITestCompanyExternalActionGuard>();
        Assert.Equal("test_company_generation_fenced", (await guard.EvaluateDispatchAsync(company.CompanyId, TestCompanyActionKind.EmailDispatch, default)).ReasonCode);
        Assert.Empty(await db.FinanceAccounts.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync());
        var diagnostics = await owner.GetFromJsonAsync<TestCompanyExecutionDiagnosticsDto>($"/api/test-companies/{company.CompanyId}/execution");
        Assert.Equal("fenced", diagnostics!.Lifecycle);
        Assert.Empty(diagnostics.BlockingAttempts);
        Assert.Contains(diagnostics.Capabilities, x => x.Key == "fictional-services" && x.Version == 1 && x.Available);
        Assert.Contains(diagnostics.Capabilities, x => x.Key == "fictional-workshop" && x.Version == 1 && x.Available);
        Assert.NotNull(await owner.GetFromJsonAsync<TestCompanyRunDto>($"/api/test-companies/{company.CompanyId}/runs/{run.Id}"));
        Assert.True(await db.AuditEvents.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == company.CompanyId && x.Action == "company.test_execution_denied"));
    }

    [Fact]
    public async Task Inflight_fence_prevents_business_commit_and_drain_finishes_without_deleting_history()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "inflight-owner"); using var owner = client;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var actor = await OwnerAsync(db, company.CompanyId);
        var execution = scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>();
        await Assert.ThrowsAsync<TestCompanyException>(() => execution.ExecuteAsync(new(company.CompanyId, 0, actor, "inflight"), "generation", async ct =>
        {
            await execution.FenceAsync(company.CompanyId, 0, actor, ct);
            db.FinanceAccounts.Add(new FinanceAccount(Guid.NewGuid(), company.CompanyId, "BLOCK", "Blocked fixture", "asset", "SEK", 1, DateTime.UtcNow));
            await db.SaveChangesAsync(ct);
        }, default));
        db.ChangeTracker.Clear();
        Assert.Empty(await db.FinanceAccounts.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync());
        Assert.Equal("completed", (await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.CompanyId)).State);
    }

    [Fact]
    public async Task Cancellation_after_provider_entry_and_expired_reservation_require_positive_reconciliation()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "ambiguous-owner"); using var owner = client;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var actor = await OwnerAsync(db, company.CompanyId);
        var execution = scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>();
        await Assert.ThrowsAsync<OperationCanceledException>(() => execution.ExecuteAsync(new(company.CompanyId, 0, actor, "submission"), "send",
            _ => throw new OperationCanceledException(), default));
        await Assert.ThrowsAsync<TestCompanyException>(() => execution.ExecuteAsync(new(company.CompanyId, 0, actor, "submission"), "send", _ => Task.CompletedTask, default));
        db.TestCompanyExecutionAttempts.Add(new(company.CompanyId, 0, "expired-submission", "send", Guid.NewGuid(), DateTime.UtcNow.AddDays(-1)));
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<TestCompanyException>(() => execution.ExecuteAsync(new(company.CompanyId, 0, actor, "expired-submission"), "send", _ => Task.CompletedTask, default));
        await execution.FenceAsync(company.CompanyId, 0, actor, default);
        var before = await owner.GetFromJsonAsync<TestCompanyExecutionDiagnosticsDto>($"/api/test-companies/{company.CompanyId}/execution");
        Assert.True(before!.RestorationBlocked); Assert.Equal(2, before.BlockingAttempts.Count);
        await execution.ConfirmSubmissionAsync(company.CompanyId, 0, "submission", "provider-confirmed-one", default);
        await execution.ConfirmSubmissionAsync(company.CompanyId, 0, "expired-submission", "provider-confirmed-two", default);
        var after = await owner.GetFromJsonAsync<TestCompanyExecutionDiagnosticsDto>($"/api/test-companies/{company.CompanyId}/execution");
        Assert.False(after!.RestorationBlocked);
    }

    [Fact]
    public async Task Stale_generation_and_foreign_owner_are_denied_and_diagnostics_are_pure()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "stale-owner"); using var owner = client;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var actor = await OwnerAsync(db, company.CompanyId);
        var execution = scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>();
        var stale = await Assert.ThrowsAsync<TestCompanyException>(() => execution.ExecuteAsync(new(company.CompanyId, 1, actor, "stale"), "generation", _ => Task.CompletedTask, default));
        Assert.Equal("test_company_stale_generation", stale.Code);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => execution.FenceAsync(company.CompanyId, 0, Guid.NewGuid(), default));
        using var foreign = TestCompanyProvisioningTests.Client(factory, "foreign-generation-owner");
        foreign.DefaultRequestHeaders.Add("X-Company-Id", company.CompanyId.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await foreign.GetAsync($"/api/test-companies/{company.CompanyId}/execution")).StatusCode);
        var auditCount = await db.AuditEvents.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId);
        var url = $"/api/test-companies/{company.CompanyId}/execution";
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(url)).StatusCode);
        Assert.Equal(auditCount, await db.AuditEvents.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
    }

    [Fact]
    public void Legacy_job_json_remains_generation_zero_and_business_keys_preserve_legacy_identity()
    {
        var job = JsonSerializer.Deserialize<TestCompanyPopulationRequestedMessage>("{\"CompanyId\":\"00000000-0000-0000-0000-000000000001\",\"RunId\":\"00000000-0000-0000-0000-000000000002\",\"StepKey\":\"history\"}")!;
        Assert.Equal(0, job.ExecutionGeneration);
        Assert.Equal("legacy", TestCompanyExecutionContext.Key(0, "legacy"));
        Assert.Equal("generation:2:legacy", TestCompanyExecutionContext.Key(2, "legacy"));
    }

    [Fact]
    public async Task Provider_labels_do_not_enable_an_unimplemented_payment_or_accounting_adapter()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "binding-owner"); using var owner = client;
        using var scope = factory.Services.CreateScope();
        var policy = scope.ServiceProvider.GetRequiredService<ITestCompanyProviderBindingPolicy>();
        foreach (var mode in new[] { "simulated", "sandbox", "live" })
            Assert.False((await policy.EvaluateAsync(new(company.CompanyId, 0, "claimed-test-provider", Guid.NewGuid(), mode, "test-org", "claimed-binding"), default)).Allowed);
    }

    [Fact]
    public async Task Confirmed_submission_is_not_repeated_by_a_direct_provider_retry()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "confirmed-owner"); using var owner = client;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var actor = await OwnerAsync(db, company.CompanyId);
        var boundary = scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>();
        var calls = 0;
        Task Send(CancellationToken _) { calls++; return Task.CompletedTask; }
        await boundary.ExecuteAsync(new(company.CompanyId, 0, actor, "same-provider-message"), "send", Send, default);
        var denied = await Assert.ThrowsAsync<TestCompanyException>(() => boundary.ExecuteAsync(new(company.CompanyId, 0, actor, "same-provider-message"), "send", Send, default));
        Assert.Equal("test_company_submission_already_confirmed", denied.Code);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Expired_internal_lease_can_recover_but_its_original_worker_cannot_commit()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "expired-internal-owner"); using var owner = client;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var actor = await OwnerAsync(db, company.CompanyId);
        var prior = new TestCompanyExecutionAttempt(company.CompanyId, 0, "recoverable", "generation", Guid.NewGuid(), DateTime.UtcNow.AddDays(-1));
        db.TestCompanyExecutionAttempts.Add(prior); await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>().ExecuteAsync(new(company.CompanyId, 0, actor, "recoverable"),
            "generation", _ => Task.CompletedTask, default);
        using (TestCompanyExecutionContext.Enter(new(company.CompanyId, 0, actor, "recoverable"), (prior.Id, prior.OwnerToken)))
        {
            db.FinanceAccounts.Add(new FinanceAccount(Guid.NewGuid(), company.CompanyId, "OLD", "Expired worker", "asset", "SEK", 0, DateTime.UtcNow));
            var denied = await Assert.ThrowsAsync<TestCompanyException>(() => db.SaveChangesAsync());
            Assert.Equal("test_company_execution_lease_expired", denied.Code);
        }
        db.ChangeTracker.Clear();
        Assert.Empty(await db.FinanceAccounts.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync());
        Assert.Equal(2, await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId && x.State == "completed"));
        var abandoned = new TestCompanyExecutionAttempt(company.CompanyId, 0, "abandoned-inbox", "inbox", Guid.NewGuid(), DateTime.UtcNow.AddDays(-1));
        var uncertain = new TestCompanyExecutionAttempt(company.CompanyId, 0, "abandoned-send", "send", Guid.NewGuid(), DateTime.UtcNow.AddDays(-1));
        db.TestCompanyExecutionAttempts.AddRange(abandoned, uncertain); await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>().FenceAsync(company.CompanyId, 0, actor, default);
        db.ChangeTracker.Clear();
        Assert.Equal("completed", (await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().SingleAsync(x => x.Id == abandoned.Id)).State);
        Assert.Equal("started", (await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().SingleAsync(x => x.Id == uncertain.Id)).State);
    }

    private static Task<Guid> OwnerAsync(VirtualCompanyDbContext db, Guid companyId) => db.CompanyMemberships.IgnoreQueryFilters()
        .Where(x => x.CompanyId == companyId && x.Role == CompanyMembershipRole.Owner).Select(x => x.UserId!.Value).SingleAsync();
}
