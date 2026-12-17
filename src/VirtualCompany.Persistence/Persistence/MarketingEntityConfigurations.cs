using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

internal abstract class MarketingEntityConfiguration<T> : IEntityTypeConfiguration<T>
    where T : class, ICompanyOwnedEntity
{
    public abstract void Configure(EntityTypeBuilder<T> builder);
    protected static void Identity(EntityTypeBuilder<T> builder, string table)
    {
        builder.ToTable(table);
        builder.HasKey("Id");
        builder.HasAlternateKey(nameof(ICompanyOwnedEntity.CompanyId), "Id");
        builder.Property("Id").HasColumnName("id");
        builder.Property(nameof(ICompanyOwnedEntity.CompanyId)).HasColumnName("company_id").IsRequired();
        builder.HasIndex(nameof(ICompanyOwnedEntity.CompanyId));
    }
}

internal sealed class MarketingObjectiveConfiguration : MarketingEntityConfiguration<MarketingObjective>
{
    public override void Configure(EntityTypeBuilder<MarketingObjective> b)
    {
        Identity(b, "marketing_objectives");
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        b.Property(x => x.ObjectiveType).HasColumnName("objective_type").HasMaxLength(64).IsRequired();
        b.Property(x => x.TargetValue).HasColumnName("target_value").HasPrecision(19, 4);
        b.Property(x => x.Unit).HasColumnName("unit").HasMaxLength(40).IsRequired();
        b.Property(x => x.BaselineValue).HasColumnName("baseline_value").HasPrecision(19, 4);
        b.Property(x => x.PeriodStartUtc).HasColumnName("period_start_at");
        b.Property(x => x.PeriodEndUtc).HasColumnName("period_end_at");
        b.Property(x => x.OwnerUserId).HasColumnName("owner_user_id");
        b.Property(x => x.OwnerAgentId).HasColumnName("owner_agent_id");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        b.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
        b.Property(x => x.CreatedUtc).HasColumnName("created_at");
        b.Property(x => x.UpdatedUtc).HasColumnName("updated_at");
        b.HasIndex(x => new { x.CompanyId, x.Status, x.PeriodEndUtc });
    }
}

