using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Infrastructure.Persistence;
internal sealed class SupportDiscordConnectionConfiguration : IEntityTypeConfiguration<SupportDiscordConnection>
{
    public void Configure(EntityTypeBuilder<SupportDiscordConnection> b)
    {
        b.ToTable("support_discord_connections"); b.HasKey(x => x.Id); b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.HasIndex(x => x.CompanyId).IsUnique(); b.HasIndex(x => x.GuildId).IsUnique();
        b.Property(x => x.GuildId).HasMaxLength(20); b.Property(x => x.GuildName).HasMaxLength(100);
        b.Property(x => x.DiscordAdministratorId).HasMaxLength(20); b.Property(x => x.SupportChannelId).HasMaxLength(20);
        b.Property(x => x.AutomaticIntakeCursor).HasMaxLength(20);
        b.Property(x => x.StaffRoleId).HasMaxLength(20); b.Property(x => x.FailureSummary).HasMaxLength(500); b.Property(x => x.Version).IsConcurrencyToken();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.NoAction);
    }
}
