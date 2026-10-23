using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyResetMailboxIdentityTests
{
    [Theory]
    [InlineData("address")]
    [InlineData("provider_identity")]
    [InlineData("imap_identity")]
    [InlineData("delete")]
    public async Task Retired_physical_mailbox_identity_cannot_be_removed_or_changed_to_bypass_alias_quarantine(string mutation)
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await TestCompanyResetTests.SetupAsync(factory); using var owner = client;
        var id = await TestCompanyPolicyTests.SeedSenderAsync(factory, company, MailboxProvider.StandardEmail);
        await TestCompanyResetTests.ConfirmAsync(owner, company, await TestCompanyResetTests.SaveAsync(owner, company));
        await factory.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var source = await db.MailboxConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Id == id);
            if (mutation == "address") source.UpdateMailboxProfile("replacement@example.invalid", source.DisplayName, source.MailboxExternalId);
            if (mutation == "provider_identity") source.UpdateMailboxProfile(source.EmailAddress, source.DisplayName, "replacement-physical-inbox");
            if (mutation == "imap_identity") source.ConfigureStandardConnection(source.ProfileKey!, source.AuthenticationType!.Value, "replacement@example.invalid",
                "replacement-imap.example.invalid", source.ImapPort!.Value, source.ImapTlsMode!.Value, source.SmtpHost!, source.SmtpPort!.Value, source.SmtpTlsMode!.Value, source.CapabilityFlags);
            if (mutation == "delete") db.MailboxConnections.Remove(source);
            var refusal = await Assert.ThrowsAsync<TestCompanyException>(() => db.SaveChangesAsync());
            Assert.Equal("test_company_mailbox_identity_retired", refusal.Code);
        });
        var alias = Guid.NewGuid();
        await factory.SeedAsync(async db =>
        {
            var retained = await db.MailboxConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Id == id);
            Assert.Equal("sender@example.invalid", retained.EmailAddress);
            var copy = new MailboxConnection(alias, company, retained.UserId, MailboxProvider.StandardEmail, "alias@example.invalid");
            copy.ConfigureStandardConnection(retained.ProfileKey!, retained.AuthenticationType!.Value, retained.AuthenticatedUsername!, retained.ImapHost!,
                retained.ImapPort!.Value, retained.ImapTlsMode!.Value, retained.SmtpHost!, retained.SmtpPort!.Value, retained.SmtpTlsMode!.Value, MailboxCapability.ReadMessages);
            copy.SetStatus(MailboxConnectionStatus.Active); db.MailboxConnections.Add(copy);
        });
        await factory.ExecuteScopeAsync(async scope =>
        {
            var leases = scope.ServiceProvider.GetRequiredService<IMailboxOAuthAccessTokenLeaseService>();
            var denial = await Assert.ThrowsAsync<TestCompanyException>(() => leases.AcquireReadAsync(company, alias, [], default));
            Assert.Equal("test_company_mailbox_retired_by_reset", denial.Code);
        });
    }

    [Fact]
    public async Task Credential_erasure_status_and_unrelated_connection_changes_remain_available_after_reset()
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await TestCompanyResetTests.SetupAsync(factory); using var owner = client;
        var id = await TestCompanyPolicyTests.SeedSenderAsync(factory, company, MailboxProvider.StandardEmail);
        await TestCompanyResetTests.ConfirmAsync(owner, company, await TestCompanyResetTests.SaveAsync(owner, company));
        var unrelated = Guid.NewGuid();
        await factory.SeedAsync(async db =>
        {
            var source = await db.MailboxConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Id == id);
            source.EraseCredentialMaterial(DateTime.UtcNow); source.SetStatus(MailboxConnectionStatus.Disconnected);
            source.UpdateMailboxProfile(source.EmailAddress, "Retained connection history", source.MailboxExternalId);
            db.MailboxConnections.Add(new(unrelated, company, source.UserId, MailboxProvider.StandardEmail, "new-isolated@example.invalid"));
        });
        await factory.SeedAsync(async db =>
        {
            var source = await db.MailboxConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Id == id);
            Assert.Null(source.EncryptedCredentialEnvelope);
            var other = await db.MailboxConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Id == unrelated);
            other.UpdateMailboxProfile("updated-isolated@example.invalid", "Unrelated receiving mailbox");
        });
        await factory.ExecuteScopeAsync(async scope =>
        {
            var denial = await Assert.ThrowsAsync<TestCompanyException>(() => scope.ServiceProvider.GetRequiredService<IMailboxOAuthAccessTokenLeaseService>().AcquireReadAsync(company, id, [], default));
            Assert.Equal("test_company_mailbox_retired_by_reset", denial.Code);
        });
    }

    [Fact]
    public async Task Inbox_claim_started_after_saved_preview_refuses_confirmation_before_fence_or_deletion()
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await TestCompanyResetTests.SetupAsync(factory); using var owner = client;
        var preview = await TestCompanyResetTests.SaveAsync(owner, company);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scan = factory.ExecuteScopeAsync(scope => scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>()
            .ExecuteAsync(new(company, 0, Guid.Empty, "reset-preview-inbox-race"), "inbox", async _ => { started.SetResult(); await release.Task; }, default));
        await started.Task;
        try
        {
            var response = await owner.PostAsJsonAsync(TestCompanyResetTests.Root(company) + "/resets",
                new VirtualCompany.Shared.Contracts.Companies.ConfirmTestCompanyResetRequest(preview.PreviewId!.Value, preview.Fingerprint, true));
            Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);
            await factory.SeedAsync(async db =>
            {
                Assert.Empty(await db.TestCompanyResetOperations.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync());
                Assert.Equal("active", (await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company)).ExecutionLifecycle);
                Assert.Equal(5, await db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company));
            });
        }
        finally { release.SetResult(); await scan; }
        var completed = await TestCompanyResetTests.ConfirmAsync(owner, company, await TestCompanyResetTests.SaveAsync(owner, company));
        Assert.Equal("completed", completed.State);
    }

    [Theory]
    [InlineData("sync")]
    [InlineData("sync_no_accept")]
    [InlineData("async")]
    [InlineData("async_no_accept")]
    public async Task All_EF_save_overloads_enforce_the_persisted_reset_fence(string entryPoint)
    {
        using var factory = new TestCompanyResetFactory(); var (client, company, _) = await TestCompanyResetTests.SetupAsync(factory); using var owner = client;
        var preview = await TestCompanyResetTests.SaveAsync(owner, company); factory.Failures.Stage = 2;
        var interrupted = await TestCompanyResetTests.ConfirmAsync(owner, company, preview);
        Assert.Equal("recovery_required", interrupted.State);
        await factory.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            db.FinanceAccounts.Add(new(Guid.NewGuid(), company, "BYPASS", "Manual mutation while reset is fenced", "asset", "SEK", 0, DateTime.UtcNow));
            var denial = await Assert.ThrowsAsync<TestCompanyException>(async () =>
            {
                switch (entryPoint)
                {
                    case "sync": db.SaveChanges(); break;
                    case "sync_no_accept": db.SaveChanges(false); break;
                    case "async": await db.SaveChangesAsync(); break;
                    case "async_no_accept": await db.SaveChangesAsync(false); break;
                }
            });
            Assert.Equal("test_company_reset_in_progress", denial.Code);
        });
        var result = await owner.PostAsync(TestCompanyResetTests.Root(company) + $"/resets/{interrupted.Id}/recover", null);
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
    }
}
