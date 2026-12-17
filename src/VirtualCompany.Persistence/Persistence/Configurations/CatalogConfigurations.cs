using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence.Configurations;

internal sealed class CatalogProductConfiguration : IEntityTypeConfiguration<CatalogProduct>
{
    public void Configure(EntityTypeBuilder<CatalogProduct> b)
    {
        b.ToTable("catalog_products");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.CompanyId).HasColumnName("company_id");
        b.Property(x => x.Code).HasColumnName("code").HasMaxLength(64);
        b.Property(x => x.OwnerId).HasColumnName("owner_id");
        b.Property(x => x.SourceDocumentId).HasColumnName("source_document_id");
        b.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CatalogProductRevisionConfiguration : IEntityTypeConfiguration<CatalogProductRevision>
{
    public void Configure(EntityTypeBuilder<CatalogProductRevision> b)
    {
        b.ToTable("catalog_product_revisions");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.CompanyId).HasColumnName("company_id");
        b.Property(x => x.ProductId).HasColumnName("product_id");
        b.Property(x => x.ProductType).HasColumnName("product_type").HasMaxLength(80);
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(200);
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(4000);
        b.Property(x => x.Capabilities).HasColumnName("capabilities").HasMaxLength(4000);
        b.Property(x => x.Limitations).HasColumnName("limitations").HasMaxLength(4000);
        b.Property(x => x.ArtworkUrl).HasColumnName("artwork_url").HasMaxLength(2048);
        b.HasOne<CatalogProduct>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProductId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasAlternateKey(x => new { x.CompanyId, x.ProductId, x.Id });
    }
}

internal sealed class CatalogOfferingConfiguration : IEntityTypeConfiguration<CatalogOffering>
{
    public void Configure(EntityTypeBuilder<CatalogOffering> b)
    {
        b.ToTable("catalog_offerings");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.CompanyId).HasColumnName("company_id");
        b.Property(x => x.ProductId).HasColumnName("product_id");
        b.Property(x => x.Code).HasColumnName("code").HasMaxLength(64);
        b.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
        b.HasOne<CatalogProduct>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProductId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasAlternateKey(x => new { x.CompanyId, x.ProductId, x.Id });
    }
}

internal sealed class CatalogOfferingRevisionConfiguration : IEntityTypeConfiguration<CatalogOfferingRevision>
{
    public void Configure(EntityTypeBuilder<CatalogOfferingRevision> b)
    {
        b.ToTable("catalog_offering_revisions");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.CompanyId).HasColumnName("company_id");
        b.Property(x => x.ProductId).HasColumnName("product_id");
        b.Property(x => x.ProductRevisionId).HasColumnName("product_revision_id");
        b.Property(x => x.OfferingId).HasColumnName("offering_id");
        b.Property(x => x.Revision).HasColumnName("revision");
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(200);
        b.Property(x => x.Summary).HasColumnName("summary").HasMaxLength(4000);
        b.Property(x => x.Conditions).HasColumnName("conditions").HasMaxLength(4000);
        b.Property(x => x.Unit).HasColumnName("unit").HasMaxLength(80);
        b.Property(x => x.PriceType).HasColumnName("price_type").HasMaxLength(80);
        b.Property(x => x.Amount).HasColumnName("amount").HasPrecision(18, 4);
        b.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(3);
        b.Property(x => x.TaxBasis).HasColumnName("tax_basis").HasMaxLength(80);
        b.Property(x => x.Market).HasColumnName("market").HasMaxLength(80);
        b.Property(x => x.Channel).HasColumnName("channel").HasMaxLength(80);
        b.Property(x => x.ValidFromUtc).HasColumnName("valid_from_utc");
        b.Property(x => x.ValidToUtc).HasColumnName("valid_to_utc");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(80).IsConcurrencyToken();
        b.Property(x => x.ApprovalId).HasColumnName("approval_id").IsConcurrencyToken();
        b.Property(x => x.CreatedBy).HasColumnName("created_by");
        b.Property(x => x.CreatedUtc).HasColumnName("created_utc");
        b.Property(x => x.ImportHash).HasColumnName("import_hash").HasMaxLength(80);
        b.HasOne<CatalogProduct>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProductId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CatalogProductRevision>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProductId, x.ProductRevisionId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ProductId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CatalogOffering>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProductId, x.OfferingId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ProductId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.CompanyId, x.OfferingId, x.Revision }).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.ImportHash }).IsUnique().HasFilter("[import_hash] IS NOT NULL");
    }
}
