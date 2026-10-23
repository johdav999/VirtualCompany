using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyResetTests
{
    internal static async Task<(HttpClient Client, Guid Company, TestCompanyRunDto Run)> SetupAsync(TestWebApplicationFactory factory, string version = "fictional-services/1")
    {
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "reset-owner");
        var run = await TestCompanyPopulationTests.QueueAsync(client, company.CompanyId, TestCompanyPopulationTests.Request() with { TemplateVersion = version });
        await TestCompanyPopulationTests.DrainAsync(factory, client, run); return (client, company.CompanyId, run);
    }
    internal static string Root(Guid company) => TestCompanyPopulationTests.Root(company);
    internal static async Task<TestCompanyResetPreviewDto> SaveAsync(HttpClient client, Guid company)
    {
        var response = await client.PostAsync(Root(company) + "/reset-previews", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = (await response.Content.ReadFromJsonAsync<TestCompanyResetPreviewDto>())!;
        Assert.True(preview.Supported, string.Join(", ", preview.Blockers)); return preview;
    }
    internal static async Task<TestCompanyResetProgressDto> ConfirmAsync(HttpClient client, Guid company, TestCompanyResetPreviewDto p)
    {
        var response = await client.PostAsJsonAsync(Root(company) + "/resets", new ConfirmTestCompanyResetRequest(p.PreviewId!.Value, p.Fingerprint, true));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TestCompanyResetProgressDto>())!;
    }
    [Fact]
    public async Task Altered_completed_sample_is_not_mistaken_for_an_untouched_legacy_draft()
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await SetupAsync(factory); using var owner = client;
        await factory.SeedAsync(async db =>
        {
            var invoice = await db.FinanceInvoices.IgnoreQueryFilters().FirstAsync(x => x.CompanyId == company);
            invoice.ApplySyncedSnapshot(invoice.CounterpartyId, invoice.IssuedUtc, invoice.DueUtc, invoice.Amount, invoice.Currency,
                "draft", "unpaid", postingStatus: "draft", paidAmount: 0m);
        });
        var preview = await owner.PostAsync(Root(company) + "/reset-previews", null);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var result = (await preview.Content.ReadFromJsonAsync<TestCompanyResetPreviewDto>())!;
        Assert.False(result.Supported);
        Assert.Contains(result.Blockers, x => x.StartsWith("immutable_finance_dependency:finance_invoice:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("fictional-services/1", 5)]
    [InlineData("fictional-workshop/1", 8)]
    public async Task Real_baseline_and_document_reset_preserves_owner_settings_audit_and_retires_old_links(string version, int history)
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, baseline) = await SetupAsync(factory, version); using var owner = client;
        var oldInvoice = await factory.ExecuteDbContextAsync(db => db.FinanceInvoices.IgnoreQueryFilters().Where(x => x.CompanyId == company).Select(x => x.Id).FirstAsync());
        var oldDocument = await factory.ExecuteDbContextAsync(db => db.CompanyKnowledgeDocuments.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company));
        var settings = await factory.ExecuteDbContextAsync(async db => JsonSerializer.Serialize((await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == company)).Settings));
        var auditCount = await factory.ExecuteDbContextAsync(db => db.AuditEvents.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company));
        var p = await SaveAsync(owner, company); var result = await ConfirmAsync(owner, company, p);
        Assert.Equal("completed", result.State); Assert.Equal(6, result.CompletedStages); Assert.Equal(1, result.TargetGeneration);
        Assert.Equal(result.Id, (await ConfirmAsync(owner, company, p)).Id);
        var retainedRun = (await owner.GetFromJsonAsync<TestCompanyRunDto>(Root(company) + $"/runs/{baseline.Id}"))!;
        Assert.All(retainedRun.Steps.SelectMany(x => x.Records), r => { Assert.False(r.Available); Assert.Equal(result.Id, r.RetiredByResetId); });
        await factory.SeedAsync(async db =>
        {
            var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company);
            Assert.Equal(1, profile.ExecutionGeneration); Assert.Equal("active", profile.ExecutionLifecycle); Assert.Null(profile.ActiveResetId);
            Assert.Equal(settings, JsonSerializer.Serialize((await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == company)).Settings));
            Assert.Equal(history, await db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company));
            Assert.False(await db.FinanceInvoices.IgnoreQueryFilters().AnyAsync(x => x.Id == oldInvoice));
            Assert.False(await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().AnyAsync(x => x.Id == oldDocument.Id));
            Assert.Single(await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync());
            Assert.Equal(2, await db.TestCompanyRuns.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company && x.Kind == "population" && x.IsBaseline && x.Status == "completed"));
            Assert.True(await db.AuditEvents.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company) > auditCount);
            Assert.True(await db.TestCompanyRunRecords.IgnoreQueryFilters().AnyAsync(x => x.RunId == baseline.Id && x.RecordId == oldInvoice));
        });
        await factory.ExecuteScopeAsync(async s => { await using var retained = await s.ServiceProvider.GetRequiredService<ICompanyDocumentStorage>().OpenReadAsync(oldDocument.StorageKey, default); Assert.True(retained.Length > 0); });
        var oldRead = await owner.GetAsync($"/internal/companies/{company}/finance/invoices/{oldInvoice}");
        Assert.Equal(HttpStatusCode.NotFound, oldRead.StatusCode);
        // A second reset is meaningful and reuses the newly completed immutable baseline.
        var again = await ConfirmAsync(owner, company, await SaveAsync(owner, company)); Assert.Equal(2, again.TargetGeneration); Assert.Equal("completed", again.State);
    }
    [Fact]
    public async Task Preview_is_pure_confirmation_is_explicit_and_changed_snapshot_never_fences_or_deletes()
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await SetupAsync(factory); using var owner = client;
        var before = await factory.ExecuteDbContextAsync(db => db.AuditEvents.IgnoreQueryFilters().CountAsync());
        var p = (await owner.GetFromJsonAsync<TestCompanyResetPreviewDto>(Root(company) + "/reset-preview"))!;
        Assert.True(p.Supported, string.Join(", ", p.Blockers)); Assert.Null(p.PreviewId);
        Assert.Equal(before, await factory.ExecuteDbContextAsync(db => db.AuditEvents.IgnoreQueryFilters().CountAsync()));
        Assert.Equal(0, await factory.ExecuteDbContextAsync(db => db.TestCompanyResetPreviews.IgnoreQueryFilters().CountAsync()));
        p = await SaveAsync(owner, company);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(company) + "/resets", new ConfirmTestCompanyResetRequest(p.PreviewId!.Value, p.Fingerprint, false))).StatusCode);
        await factory.SeedAsync(async db => { (await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == company)).Rename("Changed after preview"); await db.SaveChangesAsync(); });
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(company) + "/resets", new ConfirmTestCompanyResetRequest(p.PreviewId.Value, p.Fingerprint, true))).StatusCode);
        Assert.Equal("active", await factory.ExecuteDbContextAsync(async db => (await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company)).ExecutionLifecycle));
        Assert.Equal(5, await factory.ExecuteDbContextAsync(db => db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company)));
    }
    [Theory]
    [InlineData("manual")]
    [InlineData("issued")]
    [InlineData("ambiguous")]
    [InlineData("unknown")]
    public async Task Unsupported_dependencies_block_before_any_changes(string dependency)
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await SetupAsync(factory); using var owner = client;
        await factory.SeedAsync(async db =>
        {
            if (dependency == "manual") db.FinanceAccounts.Add(new(Guid.NewGuid(), company, "MANUAL", "Manual cash", "asset", "SEK", 0, DateTime.UtcNow));
            if (dependency == "issued") { var i = await db.FinanceInvoices.IgnoreQueryFilters().FirstAsync(x => x.CompanyId == company); db.Entry(i).Property(x => x.Status).CurrentValue = "issued"; }
            if (dependency == "ambiguous") { var a = new TestCompanyExecutionAttempt(company, 0, "unresolved-send", "send", Guid.NewGuid(), DateTime.UtcNow); a.Finish(a.OwnerToken, true, "provider_unknown", DateTime.UtcNow); db.TestCompanyExecutionAttempts.Add(a); }
            if (dependency == "unknown") db.SupportCases.Add(new(Guid.NewGuid(), company, "MANUAL", "Manual", "Question", "manual"));
            await db.SaveChangesAsync();
        });
        var p = (await owner.GetFromJsonAsync<TestCompanyResetPreviewDto>(Root(company) + "/reset-preview"))!;
        Assert.False(p.Supported); Assert.NotEmpty(p.Blockers);
        var saved = (await (await owner.PostAsync(Root(company) + "/reset-previews", null)).Content.ReadFromJsonAsync<TestCompanyResetPreviewDto>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(company) + "/resets", new ConfirmTestCompanyResetRequest(saved.PreviewId!.Value, saved.Fingerprint, true))).StatusCode);
        Assert.Equal(0, await factory.ExecuteDbContextAsync(db => db.TestCompanyResetOperations.IgnoreQueryFilters().CountAsync()));
        Assert.Equal(5, await factory.ExecuteDbContextAsync(db => db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company)));
    }
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public async Task Interruption_at_each_checkpoint_recovers_same_operation_and_blocks_manual_and_stale_work(int stage)
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, baseline) = await SetupAsync(factory); using var owner = client;
        var p = await SaveAsync(owner, company); factory.Failures.Stage = stage;
        var interrupted = await ConfirmAsync(owner, company, p);
        Assert.Equal("recovery_required", interrupted.State); Assert.Equal(stage - 1, interrupted.CompletedStages);
        await factory.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            db.FinanceAccounts.Add(new(Guid.NewGuid(), company, "LATE", "Late manual data", "asset", "SEK", 0, DateTime.UtcNow));
            var denial = await Assert.ThrowsAsync<TestCompanyException>(() => db.SaveChangesAsync()); Assert.Equal("test_company_reset_in_progress", denial.Code);
        });
        await factory.ExecuteScopeAsync(async s => await Assert.ThrowsAsync<TestCompanyException>(() => s.ServiceProvider.GetRequiredService<ITestCompanyPopulationDispatcher>().ProcessAsync(new(company, baseline.Id, "history"), default)));
        var response = await owner.PostAsync(Root(company) + $"/resets/{interrupted.Id}/recover", null);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var completed = (await response.Content.ReadFromJsonAsync<TestCompanyResetProgressDto>())!;
        Assert.Equal(interrupted.Id, completed.Id); Assert.Equal("completed", completed.State);
        Assert.Equal(5, await factory.ExecuteDbContextAsync(db => db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company)));
        Assert.Equal(2, await factory.ExecuteDbContextAsync(db => db.TestCompanyRuns.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company && x.Kind == "population")));
    }
    [Fact]
    public async Task Mailbox_cutoff_survives_reconnect_aliases_and_blocks_old_scan_without_deleting_provider_messages()
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await SetupAsync(factory); using var owner = client;
        var connection = await TestCompanyPolicyTests.SeedSenderAsync(factory, company);
        var cursorId = Guid.NewGuid();
        await factory.SeedAsync(async db =>
        {
            var cursor = new MailboxFolderSyncCursor(cursorId, company, connection, "INBOX", DateTime.UtcNow);
            cursor.Advance(17, 42, 9, DateTime.UtcNow); db.MailboxFolderSyncCursors.Add(cursor); await db.SaveChangesAsync();
        });
        var result = await ConfirmAsync(owner, company, await SaveAsync(owner, company)); Assert.Equal("completed", result.State);
        await factory.ExecuteScopeAsync(async s =>
        {
            var leases = s.ServiceProvider.GetRequiredService<IMailboxOAuthAccessTokenLeaseService>();
            var denial = await Assert.ThrowsAsync<TestCompanyException>(() => leases.AcquireReadAsync(company, connection, [], default));
            Assert.Equal("test_company_mailbox_retired_by_reset", denial.Code);
            var db = s.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var retained = await db.MailboxConnections.IgnoreQueryFilters().SingleAsync(x => x.Id == connection); retained.SetStatus(MailboxConnectionStatus.Active); await db.SaveChangesAsync();
            Assert.Single(await db.TestCompanyMailboxResetBarriers.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync());
            Assert.True(await db.MailboxConnections.IgnoreQueryFilters().AnyAsync(x => x.Id == connection));
            var cursor = await db.MailboxFolderSyncCursors.IgnoreQueryFilters().SingleAsync(x => x.Id == cursorId);
            Assert.Equal(17, cursor.UidValidity); Assert.Equal(42, cursor.LastProcessedUid); Assert.Equal(9, cursor.HighestModSequence);
        });
        var alias = Guid.NewGuid();
        await factory.SeedAsync(async db =>
        {
            var original = await db.MailboxConnections.IgnoreQueryFilters().SingleAsync(x => x.Id == connection);
            var copy = new MailboxConnection(alias, company, original.UserId, original.Provider, "alias@example.invalid");
            copy.LinkExternalAccount(original.ExternalAccountConnectionId!.Value); copy.SetStatus(MailboxConnectionStatus.Active);
            copy.SetCapabilities(MailboxCapability.ReadMessages); db.MailboxConnections.Add(copy); await db.SaveChangesAsync();
        });
        await factory.ExecuteScopeAsync(async s => await Assert.ThrowsAsync<TestCompanyException>(() => s.ServiceProvider.GetRequiredService<IMailboxOAuthAccessTokenLeaseService>().AcquireReadAsync(company, alias, [], default)));
        // Retained retired connections do not make another baseline reset destructive.
        Assert.True((await owner.GetFromJsonAsync<TestCompanyResetPreviewDto>(Root(company) + "/reset-preview"))!.Supported);
    }
    [Fact]
    public async Task Pending_generation_and_schedules_are_retained_but_cannot_restart_in_old_generation()
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await SetupAsync(factory); using var owner = client;
        var scheduleId = Guid.NewGuid(); var jobId = Guid.NewGuid();
        await factory.SeedAsync(async db =>
        {
            var actor = await db.CompanyMemberships.IgnoreQueryFilters().Where(x => x.CompanyId == company && x.Role == CompanyMembershipRole.Owner).Select(x => x.UserId!.Value).SingleAsync();
            var schedule = new TestCompanySchedule(scheduleId, company, actor, 0, "schedule", new string('1', 64), "Europe/Stockholm", "fictional-services", 1, new string('2', 64), DateTime.UtcNow);
            schedule.Configure("customer_invoice", 1, new string('3', 64), "{}", new(2026, 10, 14), new(10, 0), 1, DateTime.UtcNow, DateTime.UtcNow.AddDays(7), 5, 1, 5, 1, DateTime.UtcNow.AddDays(1), DateTime.UtcNow);
            schedule.SetState("running", DateTime.UtcNow);
            db.TestCompanySchedules.Add(schedule);
            db.CompanyOutboxMessages.Add(new(jobId, company, CompanyOutboxTopics.TestCompanyPopulationRequested, "{}", availableUtc: DateTime.UtcNow.AddDays(1)));
            await db.SaveChangesAsync();
        });
        var result = await ConfirmAsync(owner, company, await SaveAsync(owner, company)); Assert.Equal("completed", result.State);
        await factory.SeedAsync(async db =>
        {
            var schedule = await db.TestCompanySchedules.IgnoreQueryFilters().SingleAsync(x => x.Id == scheduleId);
            Assert.Equal("paused", schedule.State); Assert.Equal(result.Id, schedule.QuiescedByResetId);
            var job = await db.CompanyOutboxMessages.IgnoreQueryFilters().SingleAsync(x => x.Id == jobId);
            Assert.Equal(CompanyOutboxMessageStatus.Failed, job.Status); Assert.Contains(result.Id.ToString(), job.LastError);
        });
    }
    [Fact]
    public async Task Active_inbox_lease_and_modified_document_block_before_fence()
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await SetupAsync(factory); using var owner = client;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = factory.ExecuteScopeAsync(s => s.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>().ExecuteAsync(new(company, 0, Guid.Empty, "controlled-inbox"), "inbox", async _ => { started.SetResult(); await release.Task; }, default));
        await started.Task;
        try { Assert.Contains("execution_drain_or_reconciliation_required", (await owner.GetFromJsonAsync<TestCompanyResetPreviewDto>(Root(company) + "/reset-preview"))!.Blockers); }
        finally { release.SetResult(); await worker; }
        await factory.ExecuteScopeAsync(async s =>
        {
            var db = s.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var d = await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company);
            await using var bytes = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("Manual replacement"));
            await s.ServiceProvider.GetRequiredService<ICompanyDocumentStorage>().WriteAsync(new(company, d.Id, d.StorageKey, d.OriginalFileName, d.ContentType, bytes), default);
        });
        Assert.Contains((await owner.GetFromJsonAsync<TestCompanyResetPreviewDto>(Root(company) + "/reset-preview"))!.Blockers, x => x.StartsWith("modified_fixture_document:"));
    }
    [Fact]
    public async Task Owner_discovers_and_recovers_interrupted_reset_after_losing_confirmation_response()
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await SetupAsync(factory); using var owner = client;
        var p = await SaveAsync(owner, company); factory.Failures.Stage = 1;
        // Discard the response, including its reset identity, as a disconnected client would.
        using var lost = await owner.PostAsJsonAsync(Root(company) + "/resets", new ConfirmTestCompanyResetRequest(p.PreviewId!.Value, p.Fingerprint, true));
        using var reconnected = TestCompanyProvisioningTests.Client(factory, "reset-owner"); reconnected.DefaultRequestHeaders.Add("X-Company-Id", company.ToString());
        var before = await factory.ExecuteDbContextAsync(db => db.AuditEvents.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company));
        var progress = Assert.Single((await reconnected.GetFromJsonAsync<TestCompanyResetProgressDto[]>(Root(company) + "/resets"))!);
        Assert.Equal("recovery_required", progress.State);
        Assert.Equal(before, await factory.ExecuteDbContextAsync(db => db.AuditEvents.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company)));
        using var recovered = await reconnected.PostAsync(Root(company) + $"/resets/{progress.Id}/recover", null);
        Assert.Equal("completed", (await recovered.Content.ReadFromJsonAsync<TestCompanyResetProgressDto>())!.State);
        Assert.Equal(1, await factory.ExecuteDbContextAsync(db => db.TestCompanyResetOperations.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company)));
    }
    [Fact]
    public async Task Foreign_member_and_ordinary_company_cannot_preview_confirm_or_recover()
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await SetupAsync(factory); using var owner = client;
        var (foreign, _) = await TestCompanyPolicyTests.CreateAsync(factory, "reset-foreign"); using var other = foreign;
        other.DefaultRequestHeaders.Remove("X-Company-Id"); other.DefaultRequestHeaders.Add("X-Company-Id", company.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Root(company) + "/reset-preview")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Root(company) + "/resets")).StatusCode);
        await factory.SeedAsync(async db => { var actor = await db.Users.SingleAsync(x => x.AuthSubject == "reset-foreign"); db.CompanyMemberships.Add(new(Guid.NewGuid(), company, actor.Id, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active)); await db.SaveChangesAsync(); });
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync(Root(company) + "/reset-previews", null)).StatusCode);
        var p = await SaveAsync(owner, company);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync(Root(company) + "/resets", new ConfirmTestCompanyResetRequest(p.PreviewId!.Value, p.Fingerprint, true))).StatusCode);
        var result = await ConfirmAsync(owner, company, p);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync(Root(company) + $"/resets/{result.Id}/recover", null)).StatusCode);
        await factory.SeedAsync(async db => { var c = await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == company); db.Entry(c).Property(x => x.IsTestCompany).CurrentValue = false; await db.SaveChangesAsync(); });
        Assert.Equal(HttpStatusCode.Conflict, (await owner.GetAsync(Root(company) + "/reset-preview")).StatusCode);
    }
}

internal sealed class TestCompanyResetFactory : TestWebApplicationFactory
{
    internal ResetCheckpointFailure Failures { get; } = new();
    internal TestCompanyResetFactory(string? sql = null) : base(TimeProvider.System, new Dictionary<string, string?> { ["TestCompanies:CreationEnabled"] = "true" }, sqlServerConnectionString: sql) { }
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    { base.ConfigureWebHost(builder); builder.ConfigureServices(services => services.AddDbContext<VirtualCompanyDbContext>(o => o.AddInterceptors(Failures))); }
}
internal sealed class ResetCheckpointFailure : SaveChangesInterceptor
{
    internal int Stage;
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data, InterceptionResult<int> result, CancellationToken ct = default)
    {
        if (Stage > 0 && data.Context!.ChangeTracker.Entries<TestCompanyResetOperation>().Any(x => x.State == EntityState.Modified && x.Entity.CompletedStages == Stage))
        { Stage = 0; throw new IOException("Controlled crash before checkpoint commit."); }
        return base.SavingChangesAsync(data, result, ct);
    }
}
