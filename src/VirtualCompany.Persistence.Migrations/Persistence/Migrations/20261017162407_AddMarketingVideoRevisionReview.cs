using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMarketingVideoRevisionReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ApprovalRequestId",
                table: "marketing_video_productions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalState",
                table: "marketing_video_productions",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "unreviewed");

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "marketing_video_productions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovedEvidenceHash",
                table: "marketing_video_productions",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovedUtc",
                table: "marketing_video_productions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FamilyId",
                table: "marketing_video_productions",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<string>(
                name: "Feedback",
                table: "marketing_video_productions",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "OutputSha256",
                table: "marketing_video_productions",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "ParentProductionId",
                table: "marketing_video_productions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReviewVersion",
                table: "marketing_video_productions",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "VersionNumber",
                table: "marketing_video_productions",
                type: "int",
                nullable: false,
                defaultValue: 1);

            // Existing videos become independent version-one families; preserve their exact imported checksum.
            migrationBuilder.Sql("UPDATE marketing_video_productions SET FamilyId = id;");
            migrationBuilder.Sql(@"UPDATE v SET OutputSha256 = a.checksum
                FROM marketing_video_productions v JOIN marketing_creative_assets a
                ON a.company_id = v.company_id AND a.id = v.AssetId;");

            migrationBuilder.CreateIndex(
                name: "IX_marketing_video_productions_company_id_FamilyId_VersionNumber",
                table: "marketing_video_productions",
                columns: new[] { "company_id", "FamilyId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_marketing_video_productions_company_id_ParentProductionId",
                table: "marketing_video_productions",
                columns: new[] { "company_id", "ParentProductionId" },
                unique: true,
                filter: "[ParentProductionId] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_marketing_video_productions_marketing_video_productions_company_id_ParentProductionId",
                table: "marketing_video_productions",
                columns: new[] { "company_id", "ParentProductionId" },
                principalTable: "marketing_video_productions",
                principalColumns: new[] { "company_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_marketing_video_productions_marketing_video_productions_company_id_ParentProductionId",
                table: "marketing_video_productions");

            migrationBuilder.DropIndex(
                name: "IX_marketing_video_productions_company_id_FamilyId_VersionNumber",
                table: "marketing_video_productions");

            migrationBuilder.DropIndex(
                name: "IX_marketing_video_productions_company_id_ParentProductionId",
                table: "marketing_video_productions");

            migrationBuilder.DropColumn(
                name: "ApprovalRequestId",
                table: "marketing_video_productions");

            migrationBuilder.DropColumn(
                name: "ApprovalState",
                table: "marketing_video_productions");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "marketing_video_productions");

            migrationBuilder.DropColumn(
                name: "ApprovedEvidenceHash",
                table: "marketing_video_productions");

            migrationBuilder.DropColumn(
                name: "ApprovedUtc",
                table: "marketing_video_productions");

            migrationBuilder.DropColumn(
                name: "FamilyId",
                table: "marketing_video_productions");

            migrationBuilder.DropColumn(
                name: "Feedback",
                table: "marketing_video_productions");

            migrationBuilder.DropColumn(
                name: "OutputSha256",
                table: "marketing_video_productions");

            migrationBuilder.DropColumn(
                name: "ParentProductionId",
                table: "marketing_video_productions");

            migrationBuilder.DropColumn(
                name: "ReviewVersion",
                table: "marketing_video_productions");

            migrationBuilder.DropColumn(
                name: "VersionNumber",
                table: "marketing_video_productions");
        }
    }
}
