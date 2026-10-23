using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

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
            using var f = new SupportDiscordFixture(connection.ConnectionString); await f.SeedCompanyAsync(); await f.ConnectAsync();
            using var a = f.Client(); using var b = f.Client(); using var ra = SupportDiscordFixture.Signed(SupportDiscordFixture.Intake()); using var rb = SupportDiscordFixture.Signed(SupportDiscordFixture.Intake());
            var responses = await Task.WhenAll(a.SendAsync(ra), b.SendAsync(rb)); foreach (var response in responses) { response.EnsureSuccessStatusCode(); response.Dispose(); }
            await Task.WhenAll(f.TickAsync(), f.TickAsync());
            var caseId = await f.ExecuteDbContextAsync(context => context.SupportDiscordTickets.IgnoreQueryFilters().Select(x => x.SupportCaseId).SingleAsync());
            var message = await f.QueueReplyAsync(caseId); await Task.WhenAll(f.DispatchAsync(message), f.DispatchAsync(message));
            Assert.Equal(1, f.Discord.Creates); Assert.Equal(1, f.Discord.Posts);
            Assert.Equal(1, await f.ExecuteDbContextAsync(context => context.SupportMessages.IgnoreQueryFilters().CountAsync(x => x.ReplyDraftId == message.DraftId)));
            Assert.False(db.Database.HasPendingModelChanges());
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
