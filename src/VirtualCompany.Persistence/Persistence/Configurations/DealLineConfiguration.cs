using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class DealLineConfiguration : IEntityTypeConfiguration<DealLine>
{
    public void Configure(EntityTypeBuilder<DealLine> builder)
    {
        builder.ToTable("deal_lines");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => new { x.CompanyId, x.OfferingId });
        builder.Property(x => x.Currency).HasMaxLength(3);
        builder.Property(x => x.TaxBasis).HasMaxLength(32);
        builder.Property(x => x.UnitPrice).HasPrecision(18, 4);
        builder.Property(x => x.Discount).HasPrecision(18, 2);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.HasOne<Deal>().WithMany(x => x.Lines).HasForeignKey(x => new { x.CompanyId, x.DealId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<CatalogOfferingRevision>().WithMany().HasForeignKey(x => new { x.CompanyId, x.RevisionId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
