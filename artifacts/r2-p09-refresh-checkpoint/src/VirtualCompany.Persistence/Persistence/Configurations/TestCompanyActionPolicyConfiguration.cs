using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class TestCompanyActionPolicyConfiguration : IEntityTypeConfiguration<TestCompanyActionPolicy>
{
    public void Configure(EntityTypeBuilder<TestCompanyActionPolicy> builder)
    {
        builder.ToTable("test_company_action_policies");
        builder.HasKey(x => x.CompanyId);
        builder.Property(x => x.Revision).IsConcurrencyToken();
        builder.HasOne<TestCompanyProfile>().WithOne().HasForeignKey<TestCompanyActionPolicy>(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Recipients).WithOne().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Connections).WithOne().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TestCompanyApprovedRecipientConfiguration : IEntityTypeConfiguration<TestCompanyApprovedRecipient>
{
    public void Configure(EntityTypeBuilder<TestCompanyApprovedRecipient> builder)
    {
        builder.ToTable("test_company_approved_recipients");
        builder.HasKey(x => new { x.CompanyId, x.Address });
        builder.Property(x => x.Address).HasMaxLength(256);
    }
}

internal sealed class TestCompanyApprovedConnectionConfiguration : IEntityTypeConfiguration<TestCompanyApprovedConnection>
{
    public void Configure(EntityTypeBuilder<TestCompanyApprovedConnection> builder)
    {
        builder.ToTable("test_company_approved_connections");
        builder.HasKey(x => new { x.CompanyId, x.ConnectionId });
        builder.Property(x => x.Provider).HasMaxLength(32);
        builder.Property(x => x.SenderAddress).HasMaxLength(256);
        builder.Property(x => x.BindingFingerprint).HasMaxLength(64);
        builder.HasOne<MailboxConnection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Restrict);
    }
}
