using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTestCompanySchedulesR2P06 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "test_company_schedules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    RequestFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Timezone = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    TemplateKey = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    TemplateVersion = table.Column<int>(type: "int", nullable: false),
                    TemplateHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ScenarioKey = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ScenarioVersion = table.Column<int>(type: "int", nullable: false),
                    ScenarioHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    InputJson = table.Column<string>(type: "nvarchar(max)", maxLength: 16000, nullable: false),
                    FirstDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LocalTime = table.Column<TimeOnly>(type: "time", nullable: false),
                    EveryDays = table.Column<int>(type: "int", nullable: false),
                    StartsUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EndsUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    MaximumOccurrences = table.Column<int>(type: "int", nullable: false),
                    MaximumRecordsPerOccurrence = table.Column<int>(type: "int", nullable: false),
                    MaximumRecordsPerDay = table.Column<int>(type: "int", nullable: false),
                    RecordCount = table.Column<int>(type: "int", nullable: false),
                    ReservedOccurrences = table.Column<int>(type: "int", nullable: false),
                    NextDueUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    State = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ReasonCode = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    QuiescedByResetId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_company_schedules", x => x.Id);
                    table.UniqueConstraint("AK_test_company_schedules_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_test_company_schedules_companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "test_company_schedule_occurrences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScheduleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    DueUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LocalDate = table.Column<DateOnly>(type: "date", nullable: false),
                    BudgetDateUtc = table.Column<DateOnly>(type: "date", nullable: false),
                    RecordCount = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ReasonCode = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    ClaimToken = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ClaimExpiresUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_company_schedule_occurrences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_test_company_schedule_occurrences_test_company_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "test_company_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_test_company_schedule_occurrences_test_company_schedules_CompanyId_ScheduleId",
                        columns: x => new { x.CompanyId, x.ScheduleId },
                        principalTable: "test_company_schedules",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_test_company_schedule_occurrences_CompanyId_LocalDate",
                table: "test_company_schedule_occurrences",
                columns: new[] { "CompanyId", "LocalDate" });

            migrationBuilder.CreateIndex(
                name: "IX_test_company_schedule_occurrences_CompanyId_ScheduleId_Generation_DueUtc",
                table: "test_company_schedule_occurrences",
                columns: new[] { "CompanyId", "ScheduleId", "Generation", "DueUtc" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_company_schedule_occurrences_RunId",
                table: "test_company_schedule_occurrences",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_test_company_schedule_occurrences_State_ClaimExpiresUtc",
                table: "test_company_schedule_occurrences",
                columns: new[] { "State", "ClaimExpiresUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_test_company_schedules_CompanyId_IdempotencyKey",
                table: "test_company_schedules",
                columns: new[] { "CompanyId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_company_schedules_State_NextDueUtc",
                table: "test_company_schedules",
                columns: new[] { "State", "NextDueUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "test_company_schedule_occurrences");

            migrationBuilder.DropTable(
                name: "test_company_schedules");
        }
    }
}
