using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTestCompanyExecutionPolicyP02 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "test_company_action_policies",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    EmailSendingAllowed = table.Column<bool>(type: "bit", nullable: false),
                    EmailDraftsAllowed = table.Column<bool>(type: "bit", nullable: false),
                    ConfiguredByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_company_action_policies", x => x.CompanyId);
                    table.ForeignKey(
                        name: "FK_test_company_action_policies_test_company_profiles_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "test_company_profiles",
                        principalColumn: "CompanyId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "test_company_approved_connections",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    SenderAddress = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    BindingFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_company_approved_connections", x => new { x.CompanyId, x.ConnectionId });
                    table.ForeignKey(
                        name: "FK_test_company_approved_connections_mailbox_connections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "mailbox_connections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_test_company_approved_connections_test_company_action_policies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "test_company_action_policies",
                        principalColumn: "CompanyId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "test_company_approved_recipients",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Address = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_company_approved_recipients", x => new { x.CompanyId, x.Address });
                    table.ForeignKey(
                        name: "FK_test_company_approved_recipients_test_company_action_policies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "test_company_action_policies",
                        principalColumn: "CompanyId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_test_company_approved_connections_ConnectionId",
                table: "test_company_approved_connections",
                column: "ConnectionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "test_company_approved_connections");

            migrationBuilder.DropTable(
                name: "test_company_approved_recipients");

            migrationBuilder.DropTable(
                name: "test_company_action_policies");
        }
    }
}
