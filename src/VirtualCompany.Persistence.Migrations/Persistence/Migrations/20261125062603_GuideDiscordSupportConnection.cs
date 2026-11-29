using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GuideDiscordSupportConnection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "StaffRoleId",
                table: "support_discord_tickets",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20);

            migrationBuilder.AddColumn<string>(
                name: "ExpectedGuildId",
                table: "support_discord_installations",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedChannelId",
                table: "support_discord_installations",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [support_discord_tickets] WHERE [StaffRoleId] IS NULL)
                   OR EXISTS (SELECT 1 FROM [support_discord_connections] WHERE [Enabled] = 1 AND [StaffRoleId] IS NULL)
                    THROW 50000, 'This version cannot be downgraded while Discord tickets or active connections use workspace-only staff access.', 1;
                """);

            migrationBuilder.DropColumn(
                name: "ExpectedGuildId",
                table: "support_discord_installations");

            migrationBuilder.DropColumn(
                name: "RequestedChannelId",
                table: "support_discord_installations");

            migrationBuilder.AlterColumn<string>(
                name: "StaffRoleId",
                table: "support_discord_tickets",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20,
                oldNullable: true);
        }
    }
}
