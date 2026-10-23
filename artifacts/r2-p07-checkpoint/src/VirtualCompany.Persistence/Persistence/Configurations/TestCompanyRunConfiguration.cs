using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class TestCompanyRunConfiguration : IEntityTypeConfiguration<TestCompanyRun>
{
    public void Configure(EntityTypeBuilder<TestCompanyRun> b)
    {
        b.ToTable("test_company_runs"); b.HasKey(x => x.Id); b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.Property(x => x.DefinitionHash).HasMaxLength(64);
        b.Property(x => x.Currency).HasMaxLength(3);
        b.Property(x => x.Kind).HasMaxLength(64); b.Property(x => x.TemplateVersion).HasMaxLength(96);
        b.Property(x => x.IdempotencyKey).HasMaxLength(128); b.Property(x => x.RequestFingerprint).HasMaxLength(64);
        b.Property(x => x.CorrelationId).HasMaxLength(128); b.Property(x => x.Status).HasMaxLength(32);
        b.HasIndex(x => new { x.CompanyId, x.ExecutionGeneration, x.IdempotencyKey }).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.ExecutionGeneration, x.Kind, x.IsBaseline }).IsUnique().HasFilter("[IsBaseline] = 1");
        b.HasIndex(x => new { x.CompanyId, x.CreatedUtc });
        b.HasOne<TestCompanyProfile>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Steps).WithOne().HasForeignKey(x => new { x.CompanyId, x.RunId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class TestCompanyRunStepConfiguration : IEntityTypeConfiguration<TestCompanyRunStep>
{
    public void Configure(EntityTypeBuilder<TestCompanyRunStep> b)
    {
        b.ToTable("test_company_run_steps"); b.HasKey(x => new { x.CompanyId, x.RunId, x.Key });
        b.Property(x => x.Key).HasMaxLength(64); b.Property(x => x.Status).HasMaxLength(32);
        b.Property(x => x.RecoveryCount).HasDefaultValue(0);
        b.Property(x => x.FailureCode).HasMaxLength(96); b.Property(x => x.FailureMessage).HasMaxLength(1000);
        b.Property(x => x.WaitingCondition).HasMaxLength(96); b.Property(x => x.Attempts).IsConcurrencyToken();
        b.Property(x => x.ExternalMessageId).HasMaxLength(512); b.Property(x => x.ProviderReference).HasMaxLength(512);
        b.HasIndex(x => new { x.CompanyId, x.RunId, x.Order }).IsUnique();
        b.HasMany(x => x.Records).WithOne().HasForeignKey(x => new { x.CompanyId, x.RunId, x.StepKey }).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class TestCompanyRunRecordConfiguration : IEntityTypeConfiguration<TestCompanyRunRecord>
{
    public void Configure(EntityTypeBuilder<TestCompanyRunRecord> b)
    {
        b.ToTable("test_company_run_records"); b.HasKey(x => new { x.CompanyId, x.RunId, x.StepKey, x.RecordType, x.RecordId });
        b.Property(x => x.StepKey).HasMaxLength(64); b.Property(x => x.RecordType).HasMaxLength(64); b.Property(x => x.Purpose).HasMaxLength(64);
        b.HasIndex(x => new { x.CompanyId, x.RecordType, x.RecordId });
    }
}
