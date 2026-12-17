using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Persistence.Migrations.Persistence;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class SupportSmeMigrationSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Script_upgrades_existing_mailbox_and_schedules_only_the_last_unanswered_message()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable))
        {
            InitialCatalog = $"vc_sme_upgrade_{Guid.NewGuid():N}",
            Pooling = false
        };
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>()
            .UseSqlServer(connection.ConnectionString, sql => sql.MigrationsAssembly(typeof(MigrationAssemblyMarker).Assembly.FullName))
            .Options;
        await using var db = new VirtualCompanyDbContext(options);
        var creator = db.GetService<IRelationalDatabaseCreator>();
        await creator.CreateAsync();
        try
        {
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE companies(Id uniqueidentifier PRIMARY KEY);
                CREATE TABLE knowledge_documents(Id uniqueidentifier PRIMARY KEY);
                CREATE TABLE support_cases(company_id uniqueidentifier NOT NULL,id uniqueidentifier NOT NULL,status nvarchar(80),PRIMARY KEY(company_id,id));
                CREATE TABLE support_messages(company_id uniqueidentifier NOT NULL,id uniqueidentifier NOT NULL,support_case_id uniqueidentifier,
                    provider_message_id nvarchar(256),email_message_snapshot_id uniqueidentifier,created_at datetime2,occurred_at datetime2,
                    direction nvarchar(32),channel nvarchar(80),PRIMARY KEY(company_id,id));
                CREATE UNIQUE INDEX IX_support_messages_company_id_provider_message_id ON support_messages(company_id,provider_message_id)
                    WHERE provider_message_id IS NOT NULL;
                CREATE TABLE email_message_snapshots(id uniqueidentifier PRIMARY KEY,company_id uniqueidentifier,mailbox_connection_id uniqueidentifier);
                CREATE TABLE support_sla_policies(id uniqueidentifier PRIMARY KEY);
                CREATE TABLE customer_companies(id uniqueidentifier PRIMARY KEY);
                CREATE TABLE support_reply_drafts(company_id uniqueidentifier,support_case_id uniqueidentifier,created_at datetime2);
                CREATE TABLE support_agent_executions(company_id uniqueidentifier,support_case_id uniqueidentifier,status nvarchar(40),idempotency_key nvarchar(200));
                CREATE TABLE __EFMigrationsHistory(MigrationId nvarchar(150) PRIMARY KEY,ProductVersion nvarchar(32));
                DECLARE @company uniqueidentifier=NEWID(), @case uniqueidentifier=NEWID(), @snapshot uniqueidentifier=NEWID();
                INSERT INTO support_cases VALUES(@company,@case,N'triaged');
                INSERT INTO email_message_snapshots VALUES(@snapshot,@company,NEWID());
                INSERT INTO support_messages VALUES
                    (@company,NEWID(),@case,N'older',NULL,'2026-01-01','2026-01-01',N'inbound',N'email'),
                    (@company,NEWID(),@case,N'latest',@snapshot,'2026-01-02','2026-01-02',N'inbound',N'email');
                """);
            var script = db.GetService<IMigrator>().GenerateScript("20261201173802_AllowIntegrationFinanceRecordSources",
                "20261201175546_SupportMailboxRecoveryAndArchive");
            foreach (var batch in Regex.Split(script, @"(?im)^GO\s*$").Where(x => !string.IsNullOrWhiteSpace(x)))
                await db.Database.ExecuteSqlRawAsync(batch);

            var pending = await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM support_messages WHERE agent_work_pending=1").SingleAsync();
            Assert.Equal(1, pending);
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
                SELECT COUNT(*) AS [Value] FROM support_messages m JOIN email_message_snapshots s
                    ON s.id=m.email_message_snapshot_id AND s.company_id=m.company_id AND s.mailbox_connection_id=m.mailbox_connection_id
                WHERE m.provider_message_id='latest' AND m.agent_work_pending=1
                """).SingleAsync());
            Assert.Equal(2, (await db.Database.GetAppliedMigrationsAsync()).Count());
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
            await creator.DeleteAsync();
        }
    }
}
