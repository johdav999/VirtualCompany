using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddHmrcSandboxPilot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "hmrc_sandbox_connections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VatRegistrationNumber = table.Column<string>(type: "nvarchar(9)", maxLength: 9, nullable: false),
                    StateHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ProtectedVerifier = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    AuthorizedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StateExpiresUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ProtectedAccessToken = table.Column<string>(type: "nvarchar(max)", maxLength: 4096, nullable: true),
                    TokenExpiresUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hmrc_sandbox_connections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_hmrc_sandbox_connections_companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "hmrc_sandbox_submissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VatReturnId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VatRegistrationNumber = table.Column<string>(type: "nvarchar(9)", maxLength: 9, nullable: false),
                    PeriodKey = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: false),
                    ReviewHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", maxLength: 4096, nullable: false),
                    ProtectedHeaders = table.Column<string>(type: "nvarchar(max)", maxLength: 16000, nullable: false),
                    ApprovedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ReceiptId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    FormBundleNumber = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    FailureCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hmrc_sandbox_submissions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_hmrc_sandbox_submissions_vat_returns_CompanyId_VatReturnId",
                        columns: x => new { x.CompanyId, x.VatReturnId },
                        principalTable: "vat_returns",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_hmrc_sandbox_connections_CompanyId",
                table: "hmrc_sandbox_connections",
                column: "CompanyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_hmrc_sandbox_submissions_CompanyId_VatRegistrationNumber_PeriodKey",
                table: "hmrc_sandbox_submissions",
                columns: new[] { "CompanyId", "VatRegistrationNumber", "PeriodKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_hmrc_sandbox_submissions_CompanyId_VatReturnId",
                table: "hmrc_sandbox_submissions",
                columns: new[] { "CompanyId", "VatReturnId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "hmrc_sandbox_connections");

            migrationBuilder.DropTable(
                name: "hmrc_sandbox_submissions");
        }
    }
}
