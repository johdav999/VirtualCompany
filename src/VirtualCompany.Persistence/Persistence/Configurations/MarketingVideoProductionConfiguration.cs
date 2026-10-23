using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class MarketingVideoProductionConfiguration : IEntityTypeConfiguration<MarketingVideoProduction>
{
    public void Configure(EntityTypeBuilder<MarketingVideoProduction> b)
    {
        MarketingStrategicConfiguration.Identity(b, "marketing_video_productions");
        b.Property(x => x.FamilyId).HasDefaultValue(Guid.Empty);
        b.Property(x => x.VersionNumber).HasDefaultValue(1);
        b.Property(x => x.ReviewVersion).HasDefaultValue(1).IsConcurrencyToken();
        b.Property(x => x.Feedback).HasMaxLength(2000).HasDefaultValue("");
        b.Property(x => x.OutputSha256).HasMaxLength(64).HasDefaultValue("");
        b.Property(x => x.ApprovalState).HasMaxLength(32).HasDefaultValue("unreviewed");
        b.Property(x => x.ApprovedEvidenceHash).HasMaxLength(64);
        b.HasIndex(x => new { x.CompanyId, x.FamilyId, x.VersionNumber }).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.ParentProductionId }).IsUnique().HasFilter("[ParentProductionId] IS NOT NULL");
        b.HasOne<MarketingVideoProduction>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ParentProductionId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.NoAction);
        b.Property(x => x.Title).HasMaxLength(200);
        b.Property(x => x.Language).HasMaxLength(20);
        b.Property(x => x.Format).HasMaxLength(20);
        b.Property(x => x.Workflow).HasMaxLength(20);
        b.Property(x => x.State).HasMaxLength(32);
        b.Property(x => x.InputHash).HasMaxLength(64);
        b.Property(x => x.InputJson).HasColumnType("nvarchar(max)");
        b.Property(x => x.QaJson).HasColumnType("nvarchar(max)");
        b.Property(x => x.FailureCode).HasMaxLength(100);
        b.Property(x => x.FailureSummary).HasMaxLength(1000);
        b.Property(x => x.LeaseToken).IsConcurrencyToken();
        b.Property(x => x.CancelRequested).IsConcurrencyToken();
        b.HasIndex(x => new { x.CompanyId, x.BriefId, x.BriefVersion, x.InputHash }).IsUnique();
        b.HasIndex(x => new { x.State, x.NextPollUtc, x.LeaseExpiresUtc });
        b.HasOne<MarketingContentBrief>().WithMany().HasForeignKey(x => new { x.CompanyId, x.BriefId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.NoAction);
    }
}
