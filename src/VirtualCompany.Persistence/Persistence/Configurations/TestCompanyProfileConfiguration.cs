using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class TestCompanyProfileConfiguration : IEntityTypeConfiguration<TestCompanyProfile>
{
    public void Configure(EntityTypeBuilder<TestCompanyProfile> builder)
    {
        builder.ToTable("test_company_profiles");
        builder.HasKey(x => x.CompanyId);
        builder.Property(x => x.ExecutionLifecycle).HasMaxLength(32).HasDefaultValue("active");
        builder.Property(x => x.ExecutionGeneration).HasDefaultValue(0L);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(128).IsRequired();
        builder.Property(x => x.RequestFingerprint).HasMaxLength(64).IsRequired();
        builder.Property(x => x.OnboardingResultJson).HasMaxLength(16000).IsRequired();
        builder.HasIndex(x => x.OperationId).IsUnique();
        builder.HasIndex(x => new { x.CreatedByUserId, x.IdempotencyKey }).IsUnique();
        builder.HasOne<Company>().WithOne().HasForeignKey<TestCompanyProfile>(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
