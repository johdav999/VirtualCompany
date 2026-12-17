using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    public partial class AllowIntegrationFinanceRecordSources : Migration
    {
        private const string LegacySources = "source_type IN ('manual', 'simulation', 'fortnox')";
        private const string IntegrationSources = "source_type IN ('manual', 'simulation', 'fortnox', 'integration')";

        // The Fortnox foundation named SQL Server constraints after their tables.
        // The EF model uses different names for transactions and payments.
        private static readonly (string Table, string ModelName, string HistoricalName)[] Constraints =
        [
            ("finance_transactions", "CK_FinanceTransactions_source_type", "CK_finance_transactions_source_type"),
            ("finance_payments", "CK_Payments_source_type", "CK_finance_payments_source_type"),
            ("finance_invoices", "CK_finance_invoices_source_type", "CK_finance_invoices_source_type"),
            ("finance_counterparties", "CK_finance_counterparties_source_type", "CK_finance_counterparties_source_type"),
            ("finance_bills", "CK_finance_bills_source_type", "CK_finance_bills_source_type"),
            ("finance_balances", "CK_finance_balances_source_type", "CK_finance_balances_source_type"),
            ("finance_assets", "CK_finance_assets_source_type", "CK_finance_assets_source_type"),
            ("finance_accounts", "CK_finance_accounts_source_type", "CK_finance_accounts_source_type"),
            ("company_bank_accounts", "CK_company_bank_accounts_source_type", "CK_company_bank_accounts_source_type"),
            ("bank_transactions", "CK_bank_transactions_source_type", "CK_bank_transactions_source_type")
        ];

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var (table, modelName, historicalName) in Constraints)
            {
                if (historicalName != modelName)
                    migrationBuilder.Sql($"ALTER TABLE [{table}] DROP CONSTRAINT IF EXISTS [{historicalName}];");

                migrationBuilder.Sql($"ALTER TABLE [{table}] DROP CONSTRAINT IF EXISTS [{modelName}];");
                migrationBuilder.AddCheckConstraint(modelName, table, IntegrationSources);
            }
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (table, modelName, historicalName) in Constraints)
            {
                migrationBuilder.DropCheckConstraint(modelName, table);
                migrationBuilder.AddCheckConstraint(historicalName, table, LegacySources);
            }
        }
    }
}
