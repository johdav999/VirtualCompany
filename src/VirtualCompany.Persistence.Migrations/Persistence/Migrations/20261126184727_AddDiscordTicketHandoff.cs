using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDiscordTicketHandoff : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "HandoffAttemptCount",
                table: "support_discord_tickets",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "HandoffAttemptedUtc",
                table: "support_discord_tickets",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HandoffFailureCode",
                table: "support_discord_tickets",
                type: "nvarchar(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HandoffMessageId",
                table: "support_discord_tickets",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "HandoffRetryUtc",
                table: "support_discord_tickets",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HandoffState",
                table: "support_discord_tickets",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceChannelId",
                table: "support_discord_tickets",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HandoffAttemptCount",
                table: "support_discord_tickets");

            migrationBuilder.DropColumn(
                name: "HandoffAttemptedUtc",
                table: "support_discord_tickets");

            migrationBuilder.DropColumn(
                name: "HandoffFailureCode",
                table: "support_discord_tickets");

            migrationBuilder.DropColumn(
                name: "HandoffMessageId",
                table: "support_discord_tickets");

            migrationBuilder.DropColumn(
                name: "HandoffRetryUtc",
                table: "support_discord_tickets");

            migrationBuilder.DropColumn(
                name: "HandoffState",
                table: "support_discord_tickets");

            migrationBuilder.DropColumn(
                name: "SourceChannelId",
                table: "support_discord_tickets");
        }
    }
}
