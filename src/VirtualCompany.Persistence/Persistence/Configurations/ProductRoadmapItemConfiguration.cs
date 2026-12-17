using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Persistence.Configurations;

internal sealed class ProductRoadmapItemConfiguration : IEntityTypeConfiguration<ProductRoadmapItem>
{
    public void Configure(EntityTypeBuilder<ProductRoadmapItem> builder)
    {
        builder.ToTable("product_roadmap_items");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Title).HasMaxLength(ProductPlanningLimits.TitleLength);
        builder.Property(x => x.NextAction).HasMaxLength(ProductPlanningLimits.NextActionLength);
        builder.Property(x => x.TrackerUrl).HasMaxLength(ProductPlanningLimits.TrackerUrlLength);
        builder.Property(x => x.UpdatedAtUtc).IsConcurrencyToken();
        builder.HasIndex(x => new { x.CompanyId, x.ProductId, x.IsCompleted, x.Horizon, x.UpdatedAtUtc });
        builder.HasOne<CatalogProduct>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProductId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Owner).WithMany().HasForeignKey(x => new { x.CompanyId, x.OwnerId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
