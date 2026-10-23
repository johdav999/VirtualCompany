using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMarketingVideoPackages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "marketing_video_packages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BriefId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BriefVersion = table.Column<int>(type: "int", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    BriefJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PostText = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    InputHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    PortraitFamilyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SquareFamilyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LandscapeFamilyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_marketing_video_packages", x => x.Id);
                    table.UniqueConstraint("AK_marketing_video_packages_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_marketing_video_packages_marketing_content_briefs_CompanyId_BriefId",
                        columns: x => new { x.CompanyId, x.BriefId },
                        principalTable: "marketing_content_briefs",
                        principalColumns: new[] { "company_id", "id" });
                    table.ForeignKey(
                        name: "FK_marketing_video_packages_marketing_video_productions_CompanyId_LandscapeFamilyId",
                        columns: x => new { x.CompanyId, x.LandscapeFamilyId },
                        principalTable: "marketing_video_productions",
                        principalColumns: new[] { "company_id", "id" });
                    table.ForeignKey(
                        name: "FK_marketing_video_packages_marketing_video_productions_CompanyId_PortraitFamilyId",
                        columns: x => new { x.CompanyId, x.PortraitFamilyId },
                        principalTable: "marketing_video_productions",
                        principalColumns: new[] { "company_id", "id" });
                    table.ForeignKey(
                        name: "FK_marketing_video_packages_marketing_video_productions_CompanyId_SquareFamilyId",
                        columns: x => new { x.CompanyId, x.SquareFamilyId },
                        principalTable: "marketing_video_productions",
                        principalColumns: new[] { "company_id", "id" });
                });

            migrationBuilder.CreateTable(
                name: "marketing_video_package_exports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PackageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ManifestJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Sha256 = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    StorageKey = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_marketing_video_package_exports", x => x.Id);
                    table.UniqueConstraint("AK_marketing_video_package_exports_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_marketing_video_package_exports_marketing_video_packages_CompanyId_PackageId",
                        columns: x => new { x.CompanyId, x.PackageId },
                        principalTable: "marketing_video_packages",
                        principalColumns: new[] { "CompanyId", "Id" });
                });

            migrationBuilder.CreateIndex(
                name: "IX_marketing_video_package_exports_CompanyId_PackageId_CreatedUtc",
                table: "marketing_video_package_exports",
                columns: new[] { "CompanyId", "PackageId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_marketing_video_packages_CompanyId_BriefId_BriefVersion_InputHash",
                table: "marketing_video_packages",
                columns: new[] { "CompanyId", "BriefId", "BriefVersion", "InputHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_marketing_video_packages_CompanyId_LandscapeFamilyId",
                table: "marketing_video_packages",
                columns: new[] { "CompanyId", "LandscapeFamilyId" });

            migrationBuilder.CreateIndex(
                name: "IX_marketing_video_packages_CompanyId_PortraitFamilyId",
                table: "marketing_video_packages",
                columns: new[] { "CompanyId", "PortraitFamilyId" });

            migrationBuilder.CreateIndex(
                name: "IX_marketing_video_packages_CompanyId_SquareFamilyId",
                table: "marketing_video_packages",
                columns: new[] { "CompanyId", "SquareFamilyId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "marketing_video_package_exports");

            migrationBuilder.DropTable(
                name: "marketing_video_packages");
        }
    }
}
