using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class TestCompanyResetPreviewConfiguration : IEntityTypeConfiguration<TestCompanyResetPreview>
{
    public void Configure(EntityTypeBuilder<TestCompanyResetPreview> b)
    {
        b.ToTable("test_company_reset_previews"); b.HasKey(x => x.Id);
        b.Property(x => x.Fingerprint).HasMaxLength(64).IsRequired(); b.Property(x => x.SnapshotJson).IsRequired();
        b.HasIndex(x => new { x.CompanyId, x.CreatedUtc });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class TestCompanyResetOperationConfiguration : IEntityTypeConfiguration<TestCompanyResetOperation>
{
    public void Configure(EntityTypeBuilder<TestCompanyResetOperation> b)
    {
        b.ToTable("test_company_reset_operations"); b.HasKey(x => x.Id);
        b.Property(x => x.Fingerprint).HasMaxLength(64).IsRequired(); b.Property(x => x.TemplateVersion).HasMaxLength(64).IsRequired();
        b.Property(x => x.State).HasMaxLength(32).IsRequired(); b.Property(x => x.SnapshotJson).IsRequired();
        b.Property(x => x.FailureCode).HasMaxLength(128); b.Property(x => x.FailureMessage).HasMaxLength(1000);
        b.HasIndex(x => new { x.CompanyId, x.PreviewId }).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.SourceGeneration }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class TestCompanyMailboxResetBarrierConfiguration : IEntityTypeConfiguration<TestCompanyMailboxResetBarrier>
{
    public void Configure(EntityTypeBuilder<TestCompanyMailboxResetBarrier> b)
    {
        b.ToTable("test_company_mailbox_reset_barriers"); b.HasKey(x => new { x.CompanyId, x.MailboxConnectionId });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}
