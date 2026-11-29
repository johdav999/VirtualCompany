using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Infrastructure.Persistence;
internal sealed class ReportArtifactConfiguration : IEntityTypeConfiguration<ReportArtifact>
{
    public void Configure(EntityTypeBuilder<ReportArtifact> b)
    {
        b.ToTable("report_artifacts"); b.HasKey(x => x.Id);
        b.Property(x => x.Format).HasMaxLength(16); b.Property(x => x.FileName).HasMaxLength(255);
        b.Property(x => x.ContentType).HasMaxLength(100); b.Property(x => x.Checksum).HasMaxLength(64);
        b.HasIndex(x => new { x.CompanyId, x.RunId, x.Format }).IsUnique();
        b.HasOne<ReportRun>().WithMany().HasForeignKey(x => new { x.CompanyId, x.RunId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Cascade);
    }
}
