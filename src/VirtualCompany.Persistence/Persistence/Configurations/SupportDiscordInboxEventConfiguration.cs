using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Infrastructure.Persistence;
internal sealed class SupportDiscordInboxEventConfiguration : IEntityTypeConfiguration<SupportDiscordInboxEvent>
{
    public void Configure(EntityTypeBuilder<SupportDiscordInboxEvent> b)
    {
        b.ToTable("support_discord_inbox_events"); b.HasKey(x => x.Id); b.HasIndex(x => new { x.CompanyId, x.EventKey }).IsUnique();
        b.Property(x => x.EventKey).HasMaxLength(120); b.Property(x => x.MessageId).HasMaxLength(20);
        b.Property(x => x.SenderId).HasMaxLength(20); b.Property(x => x.Body).HasMaxLength(8000);
        b.Property(x => x.Kind).HasMaxLength(20); b.HasIndex(x => new { x.CompanyId, x.Processed, x.OccurredUtc });
        b.HasOne<SupportDiscordTicket>().WithMany().HasForeignKey(x => new { x.CompanyId, x.TicketId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.NoAction);
    }
}
