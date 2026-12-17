using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SupportSmeOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_support_messages_company_id_provider_message_id",
                table: "support_messages");

            migrationBuilder.AddColumn<int>(
                name: "next_response_minutes",
                table: "support_sla_policies",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "agent_work_pending",
                table: "support_messages",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "claimed_case_id",
                table: "support_messages",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "mailbox_connection_id",
                table: "support_messages",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "sender_reviewed_utc",
                table: "support_messages",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "last_triaged_message_id",
                table: "support_cases",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "next_response_due_at",
                table: "support_cases",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "pending_response_since",
                table: "support_cases",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "support_tier",
                table: "customer_companies",
                type: "nvarchar(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "support_customer_access",
                columns: table => new
                {
                    CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Recipient = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Version = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RevokedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeliveredUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Score = table.Column<int>(type: "int", nullable: true),
                    RatedUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_customer_access", x => x.CaseId);
                    table.ForeignKey(
                        name: "FK_support_customer_access_support_cases_CompanyId_CaseId",
                        columns: x => new { x.CompanyId, x.CaseId },
                        principalTable: "support_cases",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "support_customer_articles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceVersion = table.Column<int>(type: "int", nullable: false),
                    Question = table.Column<string>(type: "nvarchar(180)", maxLength: 180, nullable: false),
                    Answer = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_customer_articles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_support_customer_articles_knowledge_documents_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "knowledge_documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "support_intake_failures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Stage = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RetryUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_intake_failures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_support_intake_failures_companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "support_mail_attachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProviderId = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_mail_attachments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_support_mail_attachments_support_messages_CompanyId_MessageId",
                        columns: x => new { x.CompanyId, x.MessageId },
                        principalTable: "support_messages",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("""
                EXEC sys.sp_executesql N'
                    UPDATE sm SET mailbox_connection_id = snapshot.mailbox_connection_id
                    FROM support_messages AS sm
                    INNER JOIN email_message_snapshots AS snapshot ON snapshot.id = sm.email_message_snapshot_id
                        AND snapshot.company_id = sm.company_id
                    WHERE sm.mailbox_connection_id IS NULL;

                    WITH arrivals AS (
                        SELECT m.id, m.company_id, m.support_case_id, m.occurred_at,
                            ROW_NUMBER() OVER (PARTITION BY m.company_id, m.support_case_id
                                ORDER BY m.occurred_at DESC, m.created_at DESC, m.id DESC) AS position
                        FROM support_messages m JOIN support_cases c
                            ON c.company_id=m.company_id AND c.id=m.support_case_id
                        WHERE c.status NOT IN (''closed'', ''resolved'')
                            AND m.direction=''inbound'' AND m.channel=''email''
                    )
                    UPDATE m SET agent_work_pending=1 FROM support_messages m JOIN arrivals a
                        ON m.company_id=a.company_id AND m.id=a.id
                    WHERE a.position=1 AND NOT EXISTS (
                        SELECT 1 FROM support_reply_drafts d WHERE d.company_id=a.company_id
                            AND d.support_case_id=a.support_case_id AND d.created_at>=a.occurred_at)
                        AND NOT EXISTS (SELECT 1 FROM support_messages sent WHERE sent.company_id=a.company_id
                            AND sent.support_case_id=a.support_case_id AND sent.direction=''outbound'' AND sent.occurred_at>=a.occurred_at)
                        AND NOT EXISTS (SELECT 1 FROM support_agent_executions e WHERE e.company_id=a.company_id
                            AND e.support_case_id=a.support_case_id AND e.status=''completed''
                            AND e.idempotency_key=CONCAT(''support-inbound:'', LOWER(REPLACE(CONVERT(varchar(36),a.id),''-'',''''))));';
                """);

            // SQL Server binds filtered index predicates before executing earlier ALTER TABLEs
            // in the same deployment batch. Bind them after the new columns exist.
            migrationBuilder.Sql("""
                EXEC sys.sp_executesql N'
                    CREATE INDEX [IX_support_messages_agent_work_pending_created_at]
                        ON [support_messages] ([agent_work_pending], [created_at]) WHERE agent_work_pending = 1;
                    CREATE UNIQUE INDEX [IX_support_messages_company_id_mailbox_connection_id_provider_message_id]
                        ON [support_messages] ([company_id], [mailbox_connection_id], [provider_message_id])
                        WHERE provider_message_id IS NOT NULL AND mailbox_connection_id IS NOT NULL;
                    CREATE UNIQUE INDEX [IX_support_messages_company_id_provider_message_id]
                        ON [support_messages] ([company_id], [provider_message_id])
                        WHERE provider_message_id IS NOT NULL AND mailbox_connection_id IS NULL;';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_support_customer_access_CompanyId_CaseId",
                table: "support_customer_access",
                columns: new[] { "CompanyId", "CaseId" });

            migrationBuilder.CreateIndex(
                name: "IX_support_customer_access_CompanyId_DeliveredUtc",
                table: "support_customer_access",
                columns: new[] { "CompanyId", "DeliveredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_support_customer_articles_CompanyId_DocumentId",
                table: "support_customer_articles",
                columns: new[] { "CompanyId", "DocumentId" });

            migrationBuilder.CreateIndex(
                name: "IX_support_customer_articles_DocumentId",
                table: "support_customer_articles",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_support_intake_failures_CompanyId_ItemId_Stage",
                table: "support_intake_failures",
                columns: new[] { "CompanyId", "ItemId", "Stage" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_support_mail_attachments_CompanyId_MessageId_ProviderId",
                table: "support_mail_attachments",
                columns: new[] { "CompanyId", "MessageId", "ProviderId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "support_customer_access");

            migrationBuilder.DropTable(
                name: "support_customer_articles");

            migrationBuilder.DropTable(
                name: "support_intake_failures");

            migrationBuilder.DropTable(
                name: "support_mail_attachments");

            migrationBuilder.DropIndex(
                name: "IX_support_messages_agent_work_pending_created_at",
                table: "support_messages");

            migrationBuilder.DropIndex(
                name: "IX_support_messages_company_id_mailbox_connection_id_provider_message_id",
                table: "support_messages");

            migrationBuilder.DropIndex(
                name: "IX_support_messages_company_id_provider_message_id",
                table: "support_messages");

            migrationBuilder.DropColumn(
                name: "next_response_minutes",
                table: "support_sla_policies");

            migrationBuilder.DropColumn(
                name: "agent_work_pending",
                table: "support_messages");

            migrationBuilder.DropColumn(
                name: "claimed_case_id",
                table: "support_messages");

            migrationBuilder.DropColumn(
                name: "mailbox_connection_id",
                table: "support_messages");

            migrationBuilder.DropColumn(
                name: "sender_reviewed_utc",
                table: "support_messages");

            migrationBuilder.DropColumn(
                name: "last_triaged_message_id",
                table: "support_cases");

            migrationBuilder.DropColumn(
                name: "next_response_due_at",
                table: "support_cases");

            migrationBuilder.DropColumn(
                name: "pending_response_since",
                table: "support_cases");

            migrationBuilder.DropColumn(
                name: "support_tier",
                table: "customer_companies");

            migrationBuilder.CreateIndex(
                name: "IX_support_messages_company_id_provider_message_id",
                table: "support_messages",
                columns: new[] { "company_id", "provider_message_id" },
                unique: true,
                filter: "provider_message_id IS NOT NULL");

        }
    }
}
