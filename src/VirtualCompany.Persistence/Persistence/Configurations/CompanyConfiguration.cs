using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Persistence;
internal sealed class CompanyConfiguration : IEntityTypeConfiguration<Company>
{
    public void Configure(EntityTypeBuilder<Company> builder)
    {
        builder.ToTable("companies");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Industry).HasMaxLength(100);
        builder.Property(x => x.BusinessType).HasMaxLength(100);
        builder.Property(x => x.Timezone).HasMaxLength(100);
        builder.Property(x => x.Currency).HasMaxLength(16);
        builder.Property(x => x.Language).HasMaxLength(16);
        builder.Property(x => x.ComplianceRegion).HasMaxLength(50);
        builder.Property(x => x.SizeBand).HasColumnName("size_band")
            .HasConversion(x => x.ToStorageValue(), x => CompanySizeBandValues.Parse(x))
            .HasMaxLength(32).HasDefaultValue(CompanySizeBand.Unspecified).IsRequired();
        builder.Property(x => x.Branding)
            .HasColumnName("branding_json")
            .HasJsonConversion()
            .HasDefaultValueSql(CompanyJsonColumnConfiguration.JsonObjectDefault)
            .IsRequired();
        builder.Property(x => x.Settings)
            .HasColumnName("settings_json")
            .HasJsonConversion()
            .HasDefaultValueSql(CompanyJsonColumnConfiguration.JsonObjectDefault)
            .IsRequired();
        builder.Property(x => x.OnboardingStateJson);
        builder.Property(x => x.OnboardingCurrentStep);
        builder.Property(x => x.OnboardingTemplateId).HasMaxLength(100);
        builder.Property(x => x.OnboardingStatus)
            .HasConversion(status => status.ToStorageValue(), value => CompanyOnboardingStatusValues.Parse(value))
            .HasMaxLength(32)
            .HasDefaultValue(CompanyOnboardingStatus.NotStarted)
            .HasSentinel((CompanyOnboardingStatus)0)
            .IsRequired();
        builder.Property(x => x.FinanceSeedStatus)
            .HasColumnName("finance_seed_status")
            .HasConversion(status => status.ToStorageValue(), value => FinanceSeedingStateValues.Parse(value))
            .HasMaxLength(32)
            .HasDefaultValue(FinanceSeedingState.NotSeeded)
            .HasSentinel((FinanceSeedingState)0)
            .IsRequired();
        builder.Property(x => x.FinanceSeedStatusUpdatedUtc)
            .HasColumnName("finance_seed_status_updated_at")
            .IsRequired();
        builder.Property(x => x.FinanceSeededUtc)
            .HasColumnName("finance_seeded_at");
        builder.Property(x => x.OnboardingLastSavedUtc);
        builder.Property(x => x.OnboardingCompletedUtc);
        builder.Property(x => x.OnboardingAbandonedUtc);
        builder.Property(x => x.CreatedUtc).IsRequired();
        builder.Property(x => x.UpdatedUtc).IsRequired();
        builder.Property(x => x.IsDemoTenant).HasColumnName("is_demo_tenant").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.IsTestCompany).HasColumnName("is_test_company").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.DemoScenarioKey).HasColumnName("demo_scenario_key").HasMaxLength(100);
        builder.Property(x => x.DemoScenarioVersion).HasColumnName("demo_scenario_version");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_companies_finance_seed_status", FinanceSeedingStateValues.BuildCheckConstraintSql("finance_seed_status"));
            t.HasCheckConstraint("CK_companies_demo_marker", "is_demo_tenant = 0 OR (demo_scenario_key IS NOT NULL AND demo_scenario_version >= 1)");
            t.HasCheckConstraint("CK_companies_test_identity", "is_test_company = 0 OR is_demo_tenant = 0");
        });
        builder.HasIndex(x => x.FinanceSeedStatus);
        builder.HasIndex(x => x.OnboardingCompletedUtc);
        builder.HasIndex(x => x.OnboardingStatus);
        builder.HasIndex(x => x.SizeBand);
        builder.HasIndex(x => new { x.IsDemoTenant, x.DemoScenarioKey, x.DemoScenarioVersion });

        builder.HasMany(x => x.Memberships)
            .WithOne(x => x.Company)
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Notes)
            .WithOne(x => x.Company)
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Documents)
            .WithOne(x => x.Company)
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.KnowledgeChunks)
            .WithOne(x => x.Company)
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

