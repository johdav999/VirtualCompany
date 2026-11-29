using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Support;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class SupportDiscordSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Real_upgrade_preserves_existing_support_then_serializes_duplicate_intake_and_delivery()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
        { InitialCatalog = "virtualcompany_discord_" + Guid.NewGuid().ToString("N"), MultipleActiveResultSets = false };
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(connection.ConnectionString,
            sql => sql.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var db = new VirtualCompanyDbContext(options);
        var migrations = db.Database.GetMigrations().ToArray(); var target = migrations.Single(x => x.EndsWith("_AddSupportDiscordChannel")); var prior = migrations[Array.IndexOf(migrations, target) - 1];
        try
        {
            await db.GetService<IMigrator>().MigrateAsync(prior);
            var legacyCompany = Guid.NewGuid(); var legacyCase = Guid.NewGuid(); var legacyMessage = Guid.NewGuid();
            db.Companies.Add(new(legacyCompany, "Retained email support"));
            db.SupportCases.Add(new(legacyCase, legacyCompany, "LEGACY-DISCORD-UPGRADE", "Retained email case", "Keep original message", "email"));
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT support_messages (id,company_id,support_case_id,direction,channel,sender,body,occurred_at,created_at) VALUES ({legacyMessage},{legacyCompany},{legacyCase},N'inbound',N'email',N'customer@example.test',N'Keep original message',SYSUTCDATETIME(),SYSUTCDATETIME())");
            await db.GetService<IMigrator>().MigrateAsync(target);
            var script = db.GetService<IMigrator>().GenerateScript(prior, target, MigrationsSqlGenerationOptions.Idempotent);
            foreach (var batch in Regex.Split(script, @"^GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase).Where(x => !string.IsNullOrWhiteSpace(x))) await db.Database.ExecuteSqlRawAsync(batch);
            var retained = await db.SupportMessages.IgnoreQueryFilters().SingleAsync(x => x.Id == legacyMessage);
            Assert.Equal("Keep original message", retained.Body); Assert.False(retained.ProviderDeleted); Assert.Null(retained.ProviderUpdatedUtc);
            await db.GetService<IMigrator>().MigrateAsync(migrations.Single(x => x.EndsWith("_AddDiscordTicketHandoff")));
            using var f = new SupportDiscordFixture(connection.ConnectionString); await f.SeedCompanyAsync();
            var settings = (await f.ConnectAsync()).Connection!;
            Assert.False(settings.AutomaticIntakeEnabled);
            using var a = f.Client(); using var b = f.Client(); using var ra = SupportDiscordFixture.Signed(SupportDiscordFixture.Intake()); using var rb = SupportDiscordFixture.Signed(SupportDiscordFixture.Intake());
            var responses = await Task.WhenAll(a.SendAsync(ra), b.SendAsync(rb)); foreach (var response in responses) { response.EnsureSuccessStatusCode(); response.Dispose(); }
            await Task.WhenAll(f.TickAsync(), f.TickAsync());
            var caseId = await f.ExecuteDbContextAsync(context => context.SupportDiscordTickets.IgnoreQueryFilters().Select(x => x.SupportCaseId).SingleAsync());
            var message = await f.QueueReplyAsync(caseId); await Task.WhenAll(f.DispatchAsync(message), f.DispatchAsync(message));
            Assert.Equal(1, f.Discord.Creates); Assert.Equal(1, f.Discord.Posts);
            Assert.Empty(f.Discord.Handoffs);
            Assert.Equal(1, await f.ExecuteDbContextAsync(context => context.SupportMessages.IgnoreQueryFilters().CountAsync(x => x.ReplyDraftId == message.DraftId)));
            Assert.False(db.Database.HasPendingModelChanges());

            // Exercise the ticket inbox with the SQL retry strategy used by the running API.
            const string followUpId = "500000000000000001";
            const string followUp = "That fixed it for me.";
            var channel = Assert.Single(f.Discord.Tickets.Values);
            f.Discord.Messages[channel].Add(new DiscordConversationMessage(followUpId, SupportDiscordFixture.Customer,
                followUp, null, false, [], DateTime.UtcNow));
            using var retrying = new SupportDiscordFixture(connection.ConnectionString, sqlRetries: true, discord: f.Discord);
            await retrying.TickAsync();
            await retrying.TickAsync();
            await retrying.ExecuteDbContextAsync(async context =>
            {
                var syncedCase = await context.SupportCases.IgnoreQueryFilters().SingleAsync(x => x.Id == caseId);
                Assert.NotEqual(SupportCaseStatuses.Resolved, syncedCase.Status);
                var inbound = await context.SupportMessages.IgnoreQueryFilters().SingleAsync(x =>
                    x.CompanyId == SupportDiscordFixture.Company && x.SupportCaseId == caseId &&
                    x.ProviderMessageId == "discord:message:" + followUpId);
                Assert.Equal(followUp, inbound.Body);
                Assert.Equal("inbound", inbound.Direction);
                Assert.True(await context.SupportDiscordInboxEvents.IgnoreQueryFilters()
                    .Where(x => x.CompanyId == SupportDiscordFixture.Company && x.MessageId == followUpId)
                    .Select(x => x.Processed).SingleAsync());
                Assert.Null(await context.SupportDiscordConnections.IgnoreQueryFilters()
                    .Where(x => x.CompanyId == SupportDiscordFixture.Company).Select(x => x.FailureSummary).SingleAsync());
            });

            var withoutRole = new ConfigureSupportDiscordRequest(SupportDiscordFixture.Lobby, null, settings.Version);
            using var configured = await a.PostAsJsonAsync("api/support/discord/settings", withoutRole);
            configured.EnsureSuccessStatusCode();
            var workspaceTicket = await f.CreateTicketAsync("200000000000000002");
            Assert.Null(await f.ExecuteDbContextAsync(context => context.SupportDiscordTickets.IgnoreQueryFilters()
                .Where(x => x.SupportCaseId == workspaceTicket).Select(x => x.StaffRoleId).SingleAsync()));
            var reviewedDraft = await f.SeedReplyDraftAsync(workspaceTicket);
            var submission = new ApproveAndSendSupportReplyDraftRequest(reviewedDraft.UpdatedUtc, new());
            var submitPath = $"api/support/reply-drafts/{reviewedDraft.Id}/approve-and-send";
            var submissions = await Task.WhenAll(a.PostAsJsonAsync(submitPath, submission), b.PostAsJsonAsync(submitPath, submission));
            foreach (var response in submissions) { using (response) response.EnsureSuccessStatusCode(); }
            Assert.Equal(1, await f.ExecuteDbContextAsync(context => context.CompanyOutboxMessages.IgnoreQueryFilters()
                .CountAsync(x => x.CompanyId == SupportDiscordFixture.Company && x.Topic == CompanyOutboxTopics.SupportReplyDeliveryRequested &&
                    x.PayloadJson.Contains(reviewedDraft.Id.ToString()))));
            var previousIntakeMigration = migrations.Single(x => x.EndsWith("_AddDiscordAutomaticIntake"));
            var blockedRollback = await Assert.ThrowsAsync<SqlException>(() => db.GetService<IMigrator>().MigrateAsync(previousIntakeMigration));
            Assert.Equal(50000, blockedRollback.Number);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
            var master = new SqlConnectionStringBuilder(connection.ConnectionString) { InitialCatalog = "master" };
            await using var server = new SqlConnection(master.ConnectionString); await server.OpenAsync();
            SqlConnection.ClearAllPools();
            await using var drop = new SqlCommand($"IF DB_ID(N'{connection.InitialCatalog}') IS NOT NULL BEGIN ALTER DATABASE [{connection.InitialCatalog}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{connection.InitialCatalog}]; END", server);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
