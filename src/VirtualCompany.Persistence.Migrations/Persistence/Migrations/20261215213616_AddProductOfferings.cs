using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProductOfferings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "brief_version",
                table: "website_lead_submissions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "marketing_variant_id",
                table: "website_lead_submissions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "offer_approval_id",
                table: "website_lead_submissions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "offering_revision_id",
                table: "website_lead_submissions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "sales_campaign_id",
                table: "website_lead_submissions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "offering_revision_id",
                table: "sales_campaign_offers",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "source_inquiry_id",
                table: "marketing_sales_handoffs",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "source_inquiry_id",
                table: "deals",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "terms_version",
                table: "deals",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "catalog_products",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    company_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    code = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    owner_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    source_document_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_products", x => x.id);
                    table.UniqueConstraint("AK_catalog_products_company_id_id", x => new { x.company_id, x.id });
                    table.ForeignKey(
                        name: "FK_catalog_products_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "catalog_offerings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    company_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    product_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    code = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_offerings", x => x.id);
                    table.UniqueConstraint("AK_catalog_offerings_company_id_id", x => new { x.company_id, x.id });
                    table.UniqueConstraint("AK_catalog_offerings_company_id_product_id_id", x => new { x.company_id, x.product_id, x.id });
                    table.ForeignKey(
                        name: "FK_catalog_offerings_catalog_products_company_id_product_id",
                        columns: x => new { x.company_id, x.product_id },
                        principalTable: "catalog_products",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "catalog_product_revisions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    company_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    product_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    product_type = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    capabilities = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    limitations = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    artwork_url = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_product_revisions", x => x.id);
                    table.UniqueConstraint("AK_catalog_product_revisions_company_id_id", x => new { x.company_id, x.id });
                    table.UniqueConstraint("AK_catalog_product_revisions_company_id_product_id_id", x => new { x.company_id, x.product_id, x.id });
                    table.ForeignKey(
                        name: "FK_catalog_product_revisions_catalog_products_company_id_product_id",
                        columns: x => new { x.company_id, x.product_id },
                        principalTable: "catalog_products",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "catalog_offering_revisions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    company_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    product_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    product_revision_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    offering_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    revision = table.Column<int>(type: "int", nullable: false),
                    name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    summary = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    conditions = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    unit = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    price_type = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: true),
                    tax_basis = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    market = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    channel = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    valid_from_utc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    valid_to_utc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    status = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    approval_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    created_by = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    created_utc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    import_hash = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_offering_revisions", x => x.id);
                    table.UniqueConstraint("AK_catalog_offering_revisions_company_id_id", x => new { x.company_id, x.id });
                    table.ForeignKey(
                        name: "FK_catalog_offering_revisions_catalog_offerings_company_id_product_id_offering_id",
                        columns: x => new { x.company_id, x.product_id, x.offering_id },
                        principalTable: "catalog_offerings",
                        principalColumns: new[] { "company_id", "product_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_catalog_offering_revisions_catalog_product_revisions_company_id_product_id_product_revision_id",
                        columns: x => new { x.company_id, x.product_id, x.product_revision_id },
                        principalTable: "catalog_product_revisions",
                        principalColumns: new[] { "company_id", "product_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_catalog_offering_revisions_catalog_products_company_id_product_id",
                        columns: x => new { x.company_id, x.product_id },
                        principalTable: "catalog_products",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "deal_lines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DealId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OfferingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ProductName = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Unit = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    Discount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TaxBasis = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_deal_lines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_deal_lines_catalog_offering_revisions_CompanyId_RevisionId",
                        columns: x => new { x.CompanyId, x.RevisionId },
                        principalTable: "catalog_offering_revisions",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_deal_lines_deals_CompanyId_DealId",
                        columns: x => new { x.CompanyId, x.DealId },
                        principalTable: "deals",
                        principalColumns: new[] { "company_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "agent_templates",
                keyColumn: "Id",
                keyValue: new Guid("3cda0f7c-0cb5-4b4f-9cf2-1a5b25f30102"),
                column: "tool_permissions_json",
                value: "{\"allowed\":[\"sales.plan_prospecting_run\",\"sales.start_prospecting_run\",\"sales.list_prospects\",\"sales.research_prospect\",\"sales.recommend_prospect_decision\",\"sales.read_product_catalog\"],\"actions\":[\"read\",\"recommend\",\"execute\"],\"denied\":[],\"deniedActions\":[]}");

            migrationBuilder.UpdateData(
                table: "agent_templates",
                keyColumn: "Id",
                keyValue: new Guid("3cda0f7c-0cb5-4b4f-9cf2-1a5b25f30103"),
                column: "tool_permissions_json",
                value: "{\"allowed\":[\"marketing.read_workspace\",\"marketing.read_product_catalog\",\"marketing.read_objectives\",\"marketing.read_campaigns\",\"marketing.read_content_calendar\",\"marketing.read_audience_evidence\",\"marketing.read_channel_observations\",\"marketing.read_attribution_summary\",\"marketing.search_approved_knowledge\",\"marketing.read_segments\",\"marketing.read_segment_evidence\",\"marketing.prepare_plan\",\"marketing.analyze_audience\",\"marketing.prepare_content_brief\",\"marketing.recommend_campaign_change\",\"marketing.prepare_performance_review\",\"marketing.prepare_experiment\",\"marketing.prepare_operating_review\",\"marketing.prepare_segmentation\",\"marketing.recommend_target_segments\",\"marketing.assess_segment_strategy_impact\"],\"denied\":[],\"actions\":[\"read\",\"recommend\"],\"deniedActions\":[\"execute\"]}");

            migrationBuilder.CreateIndex(
                name: "IX_website_lead_submissions_company_id_offering_revision_id",
                table: "website_lead_submissions",
                columns: new[] { "company_id", "offering_revision_id" });

            migrationBuilder.CreateIndex(
                name: "IX_website_lead_submissions_company_id_sales_campaign_id_offering_revision_id",
                table: "website_lead_submissions",
                columns: new[] { "company_id", "sales_campaign_id", "offering_revision_id" });

            migrationBuilder.CreateIndex(
                name: "IX_sales_campaign_offers_company_id_offering_revision_id",
                table: "sales_campaign_offers",
                columns: new[] { "company_id", "offering_revision_id" });

            migrationBuilder.CreateIndex(
                name: "IX_marketing_sales_handoffs_company_id_source_inquiry_id",
                table: "marketing_sales_handoffs",
                columns: new[] { "company_id", "source_inquiry_id" });

            migrationBuilder.CreateIndex(
                name: "IX_deals_company_id_source_inquiry_id",
                table: "deals",
                columns: new[] { "company_id", "source_inquiry_id" });

            migrationBuilder.CreateIndex(
                name: "IX_catalog_offering_revisions_company_id_import_hash",
                table: "catalog_offering_revisions",
                columns: new[] { "company_id", "import_hash" },
                unique: true,
                filter: "[import_hash] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_catalog_offering_revisions_company_id_offering_id_revision",
                table: "catalog_offering_revisions",
                columns: new[] { "company_id", "offering_id", "revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_catalog_offering_revisions_company_id_product_id_offering_id",
                table: "catalog_offering_revisions",
                columns: new[] { "company_id", "product_id", "offering_id" });

            migrationBuilder.CreateIndex(
                name: "IX_catalog_offering_revisions_company_id_product_id_product_revision_id",
                table: "catalog_offering_revisions",
                columns: new[] { "company_id", "product_id", "product_revision_id" });

            migrationBuilder.CreateIndex(
                name: "IX_catalog_offerings_company_id_code",
                table: "catalog_offerings",
                columns: new[] { "company_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_catalog_products_company_id_code",
                table: "catalog_products",
                columns: new[] { "company_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_deal_lines_CompanyId_DealId",
                table: "deal_lines",
                columns: new[] { "CompanyId", "DealId" });

            migrationBuilder.CreateIndex(
                name: "IX_deal_lines_CompanyId_OfferingId",
                table: "deal_lines",
                columns: new[] { "CompanyId", "OfferingId" });

            migrationBuilder.CreateIndex(
                name: "IX_deal_lines_CompanyId_RevisionId",
                table: "deal_lines",
                columns: new[] { "CompanyId", "RevisionId" });

            migrationBuilder.AddForeignKey(
                name: "FK_deals_website_lead_submissions_company_id_source_inquiry_id",
                table: "deals",
                columns: new[] { "company_id", "source_inquiry_id" },
                principalTable: "website_lead_submissions",
                principalColumns: new[] { "company_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_marketing_sales_handoffs_website_lead_submissions_company_id_source_inquiry_id",
                table: "marketing_sales_handoffs",
                columns: new[] { "company_id", "source_inquiry_id" },
                principalTable: "website_lead_submissions",
                principalColumns: new[] { "company_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_sales_campaign_offers_catalog_offering_revisions_company_id_offering_revision_id",
                table: "sales_campaign_offers",
                columns: new[] { "company_id", "offering_revision_id" },
                principalTable: "catalog_offering_revisions",
                principalColumns: new[] { "company_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_website_lead_submissions_catalog_offering_revisions_company_id_offering_revision_id",
                table: "website_lead_submissions",
                columns: new[] { "company_id", "offering_revision_id" },
                principalTable: "catalog_offering_revisions",
                principalColumns: new[] { "company_id", "id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_deals_website_lead_submissions_company_id_source_inquiry_id",
                table: "deals");

            migrationBuilder.DropForeignKey(
                name: "FK_marketing_sales_handoffs_website_lead_submissions_company_id_source_inquiry_id",
                table: "marketing_sales_handoffs");

            migrationBuilder.DropForeignKey(
                name: "FK_sales_campaign_offers_catalog_offering_revisions_company_id_offering_revision_id",
                table: "sales_campaign_offers");

            migrationBuilder.DropForeignKey(
                name: "FK_website_lead_submissions_catalog_offering_revisions_company_id_offering_revision_id",
                table: "website_lead_submissions");

            migrationBuilder.DropTable(
                name: "deal_lines");

            migrationBuilder.DropTable(
                name: "catalog_offering_revisions");

            migrationBuilder.DropTable(
                name: "catalog_offerings");

            migrationBuilder.DropTable(
                name: "catalog_product_revisions");

            migrationBuilder.DropTable(
                name: "catalog_products");

            migrationBuilder.DropIndex(
                name: "IX_website_lead_submissions_company_id_offering_revision_id",
                table: "website_lead_submissions");

            migrationBuilder.DropIndex(
                name: "IX_website_lead_submissions_company_id_sales_campaign_id_offering_revision_id",
                table: "website_lead_submissions");

            migrationBuilder.DropIndex(
                name: "IX_sales_campaign_offers_company_id_offering_revision_id",
                table: "sales_campaign_offers");

            migrationBuilder.DropIndex(
                name: "IX_marketing_sales_handoffs_company_id_source_inquiry_id",
                table: "marketing_sales_handoffs");

            migrationBuilder.DropIndex(
                name: "IX_deals_company_id_source_inquiry_id",
                table: "deals");

            migrationBuilder.DropColumn(
                name: "brief_version",
                table: "website_lead_submissions");

            migrationBuilder.DropColumn(
                name: "marketing_variant_id",
                table: "website_lead_submissions");

            migrationBuilder.DropColumn(
                name: "offer_approval_id",
                table: "website_lead_submissions");

            migrationBuilder.DropColumn(
                name: "offering_revision_id",
                table: "website_lead_submissions");

            migrationBuilder.DropColumn(
                name: "sales_campaign_id",
                table: "website_lead_submissions");

            migrationBuilder.DropColumn(
                name: "offering_revision_id",
                table: "sales_campaign_offers");

            migrationBuilder.DropColumn(
                name: "source_inquiry_id",
                table: "marketing_sales_handoffs");

            migrationBuilder.DropColumn(
                name: "source_inquiry_id",
                table: "deals");

            migrationBuilder.DropColumn(
                name: "terms_version",
                table: "deals");

            migrationBuilder.UpdateData(
                table: "agent_templates",
                keyColumn: "Id",
                keyValue: new Guid("3cda0f7c-0cb5-4b4f-9cf2-1a5b25f30102"),
                column: "tool_permissions_json",
                value: "{\"allowed\":[\"sales.plan_prospecting_run\",\"sales.start_prospecting_run\",\"sales.list_prospects\",\"sales.research_prospect\",\"sales.recommend_prospect_decision\"],\"actions\":[\"read\",\"recommend\",\"execute\"],\"denied\":[],\"deniedActions\":[]}");

            migrationBuilder.UpdateData(
                table: "agent_templates",
                keyColumn: "Id",
                keyValue: new Guid("3cda0f7c-0cb5-4b4f-9cf2-1a5b25f30103"),
                column: "tool_permissions_json",
                value: "{\"allowed\":[\"marketing.read_workspace\",\"marketing.read_objectives\",\"marketing.read_campaigns\",\"marketing.read_content_calendar\",\"marketing.read_audience_evidence\",\"marketing.read_channel_observations\",\"marketing.read_attribution_summary\",\"marketing.search_approved_knowledge\",\"marketing.read_segments\",\"marketing.read_segment_evidence\",\"marketing.prepare_plan\",\"marketing.analyze_audience\",\"marketing.prepare_content_brief\",\"marketing.recommend_campaign_change\",\"marketing.prepare_performance_review\",\"marketing.prepare_experiment\",\"marketing.prepare_operating_review\",\"marketing.prepare_segmentation\",\"marketing.recommend_target_segments\",\"marketing.assess_segment_strategy_impact\"],\"denied\":[],\"actions\":[\"read\",\"recommend\"],\"deniedActions\":[\"execute\"]}");
        }
    }
}
