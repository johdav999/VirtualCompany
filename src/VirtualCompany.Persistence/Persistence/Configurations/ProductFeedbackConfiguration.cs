using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Persistence.Configurations;

internal sealed class ProductFeedbackConfiguration : IEntityTypeConfiguration<ProductFeedback>
{
    public void Configure(EntityTypeBuilder<ProductFeedback> builder)
    {
        builder.ToTable("product_feedback");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Summary).HasMaxLength(ProductPlanningLimits.FeedbackLength);
        builder.HasIndex(x => new { x.CompanyId, x.ProductId, x.CreatedAtUtc });
        builder.HasOne<CatalogProduct>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProductId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
