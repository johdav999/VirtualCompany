using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTestCompanyExecutionGenerationR2P01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ExecutionGeneration",
                table: "test_company_runs",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "ExecutionGeneration",
                table: "test_company_profiles",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "ExecutionLifecycle",
                table: "test_company_profiles",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "active");

            migrationBuilder.AddColumn<DateTime>(
                name: "FencedUtc",
                table: "test_company_profiles",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ExecutionGeneration",
                table: "company_outbox_messages",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "test_company_execution_attempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    BusinessKey = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    OwnerToken = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    State = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReasonCode = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_company_execution_attempts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_test_company_execution_attempts_companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_test_company_execution_attempts_CompanyId_Generation_BusinessKey",
                table: "test_company_execution_attempts",
                columns: new[] { "CompanyId", "Generation", "BusinessKey" });

            migrationBuilder.CreateIndex(
                name: "IX_test_company_execution_attempts_CompanyId_State",
                table: "test_company_execution_attempts",
                columns: new[] { "CompanyId", "State" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "test_company_execution_attempts");

            migrationBuilder.DropColumn(
                name: "ExecutionGeneration",
                table: "test_company_runs");

            migrationBuilder.DropColumn(
                name: "ExecutionGeneration",
                table: "test_company_profiles");

            migrationBuilder.DropColumn(
                name: "ExecutionLifecycle",
                table: "test_company_profiles");

            migrationBuilder.DropColumn(
                name: "FencedUtc",
                table: "test_company_profiles");

            migrationBuilder.DropColumn(
                name: "ExecutionGeneration",
                table: "company_outbox_messages");
        }
    }
}
