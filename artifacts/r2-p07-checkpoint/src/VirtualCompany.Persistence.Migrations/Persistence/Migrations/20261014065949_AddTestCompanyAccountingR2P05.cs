using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTestCompanyAccountingR2P05 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.CreateTable(
                name: "test_company_accounting_bindings",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganisationId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    OrganisationNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Environment = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Endpoint = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CredentialFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    BindingFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    EvidenceReference = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    AllowedOperation = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ReviewedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VerifiedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Revoked = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_company_accounting_bindings", x => x.CompanyId);
                    table.ForeignKey(
                        name: "FK_test_company_accounting_bindings_test_company_profiles_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "test_company_profiles",
                        principalColumn: "CompanyId",
                        onDelete: ReferentialAction.Restrict);
                });



            migrationBuilder.CreateTable(
                name: "test_company_accounting_export_intents",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExportId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WriteRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    BindingRevision = table.Column<long>(type: "bigint", nullable: false),
                    AuthorityVersion = table.Column<long>(type: "bigint", nullable: false),
                    BindingFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_company_accounting_export_intents", x => new { x.CompanyId, x.ExportId });
                    table.ForeignKey(
                        name: "FK_test_company_accounting_export_intents_accounting_provider_exports_ExportId",
                        column: x => x.ExportId,
                        principalTable: "accounting_provider_exports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_test_company_accounting_export_intents_test_company_accounting_bindings_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "test_company_accounting_bindings",
                        principalColumn: "CompanyId",
                        onDelete: ReferentialAction.Restrict);
                });








            migrationBuilder.CreateIndex(
                name: "IX_test_company_accounting_export_intents_CompanyId_WriteRequestId",
                table: "test_company_accounting_export_intents",
                columns: new[] { "CompanyId", "WriteRequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_company_accounting_export_intents_ExportId",
                table: "test_company_accounting_export_intents",
                column: "ExportId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {


            migrationBuilder.DropTable(
                name: "test_company_accounting_export_intents");


            migrationBuilder.DropTable(
                name: "test_company_accounting_bindings");
        }
    }
}
