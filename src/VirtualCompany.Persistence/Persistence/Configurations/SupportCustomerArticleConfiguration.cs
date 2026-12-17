using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Infrastructure.Persistence;

internal sealed class SupportCustomerArticleConfiguration : IEntityTypeConfiguration<SupportCustomerArticle>
{
    public void Configure(EntityTypeBuilder<SupportCustomerArticle> b)
    {
        b.ToTable("support_customer_articles");
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.CompanyId, x.DocumentId });
        b.Property(x => x.Question).HasMaxLength(180);
        b.Property(x => x.Answer).HasMaxLength(4000);
        b.HasOne<CompanyKnowledgeDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
    }
}
