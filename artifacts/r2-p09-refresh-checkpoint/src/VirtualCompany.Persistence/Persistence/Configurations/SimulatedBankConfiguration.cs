using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class SimulatedBankBindingConfiguration : IEntityTypeConfiguration<SimulatedBankBinding>
{
    public void Configure(EntityTypeBuilder<SimulatedBankBinding> b)
    {
        b.ToTable("simulated_bank_bindings"); b.HasKey(x => x.Id);
        b.Property(x => x.Currency).HasMaxLength(3); b.Property(x => x.PaymentOutcome).HasMaxLength(32);
        b.Property(x => x.Fingerprint).HasMaxLength(64);
        b.HasIndex(x => new { x.CompanyId, x.Generation, x.AccountId }).IsUnique();
        b.HasOne<BankConnection>().WithMany().HasForeignKey(x => x.Id).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CompanyBankAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class SimulatedBankTransactionConfiguration : IEntityTypeConfiguration<SimulatedBankTransaction>
{
    public void Configure(EntityTypeBuilder<SimulatedBankTransaction> b)
    {
        b.ToTable("simulated_bank_transactions"); b.HasKey(x => x.Id);
        b.Property(x => x.BusinessKey).HasMaxLength(128); b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.Currency).HasMaxLength(3); b.Property(x => x.Reference).HasMaxLength(200);
        b.Property(x => x.Counterparty).HasMaxLength(200); b.Property(x => x.Fingerprint).HasMaxLength(64);
        b.HasIndex(x => new { x.CompanyId, x.BindingId, x.BusinessKey }).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.BindingId, x.BookedUtc });
        b.HasOne<SimulatedBankBinding>().WithMany().HasForeignKey(x => x.BindingId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class SimulatedBankPaymentConfiguration : IEntityTypeConfiguration<SimulatedBankPayment>
{
    public void Configure(EntityTypeBuilder<SimulatedBankPayment> b)
    {
        b.ToTable("simulated_bank_payments"); b.HasKey(x => x.Id);
        b.Property(x => x.RequestHash).HasMaxLength(64); b.Property(x => x.Status).HasMaxLength(32);
        b.HasIndex(x => new { x.CompanyId, x.BindingId });
        b.HasOne<SimulatedBankBinding>().WithMany().HasForeignKey(x => x.BindingId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PaymentBatchExecution>().WithMany().HasForeignKey(x => x.Id).OnDelete(DeleteBehavior.Restrict);
    }
}
