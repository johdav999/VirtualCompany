using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class TestCompanyAccountingBindingConfiguration : IEntityTypeConfiguration<TestCompanyAccountingBinding>
{
    public void Configure(EntityTypeBuilder<TestCompanyAccountingBinding> b)
    {
        b.ToTable("test_company_accounting_bindings"); b.HasKey(x => x.CompanyId);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.Provider).HasMaxLength(32); b.Property(x => x.Environment).HasMaxLength(64);
        b.Property(x => x.OrganisationId).HasMaxLength(64); b.Property(x => x.OrganisationNumber).HasMaxLength(64);
        b.Property(x => x.Endpoint).HasMaxLength(256); b.Property(x => x.EvidenceReference).HasMaxLength(256);
        b.Property(x => x.CredentialFingerprint).HasMaxLength(64); b.Property(x => x.BindingFingerprint).HasMaxLength(64);
        b.Property(x => x.AllowedOperation).HasMaxLength(64);
        b.HasOne<TestCompanyProfile>().WithOne().HasForeignKey<TestCompanyAccountingBinding>(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class TestCompanyAccountingExportIntentConfiguration : IEntityTypeConfiguration<TestCompanyAccountingExportIntent>
{
    public void Configure(EntityTypeBuilder<TestCompanyAccountingExportIntent> b)
    {
        b.ToTable("test_company_accounting_export_intents"); b.HasKey(x => new { x.CompanyId, x.ExportId });
        b.HasIndex(x => new { x.CompanyId, x.WriteRequestId }).IsUnique();
        b.Property(x => x.BindingFingerprint).HasMaxLength(64);
        b.HasOne<AccountingProviderExport>().WithOne().HasForeignKey<TestCompanyAccountingExportIntent>(x => x.ExportId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TestCompanyAccountingBinding>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}
