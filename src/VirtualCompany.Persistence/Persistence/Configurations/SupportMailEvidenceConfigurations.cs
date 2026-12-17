using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class SupportMailAttachmentConfiguration : IEntityTypeConfiguration<SupportMailAttachment>
{
    public void Configure(EntityTypeBuilder<SupportMailAttachment> b)
    {
        b.ToTable("support_mail_attachments");
        b.HasKey(x => x.Id);
        b.Property(x => x.FileName).HasMaxLength(512);
        b.Property(x => x.ContentSha256).HasMaxLength(64).IsConcurrencyToken();
        b.Property(x => x.ProviderId).HasMaxLength(512);
        b.HasIndex(x => new { x.CompanyId, x.MessageId, x.ProviderId }).IsUnique();
        b.HasOne<SupportMessage>().WithMany().HasForeignKey(x => new { x.CompanyId, x.MessageId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SupportIntakeFailureConfiguration : IEntityTypeConfiguration<SupportIntakeFailure>
{
    public void Configure(EntityTypeBuilder<SupportIntakeFailure> b)
    {
        b.ToTable("support_intake_failures");
        b.HasKey(x => x.Id);
        b.Property(x => x.Stage).HasMaxLength(16);
        b.Property(x => x.ProviderMessageId).HasMaxLength(512);
        b.Property(x => x.Subject).HasMaxLength(240);
        b.HasIndex(x => new { x.CompanyId, x.ItemId, x.Stage }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
    }
}
