using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSimulatedBankR2P04 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "simulated_bank_bindings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    PaymentOutcome = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ConfiguredByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Fingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RevokedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ResetId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_simulated_bank_bindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_simulated_bank_bindings_bank_connections_Id",
                        column: x => x.Id,
                        principalTable: "bank_connections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_simulated_bank_bindings_company_bank_accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "company_bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "simulated_bank_payments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BindingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_simulated_bank_payments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_simulated_bank_payments_payment_batch_executions_Id",
                        column: x => x.Id,
                        principalTable: "payment_batch_executions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_simulated_bank_payments_simulated_bank_bindings_BindingId",
                        column: x => x.BindingId,
                        principalTable: "simulated_bank_bindings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "simulated_bank_transactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BindingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BusinessKey = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    BookedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Counterparty = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Fingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_simulated_bank_transactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_simulated_bank_transactions_simulated_bank_bindings_BindingId",
                        column: x => x.BindingId,
                        principalTable: "simulated_bank_bindings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_simulated_bank_bindings_AccountId",
                table: "simulated_bank_bindings",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_simulated_bank_bindings_CompanyId_Generation_AccountId",
                table: "simulated_bank_bindings",
                columns: new[] { "CompanyId", "Generation", "AccountId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_simulated_bank_payments_BindingId",
                table: "simulated_bank_payments",
                column: "BindingId");

            migrationBuilder.CreateIndex(
                name: "IX_simulated_bank_payments_CompanyId_BindingId",
                table: "simulated_bank_payments",
                columns: new[] { "CompanyId", "BindingId" });

            migrationBuilder.CreateIndex(
                name: "IX_simulated_bank_transactions_BindingId",
                table: "simulated_bank_transactions",
                column: "BindingId");

            migrationBuilder.CreateIndex(
                name: "IX_simulated_bank_transactions_CompanyId_BindingId_BookedUtc",
                table: "simulated_bank_transactions",
                columns: new[] { "CompanyId", "BindingId", "BookedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_simulated_bank_transactions_CompanyId_BindingId_BusinessKey",
                table: "simulated_bank_transactions",
                columns: new[] { "CompanyId", "BindingId", "BusinessKey" },
                unique: true);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "simulated_bank_payments");

            migrationBuilder.DropTable(
                name: "simulated_bank_transactions");

            migrationBuilder.DropTable(
                name: "simulated_bank_bindings");

        }
    }
}
