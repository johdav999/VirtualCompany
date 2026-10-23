using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTestCompanyPopulationP03 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "test_company_runs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    TemplateVersion = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    RequestFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ParametersJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsBaseline = table.Column<bool>(type: "bit", nullable: false),
                    CorrelationId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_company_runs", x => x.Id);
                    table.UniqueConstraint("AK_test_company_runs_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_test_company_runs_test_company_profiles_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "test_company_profiles",
                        principalColumn: "CompanyId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_test_company_runs_users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "test_company_run_steps",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Order = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CompletedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    FailureCode = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: true),
                    FailureMessage = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    WaitingCondition = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_company_run_steps", x => new { x.CompanyId, x.RunId, x.Key });
                    table.ForeignKey(
                        name: "FK_test_company_run_steps_test_company_runs_CompanyId_RunId",
                        columns: x => new { x.CompanyId, x.RunId },
                        principalTable: "test_company_runs",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "test_company_run_records",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StepKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    RecordType = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    RecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Purpose = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_company_run_records", x => new { x.CompanyId, x.RunId, x.StepKey, x.RecordType, x.RecordId });
                    table.ForeignKey(
                        name: "FK_test_company_run_records_test_company_run_steps_CompanyId_RunId_StepKey",
                        columns: x => new { x.CompanyId, x.RunId, x.StepKey },
                        principalTable: "test_company_run_steps",
                        principalColumns: new[] { "CompanyId", "RunId", "Key" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_test_company_run_records_CompanyId_RecordType_RecordId",
                table: "test_company_run_records",
                columns: new[] { "CompanyId", "RecordType", "RecordId" });

            migrationBuilder.CreateIndex(
                name: "IX_test_company_run_steps_CompanyId_RunId_Order",
                table: "test_company_run_steps",
                columns: new[] { "CompanyId", "RunId", "Order" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_company_runs_ActorUserId",
                table: "test_company_runs",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_test_company_runs_CompanyId_CreatedUtc",
                table: "test_company_runs",
                columns: new[] { "CompanyId", "CreatedUtc" });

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

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "test_company_run_records");

            migrationBuilder.DropTable(
                name: "test_company_run_steps");

            migrationBuilder.DropTable(
                name: "test_company_runs");
        }
    }
}
