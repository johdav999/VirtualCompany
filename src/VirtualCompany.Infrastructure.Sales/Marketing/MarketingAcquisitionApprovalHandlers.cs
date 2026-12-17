using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

public abstract class MarketingAcquisitionApprovalHandler(ITodayWorkspaceLensResolver access) : IApprovalTargetHandler
{
    public abstract Task<bool> ExistsAsync(Guid companyId, Guid id, CancellationToken ct);
    public abstract Task ValidateCreationAsync(Guid companyId, CreateApprovalRequestCommand command, Guid actor, CancellationToken ct);
    public abstract Task<object?> GetReviewMaterialAsync(ApprovalRequest approval, CancellationToken ct);
    public abstract Task<ApprovalTargetReviewDetails> GetReviewDetailsAsync(ApprovalRequest approval, CancellationToken ct);
    public virtual Task BindCreatedAsync(ApprovalRequest approval,CancellationToken ct) => Task.CompletedTask;
    public async Task<bool> CanReadAsync(ApprovalRequest approval, CancellationToken ct) =>
        (await access.ResolveAsync(approval.CompanyId, TodayWorkspaceLenses.Marketing, ct)).AvailableLenses.Any(x => x.Lens == TodayWorkspaceLenses.Marketing);
    protected static bool IsManagerReview(CreateApprovalRequestCommand command, Guid actor, string approvalType) =>
        command.RequestedByActorType == "user" && command.RequestedByActorId == actor && command.ApprovalType == approvalType &&
        command.RequiredRole == "manager" && command.RequiredUserId is null && command.Steps is not { Count: > 0 };
    protected static string Label(string en,string sv,string es,string fr) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
    {
        "sv" => sv, "es" => es, "fr" => fr, _ => en
    };
}

public sealed class MarketingOfferApprovalHandler(VirtualCompanyDbContext db, ITodayWorkspaceLensResolver access) : MarketingAcquisitionApprovalHandler(access)
{
    internal const string Target = "marketing_public_offer";
    internal const string Purpose = "marketing_offer_publication";
    public override Task<bool> ExistsAsync(Guid companyId, Guid id, CancellationToken ct) =>
        db.MarketingContentVariants.AnyAsync(v => v.CompanyId == companyId && v.Id == id, ct);
    internal static bool Matches(ApprovalRequest approval, Guid campaign, int briefVersion, Guid? revision = null) =>
        approval.ThresholdContext.GetValueOrDefault("offeringRevisionId")?.ToString() == revision?.ToString("D") &&
        approval.ThresholdContext.GetValueOrDefault("campaignId")?.ToString() == campaign.ToString("D") &&
        approval.ThresholdContext.GetValueOrDefault("briefVersion")?.ToString() == briefVersion.ToString(CultureInfo.InvariantCulture);
    private async Task<CampaignOfferVersion?> CurrentAsync(Guid company,Guid variant,string? campaignText,string? versionText,string? revision,CancellationToken ct)
    {
        if (!Guid.TryParse(campaignText,out var campaign) || !int.TryParse(versionText,out var version)) return null;
        var catalog = await CampaignCatalog.ReadAsync(db, company, campaign, ct, "website");
        if (!catalog.Available || catalog.RevisionId?.ToString("D") != revision) return null;
        if (!await CampaignAcquisitionService.LiveCampaigns(db,company).AnyAsync(c => c.Id == campaign,ct)) return null;
        return (await CampaignAcquisitionService.Offers(db,company,campaign).ToListAsync(ct)).SingleOrDefault(v => v.Id == variant && v.BriefVersion == version);
    }
    public override async Task ValidateCreationAsync(Guid company, CreateApprovalRequestCommand command, Guid actor, CancellationToken ct)
    {
        if (!IsManagerReview(command, actor, Purpose) || await CurrentAsync(company,command.TargetEntityId,
            command.ThresholdContext?.GetValueOrDefault("campaignId")?.ToString(),command.ThresholdContext?.GetValueOrDefault("briefVersion")?.ToString(),
            command.ThresholdContext?.GetValueOrDefault("offeringRevisionId")?.ToString(),ct) is null)
            throw new InvalidOperationException("offer_review_unavailable");
    }
    private Task<CampaignOfferVersion?> ReadAsync(ApprovalRequest approval,CancellationToken ct) =>
        CurrentAsync(approval.CompanyId, approval.TargetEntityId,approval.ThresholdContext.GetValueOrDefault("campaignId")?.ToString(),
            approval.ThresholdContext.GetValueOrDefault("briefVersion")?.ToString(),
            approval.ThresholdContext.GetValueOrDefault("offeringRevisionId")?.ToString(),ct);
    public override async Task<object?> GetReviewMaterialAsync(ApprovalRequest approval,CancellationToken ct)
    {
        var offer = await ReadAsync(approval, ct);
        if (offer is null || !approval.ThresholdContext.ContainsKey("offeringRevisionId")) return offer;
        return new { offer, offeringRevisionId = approval.ThresholdContext["offeringRevisionId"]?.ToString() };
    }
    public override async Task<ApprovalTargetReviewDetails> GetReviewDetailsAsync(ApprovalRequest approval,CancellationToken ct)
    {
        var offer = await ReadAsync(approval,ct);
        if (offer is null) return new([],[],null);
        var campaign = approval.ThresholdContext["campaignId"];
        var catalog = await CampaignCatalog.ReadAsync(db, approval.CompanyId, Guid.Parse(campaign!.ToString()), ct);
        var body = catalog.Offer is { } o
            ? $"{o.ProductName} · {o.Name} · v{o.Revision} — {o.Summary} {o.Conditions} {o.Limitations} {o.Amount} {o.Currency}\n{offer.Body}"
            : offer.Body;
        return new([new(Label("Public offer","Publikt erbjudande","Oferta pública","Offre publique"),null,body),
            new(Label("Call to action","Uppmaning","Llamada a la acción","Appel à l’action"),null,offer.CallToAction)],
            [new(offer.Name,$"/marketing?companyId={approval.CompanyId:D}&campaignId={campaign}&section=Overview")],null);
    }
}

