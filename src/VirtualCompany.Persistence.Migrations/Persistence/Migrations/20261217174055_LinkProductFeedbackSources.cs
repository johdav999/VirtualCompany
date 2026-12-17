using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtualCompany.Persistence.Migrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LinkProductFeedbackSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "feedback_product_id",
                table: "support_cases",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "feedback_product_id",
                table: "sales_activities",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_support_cases_company_id_feedback_product_id",
                table: "support_cases",
                columns: new[] { "company_id", "feedback_product_id" });

            migrationBuilder.CreateIndex(
                name: "IX_sales_activities_company_id_feedback_product_id",
                table: "sales_activities",
                columns: new[] { "company_id", "feedback_product_id" });

            migrationBuilder.AddForeignKey(
                name: "FK_sales_activities_catalog_products_company_id_feedback_product_id",
                table: "sales_activities",
                columns: new[] { "company_id", "feedback_product_id" },
                principalTable: "catalog_products",
                principalColumns: new[] { "company_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_support_cases_catalog_products_company_id_feedback_product_id",
                table: "support_cases",
                columns: new[] { "company_id", "feedback_product_id" },
                principalTable: "catalog_products",
                principalColumns: new[] { "company_id", "id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_sales_activities_catalog_products_company_id_feedback_product_id",
                table: "sales_activities");

            migrationBuilder.DropForeignKey(
                name: "FK_support_cases_catalog_products_company_id_feedback_product_id",
                table: "support_cases");

            migrationBuilder.DropIndex(
                name: "IX_support_cases_company_id_feedback_product_id",
                table: "support_cases");

            migrationBuilder.DropIndex(
                name: "IX_sales_activities_company_id_feedback_product_id",
                table: "sales_activities");

            migrationBuilder.DropColumn(
                name: "feedback_product_id",
                table: "support_cases");

            migrationBuilder.DropColumn(
                name: "feedback_product_id",
                table: "sales_activities");
        }
    }
}
