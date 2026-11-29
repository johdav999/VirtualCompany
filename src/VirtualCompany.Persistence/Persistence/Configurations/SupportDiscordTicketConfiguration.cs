using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Infrastructure.Persistence;
internal sealed class SupportDiscordTicketConfiguration : IEntityTypeConfiguration<SupportDiscordTicket>
{
    public void Configure(EntityTypeBuilder<SupportDiscordTicket> b)
    {
        b.ToTable("support_discord_tickets"); b.HasKey(x => x.Id); b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.HasIndex(x => new { x.CompanyId, x.SupportCaseId }).IsUnique(); b.HasIndex(x => x.InteractionId).IsUnique();
        b.HasIndex(x => x.ChannelId).IsUnique().HasFilter("[ChannelId] IS NOT NULL");
        b.Property(x => x.InteractionId).HasMaxLength(20); b.Property(x => x.RequesterId).HasMaxLength(20);
        b.Property(x => x.StaffRoleId).HasMaxLength(20).IsRequired(false); b.Property(x => x.ChannelId).HasMaxLength(20);
        b.Property(x => x.LastMessageId).HasMaxLength(20); b.Property(x => x.ProvisionState).HasMaxLength(40);
        b.Property(x => x.SyncedCaseStatus).HasMaxLength(80); b.Property(x => x.FailureSummary).HasMaxLength(500);
        b.Property(x => x.SourceChannelId).HasMaxLength(20);
        b.Property(x => x.HandoffState).HasMaxLength(40);
        b.Property(x => x.HandoffMessageId).HasMaxLength(20);
        b.Property(x => x.HandoffFailureCode).HasMaxLength(80);
        b.HasOne<SupportDiscordConnection>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ConnectionId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<SupportCase>().WithMany().HasForeignKey(x => new { x.CompanyId, x.SupportCaseId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.NoAction);
    }
}
