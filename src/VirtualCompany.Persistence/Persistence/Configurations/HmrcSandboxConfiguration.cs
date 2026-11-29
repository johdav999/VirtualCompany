using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence.Configurations;

public sealed class HmrcSandboxConnectionConfiguration : IEntityTypeConfiguration<HmrcSandboxConnection>
{
    public void Configure(EntityTypeBuilder<HmrcSandboxConnection> b)
    {
        b.ToTable("hmrc_sandbox_connections"); b.HasKey(x => x.Id); b.HasIndex(x => x.CompanyId).IsUnique();
        b.Property(x => x.VatRegistrationNumber).HasMaxLength(9);
        b.Property(x => x.StateHash).HasMaxLength(64); b.Property(x => x.ProtectedVerifier).HasMaxLength(2048);
        b.Property(x => x.ProtectedAccessToken).HasMaxLength(4096); b.Property(x => x.Version).IsConcurrencyToken();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
    }
}
public sealed class HmrcSandboxSubmissionConfiguration : IEntityTypeConfiguration<HmrcSandboxSubmission>
{
    public void Configure(EntityTypeBuilder<HmrcSandboxSubmission> b)
    {
        b.ToTable("hmrc_sandbox_submissions"); b.HasKey(x => x.Id);
        b.Property(x => x.VatRegistrationNumber).HasMaxLength(9); b.Property(x => x.PeriodKey).HasMaxLength(4);
        b.Property(x => x.ReviewHash).HasMaxLength(64); b.Property(x => x.PayloadJson).HasMaxLength(4096);
        b.Property(x => x.ProtectedHeaders).HasMaxLength(16000); b.Property(x => x.Status).HasMaxLength(32);
        b.Property(x => x.ReceiptId).HasMaxLength(128); b.Property(x => x.FormBundleNumber).HasMaxLength(128);
        b.Property(x => x.FailureCode).HasMaxLength(100); b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => new { x.CompanyId, x.VatRegistrationNumber, x.PeriodKey }).IsUnique();
        b.HasOne<VatReturn>().WithMany().HasForeignKey(x => new { x.CompanyId, x.VatReturnId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
