using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class AgentEmailDraftConfiguration : IEntityTypeConfiguration<AgentEmailDraft>
{
    public void Configure(EntityTypeBuilder<AgentEmailDraft> builder)
    {
        builder.ToTable("agent_email_drafts");
        builder.HasKey(draft => draft.Id);
        builder.Property(draft => draft.SenderEmail).HasMaxLength(320).IsRequired();
        builder.Property(draft => draft.Recipient).HasMaxLength(AgentEmailDraft.RecipientMaximumLength);
        builder.Property(draft => draft.Subject).HasMaxLength(AgentEmailDraft.SubjectMaximumLength).IsRequired();
        builder.Property(draft => draft.Body).HasMaxLength(AgentEmailDraft.BodyMaximumLength).IsRequired();
        builder.Property(draft => draft.Status).HasMaxLength(32).IsRequired();
        builder.Property(draft => draft.StateStamp).IsConcurrencyToken();
        builder.Property(draft => draft.ProviderMessageId).HasMaxLength(256);
        builder.Property(draft => draft.FailureCode).HasMaxLength(100);
        builder.HasIndex(draft => new { draft.CompanyId, draft.UserId, draft.CreateOperationId }).IsUnique();
        builder.HasIndex(draft => new { draft.CompanyId, draft.UserId, draft.UpdatedUtc });
        builder.HasOne<Company>().WithMany().HasForeignKey(draft => draft.CompanyId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<User>().WithMany().HasForeignKey(draft => draft.UserId).OnDelete(DeleteBehavior.NoAction);
    }
}