public sealed class MarketingLifecycleApprovalHandler(VirtualCompanyDbContext db, ITodayWorkspaceLensResolver access) : MarketingAcquisitionApprovalHandler(access)
{
    public override Task<bool> ExistsAsync(Guid company,Guid id,CancellationToken ct) =>
        db.MarketingLifecycleJourneys.AnyAsync(x => x.CompanyId == company && x.Id == id,ct);
    private Task<MarketingLifecycleJourney> Row(Guid company,Guid id,CancellationToken ct) =>
        db.MarketingLifecycleJourneys.SingleAsync(x => x.CompanyId == company && x.Id == id,ct);
    public override async Task ValidateCreationAsync(Guid company,CreateApprovalRequestCommand command,Guid actor,CancellationToken ct)
    {
        var journey = await Row(company,command.TargetEntityId,ct);
        if (!IsManagerReview(command,actor,"marketing_lifecycle_activation") || journey.Status != "draft" ||
            command.ThresholdContext?.GetValueOrDefault("version")?.ToString() != journey.Version.ToString(CultureInfo.InvariantCulture))
            throw new InvalidOperationException("journey_review_unavailable");
    }
    public override async Task BindCreatedAsync(ApprovalRequest approval,CancellationToken ct) =>
        (await Row(approval.CompanyId,approval.TargetEntityId,ct)).Submit(approval.Id);
    public override async Task<object?> GetReviewMaterialAsync(ApprovalRequest approval,CancellationToken ct)
    {
        var j = await Row(approval.CompanyId,approval.TargetEntityId,ct);
        return new { j.Id,j.Name,j.Version,j.MarketingCustomerSegmentVersionId,j.AudienceEligibilityJson,j.EntryExitCriteriaJson,j.StepsJson,
            j.GuardrailsJson,j.FrequencyCap,j.ValidFromUtc,j.ValidToUtc };
    }
    public override async Task<ApprovalTargetReviewDetails> GetReviewDetailsAsync(ApprovalRequest approval,CancellationToken ct)
    {
        var j = await Row(approval.CompanyId,approval.TargetEntityId,ct);
        return new([new(Label("Journey","Kundresa","Recorrido","Parcours"),null,j.Name),new(Label("Version","Version","Versión","Version"),null,j.Version.ToString())],
            [new(j.Name,$"/marketing?companyId={j.CompanyId:D}&section=Journeys")],null);
    }
}
