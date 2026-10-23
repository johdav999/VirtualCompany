using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Infrastructure.Persistence;
internal sealed class MarketingVideoPackageConfiguration : IEntityTypeConfiguration<MarketingVideoPackage>
{
    public void Configure(EntityTypeBuilder<MarketingVideoPackage> b)
    {
        b.ToTable("marketing_video_packages");b.HasKey(x=>x.Id);b.HasAlternateKey(x=>new{x.CompanyId,x.Id});
        b.Property(x=>x.Title).HasMaxLength(200);b.Property(x=>x.BriefJson).HasColumnType("nvarchar(max)");b.Property(x=>x.PostText).HasMaxLength(4000);b.Property(x=>x.InputHash).HasMaxLength(64);
        b.HasIndex(x=>new{x.CompanyId,x.BriefId,x.BriefVersion,x.InputHash}).IsUnique();
        b.HasOne<MarketingContentBrief>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.BriefId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<MarketingVideoProduction>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.PortraitFamilyId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<MarketingVideoProduction>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.SquareFamilyId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<MarketingVideoProduction>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.LandscapeFamilyId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.NoAction);
    }
}
internal sealed class MarketingVideoPackageExportConfiguration : IEntityTypeConfiguration<MarketingVideoPackageExport>
{
    public void Configure(EntityTypeBuilder<MarketingVideoPackageExport> b)
    {
        b.ToTable("marketing_video_package_exports");b.HasKey(x=>x.Id);b.HasAlternateKey(x=>new{x.CompanyId,x.Id});
        b.Property(x=>x.ManifestJson).HasColumnType("nvarchar(max)");b.Property(x=>x.Sha256).HasMaxLength(64);b.Property(x=>x.StorageKey).HasMaxLength(500);
        b.HasIndex(x=>new{x.CompanyId,x.PackageId,x.CreatedUtc});
        b.HasOne<MarketingVideoPackage>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.PackageId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.NoAction);
    }
}
