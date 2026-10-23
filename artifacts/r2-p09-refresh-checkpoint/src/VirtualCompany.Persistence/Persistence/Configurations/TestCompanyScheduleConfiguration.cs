using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class TestCompanyScheduleConfiguration : IEntityTypeConfiguration<TestCompanySchedule>
{
    public void Configure(EntityTypeBuilder<TestCompanySchedule> b)
    {
        b.ToTable("test_company_schedules"); b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.IdempotencyKey).HasMaxLength(128);
        b.Property(x => x.RequestFingerprint).HasMaxLength(64);
        b.Property(x => x.Timezone).HasMaxLength(128);
        b.Property(x => x.TemplateKey).HasMaxLength(128); b.Property(x => x.TemplateHash).HasMaxLength(64);
        b.Property(x => x.ScenarioKey).HasMaxLength(128); b.Property(x => x.ScenarioHash).HasMaxLength(64);
        b.Property(x => x.InputJson).HasMaxLength(16000);
        b.Property(x => x.State).HasMaxLength(32); b.Property(x => x.ReasonCode).HasMaxLength(128);
        b.HasIndex(x => new { x.CompanyId, x.IdempotencyKey }).IsUnique();
        b.HasIndex(x => new { x.State, x.NextDueUtc });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TestCompanyScheduleOccurrenceConfiguration : IEntityTypeConfiguration<TestCompanyScheduleOccurrence>
{
    public void Configure(EntityTypeBuilder<TestCompanyScheduleOccurrence> b)
    {
        b.ToTable("test_company_schedule_occurrences"); b.HasKey(x => x.Id);
        b.Property(x => x.State).HasMaxLength(32); b.Property(x => x.ReasonCode).HasMaxLength(128);
        b.Property(x => x.ClaimToken).IsConcurrencyToken();
        b.HasIndex(x => new { x.CompanyId, x.ScheduleId, x.Generation, x.DueUtc }).IsUnique();
        b.HasIndex(x => new { x.State, x.ClaimExpiresUtc });
        b.HasIndex(x => new { x.CompanyId, x.LocalDate });
        b.HasOne<TestCompanySchedule>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ScheduleId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TestCompanyRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
    }
}
