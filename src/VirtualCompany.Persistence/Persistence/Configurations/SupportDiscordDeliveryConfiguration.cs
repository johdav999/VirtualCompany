using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Infrastructure.Persistence;
internal sealed class SupportDiscordDeliveryConfiguration : IEntityTypeConfiguration<SupportDiscordDelivery>
{
    public void Configure(EntityTypeBuilder<SupportDiscordDelivery> b)
    {
        b.ToTable("support_discord_deliveries"); b.HasKey(x => x.Id); b.HasIndex(x => new { x.CompanyId, x.DraftId }).IsUnique();
        b.Property(x => x.Nonce).HasMaxLength(25); b.Property(x => x.BodyHash).HasMaxLength(64);
        b.Property(x => x.State).HasMaxLength(40); b.Property(x => x.ProviderMessageId).HasMaxLength(20); b.Property(x => x.FailureSummary).HasMaxLength(500);
        b.HasOne<SupportDiscordTicket>().WithMany().HasForeignKey(x => new { x.CompanyId, x.TicketId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<SupportReplyDraft>().WithMany().HasForeignKey(x => new { x.CompanyId, x.DraftId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.NoAction);
    }
}
