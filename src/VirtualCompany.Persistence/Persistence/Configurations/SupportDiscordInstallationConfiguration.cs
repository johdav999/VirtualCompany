using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Infrastructure.Persistence;
internal sealed class SupportDiscordInstallationConfiguration : IEntityTypeConfiguration<SupportDiscordInstallation>
{
    public void Configure(EntityTypeBuilder<SupportDiscordInstallation> b)
    {
        b.ToTable("support_discord_installations"); b.HasKey(x => x.Id); b.HasIndex(x => x.StateHash).IsUnique();
        b.Property(x => x.StateHash).HasMaxLength(64); b.Property(x => x.Consumed).IsConcurrencyToken();
        b.HasIndex(x => new { x.CompanyId, x.ExpiresUtc });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.NoAction);
    }
}
