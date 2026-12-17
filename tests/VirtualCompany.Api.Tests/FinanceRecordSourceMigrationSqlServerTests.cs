using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Persistence.Migrations.Persistence;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class FinanceRecordSourceMigrationSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Migration_replaces_table_named_Fortnox_constraints_and_restores_them_on_rollback()
    {
        var connection = new SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable))
        {
            InitialCatalog = $"vc_finance_sources_{Guid.NewGuid():N}",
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
            string[] tables = ["finance_transactions", "finance_payments", "finance_invoices", "finance_counterparties",
                "finance_bills", "finance_balances", "finance_assets", "finance_accounts", "company_bank_accounts", "bank_transactions"];
            foreach (var table in tables)
            {
                await using var createTable = db.Database.GetDbConnection().CreateCommand();
                createTable.CommandText = $"""
                    CREATE TABLE [{table}] (
                        source_type nvarchar(32) NOT NULL,
                        provider_key nvarchar(64) NULL,
                        CONSTRAINT [CK_{table}_source_type] CHECK (source_type IN ('manual', 'simulation', 'fortnox'))
                    );
                    """;
                await createTable.ExecuteNonQueryAsync();
            }

            var migrations = db.GetService<IMigrationsAssembly>();
            var migration = migrations.CreateMigration(
                migrations.Migrations["20261201173802_AllowIntegrationFinanceRecordSources"], db.Database.ProviderName!);
            var generator = db.GetService<IMigrationsSqlGenerator>();
            foreach (var command in generator.Generate(migration.UpOperations))
                await db.Database.ExecuteSqlRawAsync(command.CommandText);

            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO finance_transactions VALUES ('integration', 'xero');
                INSERT INTO finance_payments VALUES ('integration', 'spiris');
                """);
            var invalid = await Assert.ThrowsAsync<SqlException>(() =>
                db.Database.ExecuteSqlRawAsync("INSERT INTO finance_payments VALUES ('unknown', NULL);"));
            Assert.Equal(547, invalid.Number);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM finance_transactions; DELETE FROM finance_payments;");

            foreach (var command in generator.Generate(migration.DownOperations))
                await db.Database.ExecuteSqlRawAsync(command.CommandText);

            var legacyConstraints = await db.Database.SqlQueryRaw<int>("""
                SELECT COUNT(*) AS [Value] FROM sys.check_constraints
                WHERE name IN (N'CK_finance_transactions_source_type', N'CK_finance_payments_source_type')
                  AND definition NOT LIKE '%''integration''%'
                """).SingleAsync();
            Assert.Equal(2, legacyConstraints);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
            await creator.DeleteAsync();
        }
    }
}
