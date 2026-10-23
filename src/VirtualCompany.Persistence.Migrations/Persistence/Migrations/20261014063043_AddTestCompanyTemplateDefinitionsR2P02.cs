using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTestCompanyTemplateDefinitionsR2P02 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_test_company_runs_CompanyId_IdempotencyKey",
                table: "test_company_runs");

            migrationBuilder.DropIndex(
                name: "IX_test_company_runs_CompanyId_Kind_IsBaseline",
                table: "test_company_runs");

            migrationBuilder.AddColumn<string>(
                name: "DefinitionHash",
                table: "test_company_runs",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            // Pin retained R1 population/fresh runs to the preserved immutable executor.
            migrationBuilder.Sql("UPDATE test_company_runs SET DefinitionHash = 'D26AD6B4FB21BB64C4517EA19753A7B703EAC9EA059AD9D961669115692E4297' WHERE TemplateVersion = 'fictional-services/1' AND Kind IN ('population', 'fresh_company')");

            migrationBuilder.CreateIndex(
                name: "IX_test_company_runs_CompanyId_ExecutionGeneration_IdempotencyKey",
                table: "test_company_runs",
                columns: new[] { "CompanyId", "ExecutionGeneration", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_company_runs_CompanyId_ExecutionGeneration_Kind_IsBaseline",
                table: "test_company_runs",
                columns: new[] { "CompanyId", "ExecutionGeneration", "Kind", "IsBaseline" },
                unique: true,
                filter: "[IsBaseline] = 1");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.DropIndex(
                name: "IX_test_company_runs_CompanyId_ExecutionGeneration_IdempotencyKey",
                table: "test_company_runs");

            migrationBuilder.DropIndex(
                name: "IX_test_company_runs_CompanyId_ExecutionGeneration_Kind_IsBaseline",
                table: "test_company_runs");

            migrationBuilder.DropColumn(
                name: "DefinitionHash",
                table: "test_company_runs");

            migrationBuilder.CreateIndex(
                name: "IX_test_company_runs_CompanyId_IdempotencyKey",
                table: "test_company_runs",
                columns: new[] { "CompanyId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_company_runs_CompanyId_Kind_IsBaseline",
                table: "test_company_runs",
                columns: new[] { "CompanyId", "Kind", "IsBaseline" },
                unique: true,
                filter: "[IsBaseline] = 1");
        }
    }
}
