using System.Net.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanyResetSqlServerTests
{
    [ApiSqlServerFact]
    public async Task R1_upgrade_preserves_history_and_concurrent_reset_and_restarted_recovery_restore_once()
    {
        var sql = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
        { InitialCatalog = "virtualcompany_r2p08_" + Guid.NewGuid().ToString("N"), MultipleActiveResultSets = false }.ConnectionString;
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql,
            o => o.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var db = new VirtualCompanyDbContext(options);
        try
        {
            await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().Single(x => x.EndsWith("AddPopulationRecoveryP07")));
            var company = new Company(Guid.NewGuid(), "Retained R1 reset checkpoint"); company.MarkAsTestCompany();
            var actor = new User(Guid.NewGuid(), "r1-reset@example.invalid", "R1 owner", "dev-header", "r1-reset");
            db.Companies.Add(company); db.Users.Add(actor); db.CompanyMemberships.Add(new(Guid.NewGuid(), company.Id, actor.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            var retained = new FinanceAccount(Guid.NewGuid(), company.Id, "RETAINED", "Retained cash", "asset", "SEK", 42000m, DateTime.UtcNow); db.FinanceAccounts.Add(retained); await db.SaveChangesAsync();
            await TestCompanyLegacySqlSeed.ProfileAsync(db, new(company.Id, Guid.NewGuid(), actor.Id, "legacy-reset", new string('0', 64), "{}"));
            await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges());
            var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.Id);
            Assert.Null(profile.ActiveResetId); Assert.Equal(0, profile.ExecutionGeneration);
            Assert.True(await db.FinanceAccounts.IgnoreQueryFilters().AnyAsync(x => x.Id == retained.Id));

            using var factory = new TestCompanyResetFactory(sql);
            var (client, testCompany, _) = await TestCompanyResetTests.SetupAsync(factory, "fictional-workshop/1"); using var owner = client;
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE [dbo].[p08_unmapped_dependency] ([Id] uniqueidentifier NOT NULL PRIMARY KEY, [CompanyId] uniqueidentifier NOT NULL)");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO [dbo].[p08_unmapped_dependency] ([Id], [CompanyId]) VALUES ({Guid.NewGuid()}, {testCompany})");
            var blocked = (await owner.GetFromJsonAsync<TestCompanyResetPreviewDto>(TestCompanyResetTests.Root(testCompany) + "/reset-preview"))!;
            Assert.False(blocked.Supported); Assert.Contains("unmapped_sql_dependency:dbo.p08_unmapped_dependency", blocked.Blockers);
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM [dbo].[p08_unmapped_dependency] WHERE [CompanyId] = {testCompany}");
            var retiredMailbox = await TestCompanyPolicyTests.SeedSenderAsync(factory, testCompany, MailboxProvider.StandardEmail);
            var p = await TestCompanyResetTests.SaveAsync(owner, testCompany);
            var results = await Task.WhenAll(TestCompanyResetTests.ConfirmAsync(owner, testCompany, p), TestCompanyResetTests.ConfirmAsync(owner, testCompany, p));
            Assert.Equal(results[0].Id, results[1].Id); Assert.All(results, r => Assert.Equal("completed", r.State));
            Assert.Equal(8, await db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == testCompany));
            Assert.Equal(1, await db.TestCompanyResetOperations.IgnoreQueryFilters().CountAsync(x => x.CompanyId == testCompany));

            p = await TestCompanyResetTests.SaveAsync(owner, testCompany); factory.Failures.Stage = 4;
            var interrupted = await TestCompanyResetTests.ConfirmAsync(owner, testCompany, p);
            Assert.Equal("recovery_required", interrupted.State); Assert.Equal(3, interrupted.CompletedStages);
            Assert.Equal(0, await db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == testCompany));
            using var restarted = new TestCompanyResetFactory(sql);
            using var retry = TestCompanyProvisioningTests.Client(restarted, "reset-owner"); retry.DefaultRequestHeaders.Add("X-Company-Id", testCompany.ToString());
            var response = await retry.PostAsync(TestCompanyResetTests.Root(testCompany) + $"/resets/{interrupted.Id}/recover", null);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var completed = (await response.Content.ReadFromJsonAsync<TestCompanyResetProgressDto>())!;
            Assert.Equal(interrupted.Id, completed.Id); Assert.Equal("completed", completed.State); Assert.Equal(2, completed.TargetGeneration);
            Assert.Equal(8, await db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == testCompany));
            Assert.Equal(3, await db.TestCompanyRuns.IgnoreQueryFilters().CountAsync(x => x.CompanyId == testCompany && x.Kind == "population" && x.IsBaseline));
            Assert.True(await db.FinanceAccounts.IgnoreQueryFilters().AnyAsync(x => x.Id == retained.Id));
            await restarted.ExecuteScopeAsync(async scope =>
            {
                var current = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
                var mailbox = await current.MailboxConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == testCompany && x.Id == retiredMailbox);
                mailbox.UpdateMailboxProfile("changed-after-reset@example.invalid", mailbox.DisplayName, mailbox.MailboxExternalId);
                var refused = await Assert.ThrowsAsync<TestCompanyException>(() => current.SaveChangesAsync());
                Assert.Equal("test_company_mailbox_identity_retired", refused.Code);
            });
            await restarted.ExecuteScopeAsync(async scope =>
            {
                var refused = await Assert.ThrowsAsync<TestCompanyException>(() => scope.ServiceProvider.GetRequiredService<IMailboxOAuthAccessTokenLeaseService>().AcquireReadAsync(testCompany, retiredMailbox, [], default));
                Assert.Equal("test_company_mailbox_retired_by_reset", refused.Code);
            });
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
