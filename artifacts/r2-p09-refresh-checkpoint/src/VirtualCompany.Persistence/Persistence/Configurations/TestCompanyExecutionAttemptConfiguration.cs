using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class TestCompanyExecutionAttemptConfiguration : IEntityTypeConfiguration<TestCompanyExecutionAttempt>
{
    public void Configure(EntityTypeBuilder<TestCompanyExecutionAttempt> builder)
    {
        builder.ToTable("test_company_execution_attempts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.BusinessKey).HasMaxLength(256);
        builder.Property(x => x.Kind).HasMaxLength(32);
        builder.Property(x => x.State).HasMaxLength(32);
        builder.Property(x => x.ReasonCode).HasMaxLength(128);
        builder.HasIndex(x => new { x.CompanyId, x.Generation, x.BusinessKey });
        builder.HasIndex(x => new { x.CompanyId, x.State });
        builder.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}
