using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class ReportRunConfiguration : IEntityTypeConfiguration<ReportRun>
{
    public void Configure(EntityTypeBuilder<ReportRun> b)
    {
        b.ToTable("report_runs"); b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.Property(x => x.ReportKey).HasMaxLength(100); b.Property(x => x.Module).HasMaxLength(32);
        b.Property(x => x.Title).HasMaxLength(200); b.Property(x => x.IdempotencyKey).HasMaxLength(200);
        b.Property(x => x.RequestHash).HasMaxLength(64); b.Property(x => x.Checksum).HasMaxLength(64);
        b.Property(x => x.Trigger).HasMaxLength(32); b.Property(x => x.Status).HasMaxLength(32);
        b.Property(x => x.FailureCode).HasMaxLength(100); b.Property(x => x.FailureMessage).HasMaxLength(500);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => new { x.CompanyId, x.IdempotencyKey }).IsUnique();
        b.HasIndex(x => new { x.Status, x.NextAttemptUtc, x.LeaseExpiresUtc });
        b.HasIndex(x => new { x.CompanyId, x.Module, x.CreatedUtc });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ReportSchedule>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ScheduleId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
