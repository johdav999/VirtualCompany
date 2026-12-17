using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class SupportCustomerAccessConfiguration : IEntityTypeConfiguration<SupportCustomerAccess>
{
    public void Configure(EntityTypeBuilder<SupportCustomerAccess> b)
    {
        b.ToTable("support_customer_access");
        b.HasKey(x => x.CaseId);
        b.HasIndex(x => new { x.CompanyId, x.DeliveredUtc });
        b.Property(x => x.Recipient).HasMaxLength(256);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.Score).IsConcurrencyToken();
        b.HasOne<SupportCase>().WithMany().HasForeignKey(x => new { x.CompanyId, x.CaseId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Cascade);
    }
}
