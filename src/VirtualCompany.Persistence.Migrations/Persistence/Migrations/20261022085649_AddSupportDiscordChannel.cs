using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSupportDiscordChannel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "provider_deleted",
                table: "support_messages",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "provider_updated_at",
                table: "support_messages",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "support_discord_connections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GuildId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    GuildName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ConnectedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DiscordAdministratorId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    SupportChannelId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    StaffRoleId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SetupChoicesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    CommandRegistered = table.Column<bool>(type: "bit", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    FailureSummary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastSyncUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_discord_connections", x => x.Id);
                    table.UniqueConstraint("AK_support_discord_connections_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_support_discord_connections_companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "companies",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "support_discord_installations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StateHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Consumed = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_discord_installations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_support_discord_installations_companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "companies",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "support_discord_tickets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SupportCaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InteractionId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    RequesterId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    StaffRoleId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ChannelId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    ProvisionState = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    FailureSummary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    LastMessageId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SyncedCaseStatus = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    InitialDraftRequested = table.Column<bool>(type: "bit", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AttemptedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastPolledUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_discord_tickets", x => x.Id);
                    table.UniqueConstraint("AK_support_discord_tickets_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_support_discord_tickets_support_cases_CompanyId_SupportCaseId",
                        columns: x => new { x.CompanyId, x.SupportCaseId },
                        principalTable: "support_cases",
                        principalColumns: new[] { "company_id", "id" });
                    table.ForeignKey(
                        name: "FK_support_discord_tickets_support_discord_connections_CompanyId_ConnectionId",
                        columns: x => new { x.CompanyId, x.ConnectionId },
                        principalTable: "support_discord_connections",
                        principalColumns: new[] { "CompanyId", "Id" });
                });

            migrationBuilder.CreateTable(
                name: "support_discord_deliveries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TicketId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DraftId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Nonce = table.Column<string>(type: "nvarchar(25)", maxLength: 25, nullable: false),
                    BodyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    State = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    ProviderMessageId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    FailureSummary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AttemptedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ResolveAfterSend = table.Column<bool>(type: "bit", nullable: false),
                    CaseRevision = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_discord_deliveries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_support_discord_deliveries_support_discord_tickets_CompanyId_TicketId",
                        columns: x => new { x.CompanyId, x.TicketId },
                        principalTable: "support_discord_tickets",
                        principalColumns: new[] { "CompanyId", "Id" });
                    table.ForeignKey(
                        name: "FK_support_discord_deliveries_support_reply_drafts_CompanyId_DraftId",
                        columns: x => new { x.CompanyId, x.DraftId },
                        principalTable: "support_reply_drafts",
                        principalColumns: new[] { "company_id", "id" });
                });

            migrationBuilder.CreateTable(
                name: "support_discord_inbox_events",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TicketId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventKey = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    MessageId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    SenderId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Body = table.Column<string>(type: "nvarchar(max)", maxLength: 8000, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    IsStaff = table.Column<bool>(type: "bit", nullable: false),
                    OccurredUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Processed = table.Column<bool>(type: "bit", nullable: false),
                    AgentRequested = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_discord_inbox_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_support_discord_inbox_events_support_discord_tickets_CompanyId_TicketId",
                        columns: x => new { x.CompanyId, x.TicketId },
                        principalTable: "support_discord_tickets",
                        principalColumns: new[] { "CompanyId", "Id" });
                });

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_connections_CompanyId",
                table: "support_discord_connections",
                column: "CompanyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_connections_GuildId",
                table: "support_discord_connections",
                column: "GuildId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_deliveries_CompanyId_DraftId",
                table: "support_discord_deliveries",
                columns: new[] { "CompanyId", "DraftId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_deliveries_CompanyId_TicketId",
                table: "support_discord_deliveries",
                columns: new[] { "CompanyId", "TicketId" });

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_inbox_events_CompanyId_EventKey",
                table: "support_discord_inbox_events",
                columns: new[] { "CompanyId", "EventKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_inbox_events_CompanyId_Processed_OccurredUtc",
                table: "support_discord_inbox_events",
                columns: new[] { "CompanyId", "Processed", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_inbox_events_CompanyId_TicketId",
                table: "support_discord_inbox_events",
                columns: new[] { "CompanyId", "TicketId" });

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_installations_CompanyId_ExpiresUtc",
                table: "support_discord_installations",
                columns: new[] { "CompanyId", "ExpiresUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_installations_StateHash",
                table: "support_discord_installations",
                column: "StateHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_tickets_ChannelId",
                table: "support_discord_tickets",
                column: "ChannelId",
                unique: true,
                filter: "[ChannelId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_tickets_CompanyId_ConnectionId",
                table: "support_discord_tickets",
                columns: new[] { "CompanyId", "ConnectionId" });

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_tickets_CompanyId_SupportCaseId",
                table: "support_discord_tickets",
                columns: new[] { "CompanyId", "SupportCaseId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_support_discord_tickets_InteractionId",
                table: "support_discord_tickets",
                column: "InteractionId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "support_discord_deliveries");

            migrationBuilder.DropTable(
                name: "support_discord_inbox_events");

            migrationBuilder.DropTable(
                name: "support_discord_installations");

            migrationBuilder.DropTable(
                name: "support_discord_tickets");

            migrationBuilder.DropTable(
                name: "support_discord_connections");

            migrationBuilder.DropColumn(
                name: "provider_deleted",
                table: "support_messages");

            migrationBuilder.DropColumn(
                name: "provider_updated_at",
                table: "support_messages");
        }
    }
}