internal sealed class MarketingPlanConfiguration : MarketingEntityConfiguration<MarketingPlan>
{
    public override void Configure(EntityTypeBuilder<MarketingPlan> b)
    {
        Identity(b, "marketing_plans");
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        b.Property(x => x.Summary).HasColumnName("summary").HasMaxLength(4000).IsRequired();
        b.Property(x => x.StartsUtc).HasColumnName("starts_at");
        b.Property(x => x.EndsUtc).HasColumnName("ends_at");
        b.Property(x => x.PlannedBudget).HasColumnName("planned_budget").HasPrecision(19, 4);
        b.Property(x => x.BudgetCurrency).HasColumnName("budget_currency").HasMaxLength(3).IsRequired();
        b.Property(x => x.OwnerUserId).HasColumnName("owner_user_id");
        b.Property(x => x.OwnerAgentId).HasColumnName("owner_agent_id");
        b.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(160);
        b.Property(x => x.MarketingStrategyId).HasColumnName("marketing_strategy_id");
        b.Property(x => x.MarketingStrategyVersion).HasColumnName("marketing_strategy_version");
        b.Property(x => x.Rationale).HasColumnName("rationale").HasMaxLength(4000).IsRequired();
        b.Property(x => x.EvidenceReferencesJson).HasColumnName("evidence_references_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.MissingEvidenceJson).HasColumnName("missing_evidence_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.ApprovalRequestId).HasColumnName("approval_request_id");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        b.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
        b.Property(x => x.CreatedUtc).HasColumnName("created_at");
        b.Property(x => x.UpdatedUtc).HasColumnName("updated_at");
        b.HasIndex(x => new { x.CompanyId, x.Status, x.StartsUtc, x.EndsUtc });
        b.HasIndex(x => new { x.CompanyId, x.IdempotencyKey })
            .IsUnique()
            .HasFilter("[idempotency_key] IS NOT NULL");
        b.HasOne<MarketingStrategy>().WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.MarketingStrategyId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MarketingPlanSegmentConfiguration : MarketingEntityConfiguration<MarketingPlanSegment>
{
    public override void Configure(EntityTypeBuilder<MarketingPlanSegment> b)
    {
        Identity(b, "marketing_plan_segments");
        b.Property(x => x.MarketingPlanId).HasColumnName("marketing_plan_id");
        b.Property(x => x.MarketingCustomerSegmentVersionId).HasColumnName("segment_version_id");
        b.Property(x => x.Role).HasColumnName("role").HasMaxLength(32).IsRequired(); b.Property(x => x.Priority).HasColumnName("priority");
        b.Property(x => x.Rationale).HasColumnName("rationale").HasMaxLength(2000).IsRequired();
        b.Property(x => x.ExpectedContribution).HasColumnName("expected_contribution").HasMaxLength(2000).IsRequired();
        b.Property(x => x.CreatedUtc).HasColumnName("created_at");
        b.HasIndex(x => new { x.CompanyId, x.MarketingPlanId, x.MarketingCustomerSegmentVersionId }).IsUnique();
        b.HasOne<MarketingPlan>().WithMany().HasForeignKey(x => new { x.CompanyId, x.MarketingPlanId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<MarketingCustomerSegmentVersion>().WithMany().HasForeignKey(x => new { x.CompanyId, x.MarketingCustomerSegmentVersionId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MarketingPlanCampaignConfiguration : MarketingEntityConfiguration<MarketingPlanCampaign>
{
    public override void Configure(EntityTypeBuilder<MarketingPlanCampaign> b)
    {
        Identity(b, "marketing_plan_campaigns");
        b.Property(x => x.MarketingPlanId).HasColumnName("marketing_plan_id"); b.Property(x => x.SalesCampaignId).HasColumnName("sales_campaign_id");
        b.Property(x => x.MarketingObjectiveId).HasColumnName("marketing_objective_id"); b.Property(x => x.Purpose).HasColumnName("purpose").HasMaxLength(2000).IsRequired();
        b.Property(x => x.AllocatedBudget).HasColumnName("allocated_budget").HasPrecision(19, 4); b.Property(x => x.BudgetCurrency).HasColumnName("budget_currency").HasMaxLength(3).IsRequired();
        b.Property(x => x.Priority).HasColumnName("priority"); b.Property(x => x.ExpectedContribution).HasColumnName("expected_contribution").HasMaxLength(2000).IsRequired();
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired(); b.Property(x => x.CreatingAgentId).HasColumnName("creating_agent_id");
        b.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(200).IsRequired(); b.Property(x => x.CreatedUtc).HasColumnName("created_at"); b.Property(x => x.UpdatedUtc).HasColumnName("updated_at");
        b.HasIndex(x => new { x.CompanyId, x.SalesCampaignId }).IsUnique(); b.HasIndex(x => new { x.CompanyId, x.MarketingPlanId, x.IdempotencyKey }).IsUnique();
        b.HasOne<MarketingPlan>().WithMany().HasForeignKey(x => new { x.CompanyId, x.MarketingPlanId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<SalesCampaign>().WithMany().HasForeignKey(x => new { x.CompanyId, x.SalesCampaignId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MarketingObjective>().WithMany().HasForeignKey(x => new { x.CompanyId, x.MarketingObjectiveId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MarketingPlanCampaignSegmentConfiguration : MarketingEntityConfiguration<MarketingPlanCampaignSegment>
{
    public override void Configure(EntityTypeBuilder<MarketingPlanCampaignSegment> b)
    {
        Identity(b, "marketing_plan_campaign_segments");
        b.Property(x => x.MarketingPlanCampaignId).HasColumnName("marketing_plan_campaign_id"); b.Property(x => x.MarketingPlanSegmentId).HasColumnName("marketing_plan_segment_id");
        b.Property(x => x.Rationale).HasColumnName("rationale").HasMaxLength(2000).IsRequired(); b.Property(x => x.ExpectedAudienceContribution).HasColumnName("expected_audience_contribution").HasMaxLength(2000).IsRequired();
        b.Property(x => x.CreatedUtc).HasColumnName("created_at"); b.HasIndex(x => new { x.CompanyId, x.MarketingPlanCampaignId, x.MarketingPlanSegmentId }).IsUnique();
        b.HasOne<MarketingPlanCampaign>().WithMany().HasForeignKey(x => new { x.CompanyId, x.MarketingPlanCampaignId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<MarketingPlanSegment>().WithMany().HasForeignKey(x => new { x.CompanyId, x.MarketingPlanSegmentId }).HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MarketingPlanObjectiveConfiguration : MarketingEntityConfiguration<MarketingPlanObjective>
{
    public override void Configure(EntityTypeBuilder<MarketingPlanObjective> b)
    {
        Identity(b, "marketing_plan_objectives");
        b.Property(x => x.MarketingPlanId).HasColumnName("marketing_plan_id");
        b.Property(x => x.MarketingObjectiveId).HasColumnName("marketing_objective_id");
        b.Property(x => x.CreatedUtc).HasColumnName("created_at");
        b.HasIndex(x => new { x.CompanyId, x.MarketingPlanId, x.MarketingObjectiveId }).IsUnique();
        b.HasOne<MarketingPlan>().WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.MarketingPlanId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
        b.HasOne<MarketingObjective>().WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.MarketingObjectiveId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MarketingContentBriefConfiguration : MarketingEntityConfiguration<MarketingContentBrief>
{
    public override void Configure(EntityTypeBuilder<MarketingContentBrief> b)
    {
        Identity(b, "marketing_content_briefs");
        b.Property(x => x.SalesCampaignId).HasColumnName("sales_campaign_id");
        b.Property(x => x.MarketingPlanId).HasColumnName("marketing_plan_id");
        b.Property(x => x.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
        b.Property(x => x.Purpose).HasColumnName("purpose").HasMaxLength(2000).IsRequired();
        b.Property(x => x.Audience).HasColumnName("audience").HasMaxLength(1000).IsRequired();
        b.Property(x => x.Channel).HasColumnName("channel").HasMaxLength(40).IsRequired();
        b.Property(x => x.Language).HasColumnName("language").HasMaxLength(20).IsRequired();
        b.Property(x => x.Tone).HasColumnName("tone").HasMaxLength(120).IsRequired();
        b.Property(x => x.CallToAction).HasColumnName("call_to_action").HasMaxLength(500).IsRequired();
        b.Property(x => x.DueUtc).HasColumnName("due_at");
        b.Property(x => x.OwnerUserId).HasColumnName("owner_user_id");
        b.Property(x => x.OwnerAgentId).HasColumnName("owner_agent_id");
        b.Property(x => x.MarketingCustomerSegmentVersionId).HasColumnName("marketing_customer_segment_version_id");
        b.Property(x => x.MeasurableObjective).HasColumnName("measurable_objective").HasMaxLength(1000).IsRequired();
        b.Property(x => x.FunnelStage).HasColumnName("funnel_stage").HasMaxLength(40).IsRequired();
        b.Property(x => x.CustomerInsight).HasColumnName("customer_insight").HasMaxLength(4000).IsRequired();
        b.Property(x => x.KeyMessage).HasColumnName("key_message").HasMaxLength(2000).IsRequired();
        b.Property(x => x.SupportingPointsJson).HasColumnName("supporting_points_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.Offer).HasColumnName("offer").HasMaxLength(2000).IsRequired();
        b.Property(x => x.RequiredClaimsJson).HasColumnName("required_claims_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.ProhibitedClaimsJson).HasColumnName("prohibited_claims_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.SeoRequirementsJson).HasColumnName("seo_requirements_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.VisualDirection).HasColumnName("visual_direction").HasMaxLength(2000).IsRequired();
        b.Property(x => x.DesiredFormatsJson).HasColumnName("desired_formats_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.VariantRequirementsJson).HasColumnName("variant_requirements_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.EvidenceRequirementsJson).HasColumnName("evidence_requirements_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.ApprovalPolicyJson).HasColumnName("approval_policy_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        b.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
        b.Property(x => x.CreatedUtc).HasColumnName("created_at");
        b.Property(x => x.UpdatedUtc).HasColumnName("updated_at");
        b.HasIndex(x => new { x.CompanyId, x.Status, x.DueUtc });
    }
}

internal sealed class MarketingContentVariantConfiguration : MarketingEntityConfiguration<MarketingContentVariant>
{
    public override void Configure(EntityTypeBuilder<MarketingContentVariant> b)
    {
        Identity(b, "marketing_content_variants");
        b.Property(x => x.MarketingContentBriefId).HasColumnName("marketing_content_brief_id");
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(160).IsRequired();
        b.Property(x => x.Body).HasColumnName("body").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.SourceReferences).HasColumnName("source_references").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.GeneratedByAi).HasColumnName("generated_by_ai");
        b.Property(x => x.VariantFamilyId).HasColumnName("variant_family_id");
        b.Property(x => x.VersionNumber).HasColumnName("version_number");
        b.Property(x => x.ContentFormat).HasColumnName("content_format").HasMaxLength(60).IsRequired();
        b.Property(x => x.GenerationRunId).HasColumnName("generation_run_id");
        b.Property(x => x.CapabilityVersion).HasColumnName("capability_version").HasMaxLength(64).IsRequired();
        b.Property(x => x.PromptVersion).HasColumnName("prompt_version").HasMaxLength(128).IsRequired();
        b.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(160);
        b.Property(x => x.BatchIndex).HasColumnName("batch_index");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        b.Property(x => x.CreatedUtc).HasColumnName("created_at");
        b.HasIndex(x => new { x.CompanyId, x.MarketingContentBriefId, x.Status });
        b.HasIndex(x => new { x.CompanyId, x.IdempotencyKey, x.BatchIndex }).IsUnique()
            .HasFilter("[idempotency_key] IS NOT NULL");
        b.HasIndex(x => new { x.CompanyId, x.VariantFamilyId, x.VersionNumber }).IsUnique();
        b.HasOne<MarketingContentBrief>().WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.MarketingContentBriefId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MarketingSalesHandoffConfiguration : MarketingEntityConfiguration<MarketingSalesHandoff>
{
    public override void Configure(EntityTypeBuilder<MarketingSalesHandoff> b)
    {
        Identity(b, "marketing_sales_handoffs");
        b.Property(x => x.SourceInquiryId).HasColumnName("source_inquiry_id");
        b.HasOne<WebsiteLeadSubmission>().WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.SourceInquiryId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.SalesCampaignId).HasColumnName("sales_campaign_id");
        b.Property(x => x.ContactId).HasColumnName("contact_id");
        b.Property(x => x.CustomerCompanyId).HasColumnName("customer_company_id");
        b.Property(x => x.LinkedLeadId).HasColumnName("linked_lead_id");
        b.Property(x => x.LinkedDealId).HasColumnName("linked_deal_id");
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(2000).IsRequired();
        b.Property(x => x.SuggestedAction).HasColumnName("suggested_action").HasMaxLength(1000).IsRequired();
        b.Property(x => x.Urgency).HasColumnName("urgency").HasMaxLength(32).IsRequired();
        b.Property(x => x.ExpiresUtc).HasColumnName("expires_at");
        b.Property(x => x.EvidenceReferences).HasColumnName("evidence_references").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(160).IsRequired();
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        b.Property(x => x.DecisionReason).HasColumnName("decision_reason").HasMaxLength(1000);
        b.Property(x => x.CreatedUtc).HasColumnName("created_at");
        b.Property(x => x.UpdatedUtc).HasColumnName("updated_at");
        b.HasIndex(x => new { x.CompanyId, x.IdempotencyKey }).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.Status, x.ExpiresUtc });
    }
}

internal sealed class MarketingChannelObservationConfiguration : MarketingEntityConfiguration<MarketingChannelObservation>
{
    public override void Configure(EntityTypeBuilder<MarketingChannelObservation> b)
    {
        Identity(b, "marketing_channel_observations");
        b.Property(x => x.SalesCampaignId).HasColumnName("sales_campaign_id");
        b.Property(x => x.SalesCampaignActivityId).HasColumnName("sales_campaign_activity_id");
        b.Property(x => x.Provider).HasColumnName("provider").HasMaxLength(80).IsRequired();
        b.Property(x => x.MetricCode).HasColumnName("metric_code").HasMaxLength(80).IsRequired();
        b.Property(x => x.Value).HasColumnName("value").HasPrecision(19, 4);
        b.Property(x => x.Unit).HasColumnName("unit").HasMaxLength(40).IsRequired();
        b.Property(x => x.PeriodStartUtc).HasColumnName("period_start_at");
        b.Property(x => x.PeriodEndUtc).HasColumnName("period_end_at");
        b.Property(x => x.SourceReference).HasColumnName("source_reference").HasMaxLength(1000).IsRequired();
        b.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(160).IsRequired();
        b.Property(x => x.CorrectionOfObservationId).HasColumnName("correction_of_observation_id");
        b.Property(x => x.IsSuperseded).HasColumnName("is_superseded");
        b.Property(x => x.RetrievedUtc).HasColumnName("retrieved_at");
        b.HasIndex(x => new { x.CompanyId, x.IdempotencyKey }).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.SalesCampaignId, x.MetricCode, x.PeriodEndUtc });
        b.HasIndex(x => new { x.CompanyId, x.CorrectionOfObservationId });
    }
}

internal sealed class MarketingExperimentConfiguration : MarketingEntityConfiguration<MarketingExperiment>
{
    public override void Configure(EntityTypeBuilder<MarketingExperiment> b)
    {
        Identity(b, "marketing_experiments");
        b.Property(x => x.SalesCampaignId).HasColumnName("sales_campaign_id");
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        b.Property(x => x.Hypothesis).HasColumnName("hypothesis").HasMaxLength(2000).IsRequired();
        b.Property(x => x.PrimaryMetric).HasColumnName("primary_metric").HasMaxLength(80).IsRequired();
        b.Property(x => x.GuardrailMetric).HasColumnName("guardrail_metric").HasMaxLength(80).IsRequired();
        b.Property(x => x.MinimumSampleSize).HasColumnName("minimum_sample_size");
        b.Property(x => x.StartsUtc).HasColumnName("starts_at");
        b.Property(x => x.EndsUtc).HasColumnName("ends_at");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        b.Property(x => x.Decision).HasColumnName("decision").HasMaxLength(2000);
        b.Property(x => x.CreatedUtc).HasColumnName("created_at");
        b.Property(x => x.UpdatedUtc).HasColumnName("updated_at");
        b.HasIndex(x => new { x.CompanyId, x.Status, x.EndsUtc });
    }
}

internal sealed class MarketingQualificationDefinitionConfiguration : MarketingEntityConfiguration<MarketingQualificationDefinition>
{
    public override void Configure(EntityTypeBuilder<MarketingQualificationDefinition> b)
    {
        Identity(b, "marketing_qualification_definitions");
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        b.Property(x => x.AudienceType).HasColumnName("audience_type").HasMaxLength(16).IsRequired();
        b.Property(x => x.RequiredChannel).HasColumnName("required_channel").HasMaxLength(32).IsRequired();
        b.Property(x => x.Threshold).HasColumnName("threshold").HasPrecision(5, 2);
        b.Property(x => x.FreshnessDays).HasColumnName("freshness_days");
        b.Property(x => x.RequiresCustomerCompany).HasColumnName("requires_customer_company");
        b.Property(x => x.EffectiveFromUtc).HasColumnName("effective_from_at");
        b.Property(x => x.EffectiveToUtc).HasColumnName("effective_to_at");
        b.Property(x => x.RulesJson).HasColumnName("rules_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.ExclusionsJson).HasColumnName("exclusions_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.OwnerUserId).HasColumnName("owner_user_id");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        b.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
        b.Property(x => x.CreatedUtc).HasColumnName("created_at");
        b.Property(x => x.UpdatedUtc).HasColumnName("updated_at");
        b.HasIndex(x => new { x.CompanyId, x.AudienceType, x.Status, x.EffectiveFromUtc });
    }
}

internal sealed class MarketingQualificationEvaluationConfiguration : MarketingEntityConfiguration<MarketingQualificationEvaluation>
{
    public override void Configure(EntityTypeBuilder<MarketingQualificationEvaluation> b)
    {
        Identity(b, "marketing_qualification_evaluations");
        b.Property(x => x.MarketingQualificationDefinitionId).HasColumnName("marketing_qualification_definition_id");
        b.Property(x => x.DefinitionVersion).HasColumnName("definition_version");
        b.Property(x => x.ContactId).HasColumnName("contact_id");
        b.Property(x => x.Score).HasColumnName("score").HasPrecision(5, 2);
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        b.Property(x => x.ReasonCodesJson).HasColumnName("reason_codes_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.EvidenceReferencesJson).HasColumnName("evidence_references_json").HasColumnType("nvarchar(max)").IsRequired();
        b.Property(x => x.EvidenceObservedUtc).HasColumnName("evidence_observed_at");
        b.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(160).IsRequired();
        b.Property(x => x.EvaluatedUtc).HasColumnName("evaluated_at");
        b.HasIndex(x => new { x.CompanyId, x.IdempotencyKey }).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.Status, x.EvaluatedUtc });
        b.HasOne<MarketingQualificationDefinition>().WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.MarketingQualificationDefinitionId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MarketingQualificationFeedbackConfiguration : MarketingEntityConfiguration<MarketingQualificationFeedback>
{
    public override void Configure(EntityTypeBuilder<MarketingQualificationFeedback> b)
    {
        Identity(b, "marketing_qualification_feedback");
        b.Property(x => x.MarketingQualificationEvaluationId).HasColumnName("marketing_qualification_evaluation_id");
        b.Property(x => x.Decision).HasColumnName("decision").HasMaxLength(32).IsRequired();
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(1000).IsRequired();
        b.Property(x => x.LinkedLeadId).HasColumnName("linked_lead_id");
        b.Property(x => x.LinkedDealId).HasColumnName("linked_deal_id");
        b.Property(x => x.DecidedByUserId).HasColumnName("decided_by_user_id");
        b.Property(x => x.CreatedUtc).HasColumnName("created_at");
        b.HasIndex(x => new { x.CompanyId, x.MarketingQualificationEvaluationId, x.CreatedUtc });
        b.HasOne<MarketingQualificationEvaluation>().WithMany()
            .HasForeignKey(x => new { x.CompanyId, x.MarketingQualificationEvaluationId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
