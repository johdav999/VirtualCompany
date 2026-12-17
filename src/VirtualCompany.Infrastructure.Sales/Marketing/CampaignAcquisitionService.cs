using System.Security.Cryptography;
using System.Data;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Application.Sales;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

public sealed class CampaignAcquisitionService(VirtualCompanyDbContext db, IDataProtectionProvider protection,
    ICampaignInquiryCapture capture, IApprovalRequestService approvals) : ICampaignAcquisitionService
{
    private readonly IDataProtector tokens = protection.CreateProtector("Marketing.PublicInquiry.ApprovedOffer.v1");
    internal static string FormId(Guid campaignId) => $"campaign-inquiry:{campaignId:N}";

    internal static IQueryable<CampaignOfferVersion> Offers(VirtualCompanyDbContext db, Guid companyId, Guid campaignId) =>
        from variant in db.MarketingContentVariants.IgnoreQueryFilters().AsNoTracking()
        join brief in db.MarketingContentBriefs.IgnoreQueryFilters().AsNoTracking() on variant.MarketingContentBriefId equals brief.Id
        where variant.CompanyId == companyId && brief.CompanyId == companyId && brief.SalesCampaignId == campaignId
            && brief.Status == MarketingStatuses.Approved && variant.Status != "retired" && variant.Status != MarketingStatuses.Rejected
            && (variant.ContentFormat == "landing_page" || (variant.ContentFormat == "text" && brief.Channel == "website"))
            && !db.MarketingContentVariants.IgnoreQueryFilters().Any(other => other.CompanyId == companyId &&
                other.VariantFamilyId == variant.VariantFamilyId && other.VersionNumber > variant.VersionNumber)
        select new CampaignOfferVersion(variant.Id, variant.Name, variant.VersionNumber, variant.Body, brief.CallToAction, brief.Version);

    internal static async Task<bool> IsAvailableAsync(VirtualCompanyDbContext db, CampaignInquirySource source, CancellationToken ct)
    {
        if (source.ApprovalId is not Guid approvalId || !await LiveCampaigns(db,source.CompanyId).AnyAsync(x => x.Id == source.CampaignId,ct)) return false;
        var approval = await db.ApprovalRequests.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == source.CompanyId &&
            x.Id == approvalId && x.TargetEntityType == MarketingOfferApprovalHandler.Target && x.TargetEntityId == source.VariantId &&
            x.ApprovalType == MarketingOfferApprovalHandler.Purpose && x.Status == ApprovalRequestStatus.Approved, ct);
        var catalog = await CampaignCatalog.ReadAsync(db, source.CompanyId, source.CampaignId, ct, "website");
        return catalog.Available && catalog.RevisionId == source.OfferingRevisionId && approval is not null &&
            MarketingOfferApprovalHandler.Matches(approval,source.CampaignId,source.BriefVersion, catalog.RevisionId) &&
            (await Offers(db, source.CompanyId, source.CampaignId).ToListAsync(ct)).Any(x => x.Id == source.VariantId && x.BriefVersion == source.BriefVersion);
    }

    internal static IQueryable<SalesCampaign> LiveCampaigns(VirtualCompanyDbContext db, Guid companyId)
    {
        var now = DateTime.UtcNow;
        return db.SalesCampaigns.IgnoreQueryFilters().Where(x => x.CompanyId == companyId &&
            x.Status == SalesStatuses.Active && (!x.ApprovalRequired || x.ApprovedUtc != null) &&
            (x.ScheduledLaunchUtc == null || x.ScheduledLaunchUtc <= now) && (x.EndsUtc == null || x.EndsUtc > now)
            && !db.CompanyOperatingConfigurations.IgnoreQueryFilters().Any(c => c.CompanyId == companyId && c.IsPaused));
    }

    public async Task<CampaignAcquisitionReport?> ReportAsync(Guid companyId, Guid campaignId, CancellationToken ct)
    {
        var campaign = await db.SalesCampaigns.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == campaignId, ct);
        if (campaign is null) return null;
        var form = FormId(campaignId);
        var submissions = db.WebsiteLeadSubmissions.AsNoTracking().Where(x => x.CompanyId == companyId && x.FormId == form);
        var enrolled = submissions.Where(x => x.SequenceExecutionId.HasValue).Select(x => x.SequenceExecutionId!.Value).Distinct();
        var outcomes = await db.SalesSequenceExecutionSteps.Where(x => x.CompanyId == companyId && enrolled.Contains(x.SequenceExecutionId))
            .GroupBy(x => x.SalesSequenceStepId).Select(g => new { Id = g.Key, Count = g.Count(), Sent = g.Count(s => s.SentUtc != null) })
            .ToDictionaryAsync(x => x.Id, ct);
        var steps = await db.SalesSequenceSteps.Where(x => x.CompanyId == companyId && x.SalesSequenceId == campaign.SalesSequenceId &&
            x.Channel == "email").OrderBy(x => x.StepOrder).ToListAsync(ct);
        var welcome = steps.Select(s => new CampaignWelcomeStep(s.StepOrder, s.DelayDays, s.TemplateSubject ?? "",
            s.TemplateContent, outcomes.GetValueOrDefault(s.Id)?.Count ?? 0, outcomes.GetValueOrDefault(s.Id)?.Sent ?? 0)).ToArray();
        var funnel = await ReadFunnelAsync(db, companyId, campaignId, ct);
        if (funnel is null) return null;
        var confirmed = ConfirmedDemoIds(db, companyId, campaignId);
        var candidates = await EligibleMeetings(db, companyId, campaignId).OrderByDescending(x => x.StartsUtc)
            .Select(x => new CampaignMeetingCandidate(x.Id, x.Title, x.StartsUtc, confirmed.Contains(x.Id))).ToArrayAsync(ct);
        var policy = await db.SalesAutomationPolicies.AsNoTracking().SingleOrDefaultAsync(p => p.CompanyId == companyId,ct);
        var connected = await db.MailboxConnections.AnyAsync(m => m.CompanyId == companyId && m.Purpose == MailboxPurpose.Sales &&
            m.Status == MailboxConnectionStatus.Active && m.CapabilityFlags.HasFlag(MailboxCapability.SendMessages),ct);
        var catalog = await CampaignCatalog.ReadAsync(db, companyId, campaignId, ct);
        var web = await CampaignCatalog.ReadAsync(db, companyId, campaignId, ct, "website");
        return new(campaign.Name, web.Available && await LiveCampaigns(db, companyId).AnyAsync(x => x.Id == campaignId, ct),
            await Offers(db, companyId, campaignId).ToListAsync(ct), welcome, funnel.Inquiries,
            funnel.QualifiedLeads, funnel.AcceptedHandoffs,
            candidates.Length, await enrolled.CountAsync(ct),
            Revision(steps), await CanEditWelcomeAsync(campaign, ct), await submissions.CountAsync(x => x.SequenceEnrollmentStatus == "no_consent",ct),
            await submissions.CountAsync(x => x.SequenceEnrollmentStatus == "suppressed",ct), await submissions.CountAsync(x => x.SequenceEnrollmentStatus == "unavailable",ct),
            funnel.AcceptedDemos, candidates, policy is not null, campaign.OutboundEnabled && policy?.OutboundEnabled == true, connected, catalog.Offer, !web.Available);
    }

    internal sealed record CampaignFunnel(string CampaignName, int Inquiries, int QualifiedLeads, int AcceptedHandoffs, int AcceptedDemos);

    internal static Task<CampaignFunnel?> ReadFunnelAsync(VirtualCompanyDbContext db, Guid companyId, Guid campaignId, CancellationToken ct)
    {
        var form = FormId(campaignId);
        var submissions = db.WebsiteLeadSubmissions.Where(x => x.CompanyId == companyId && x.FormId == form);
        var leads = db.Leads.Where(x => x.CompanyId == companyId && !x.IsDeleted && submissions.Any(s => s.LeadId == x.Id));
        var accepted = db.MarketingSalesHandoffs.Where(x => x.CompanyId == companyId && x.SalesCampaignId == campaignId &&
            x.Status == MarketingStatuses.Accepted && x.LinkedLeadId != null).Select(x => x.LinkedLeadId!.Value);
        var confirmed = ConfirmedDemoIds(db, companyId, campaignId);
        var meetings = EligibleMeetings(db, companyId, campaignId);
        return db.SalesCampaigns.Where(x => x.CompanyId == companyId && x.Id == campaignId)
            .Select(x => new CampaignFunnel(x.Name, leads.Count(), leads.Count(l => l.QualifiedUtc != null),
                leads.Count(l => accepted.Contains(l.Id)), meetings.Count(m => confirmed.Contains(m.Id)))).SingleOrDefaultAsync(ct);
    }

    private static IQueryable<Guid> ConfirmedDemoIds(VirtualCompanyDbContext db, Guid companyId, Guid campaignId)
    {
        var source = $"campaign:{campaignId:D}";
        return db.MarketingAttributionTouches.Where(x => x.CompanyId == companyId && x.SubjectType == "sales_meeting" &&
            x.SourceReference == source && x.TouchType == "sales_accepted_demo").Select(x => x.SubjectId);
    }

    private static IQueryable<SalesMeetingInvitation> EligibleMeetings(VirtualCompanyDbContext db, Guid companyId, Guid campaignId)
    {
        var form = FormId(campaignId);
        return db.SalesMeetingInvitations.AsNoTracking().Where(m => m.CompanyId == companyId && m.Status == SalesMeetingInvitationStatus.Scheduled &&
            db.Leads.Any(l => l.CompanyId == companyId && l.Id == m.LeadId && !l.IsDeleted && l.QualifiedUtc != null) &&
            db.WebsiteLeadSubmissions.Any(s => s.CompanyId == companyId && s.FormId == form && s.LeadId == m.LeadId) &&
            db.MarketingSalesHandoffs.Any(h => h.CompanyId == companyId && h.SalesCampaignId == campaignId &&
                h.LinkedLeadId == m.LeadId && h.Status == MarketingStatuses.Accepted));
    }

    public Task<bool> ConfirmDemoAsync(Guid companyId, Guid campaignId, Guid meetingId, Guid actorId, CancellationToken ct)
    {
        var attempts = 0;
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () => {
            if (attempts++ > 0) db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            var meeting = await EligibleMeetings(db, companyId, campaignId).SingleOrDefaultAsync(m => m.Id == meetingId,ct);
            if (meeting is null) return false;
            var key = $"campaign-demo:{campaignId:N}:{meetingId:N}";
            if (!await db.MarketingAttributionTouches.AnyAsync(x => x.CompanyId == companyId && x.IdempotencyKey == key,ct))
            {
                var now = DateTime.UtcNow;
                db.MarketingAttributionTouches.Add(new MarketingAttributionTouch(Guid.NewGuid(),companyId,"sales_meeting",meetingId,
                    "sales_accepted_demo","sales_calendar",$"campaign:{campaignId:D}",1,now,null,null,
                    JsonSerializer.Serialize(new { meeting.LeadId, meeting.StartsUtc, confirmedBy = actorId }),key));
                db.AuditEvents.Add(new AuditEvent(Guid.NewGuid(),companyId,"user",actorId,"marketing.demo.confirmed","sales_meeting",
                    meetingId.ToString("D"),"succeeded","A scheduled meeting for a qualified, accepted campaign lead was confirmed as a demo."));
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return true;
        });
    }

    private static string Revision(IEnumerable<SalesSequenceStep> steps) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(steps.OrderBy(s => s.StepOrder)
            .Select(s => new { s.Id, s.StepOrder, s.DelayDays, s.TemplateSubject, s.TemplateContent, s.Channel })))));

    private async Task<bool> CanEditWelcomeAsync(SalesCampaign campaign, CancellationToken ct) =>
        campaign.Status == SalesStatuses.Draft && campaign.ApprovalRequestedUtc == null &&
        !await db.SalesAutomationPolicies.AnyAsync(x => x.CompanyId == campaign.CompanyId && x.WebsiteLeadFollowUpSequenceId == campaign.SalesSequenceId, ct) &&
        !await db.SalesCampaigns.AnyAsync(x => x.CompanyId == campaign.CompanyId && x.SalesSequenceId == campaign.SalesSequenceId && x.Id != campaign.Id, ct) &&
        !await db.SalesSequenceSteps.AnyAsync(x => x.CompanyId == campaign.CompanyId && x.SalesSequenceId == campaign.SalesSequenceId && x.Channel != "email", ct) &&
        !await db.SalesSequenceExecutions.AnyAsync(x => x.CompanyId == campaign.CompanyId && x.SalesCampaignId == campaign.Id, ct);

    public Task<bool> SaveWelcomeAsync(Guid companyId, Guid campaignId, SaveWelcomeEmails request, Guid actorId, CancellationToken ct)
    {
        int attempt = 0;
        return db.Database.CreateExecutionStrategy().ExecuteAsync(() => {
            if (attempt++ > 0) db.ChangeTracker.Clear();
            return SaveWelcomeCoreAsync(companyId,campaignId,request,actorId,ct);
        });
    }

    private async Task<bool> SaveWelcomeCoreAsync(Guid companyId, Guid campaignId, SaveWelcomeEmails request, Guid actorId, CancellationToken ct)
    {
        if (request.Steps is not {Count: >= 1 and <= 12} || request.Steps.Any(s => s is null || s.DelayDays is < 0 or > 90 ||
            string.IsNullOrWhiteSpace(s.Subject) || s.Subject.Length > 300 || string.IsNullOrWhiteSpace(s.Body) || s.Body.Length > 8000)
            || !request.Steps.Select(s => s.DelayDays).SequenceEqual(request.Steps.Select(s => s.DelayDays).Order()))
            throw new ArgumentException("invalid_welcome_steps");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var campaign = await db.SalesCampaigns.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == campaignId, ct);
        if (campaign is null) return false;
        if (!await CanEditWelcomeAsync(campaign, ct)) throw new InvalidOperationException("welcome_locked");
        var steps = await db.SalesSequenceSteps.Where(x => x.CompanyId == companyId && x.SalesSequenceId == campaign.SalesSequenceId)
            .OrderBy(x => x.StepOrder).ToListAsync(ct);
        if (Revision(steps) != request.Revision)
        {
            if (request.Steps.SequenceEqual(steps.Select(s => new WelcomeEmailDraft(s.DelayDays,s.TemplateSubject ?? "",s.TemplateContent)))) return true;
            throw new InvalidOperationException("welcome_changed");
        }
        // Existing step IDs can be referenced by campaign activities. Preserve them on edits.
        if (request.Steps.Count < steps.Count) throw new InvalidOperationException("welcome_steps_referenced");
        for (var i = 0; i < request.Steps.Count; i++)
        {
            var input = request.Steps[i];
            if (i < steps.Count) steps[i].Update(steps[i].StepOrder, input.DelayDays, "email", input.Subject, input.Body, false);
            else db.SalesSequenceSteps.Add(new SalesSequenceStep(Guid.NewGuid(), companyId, campaign.SalesSequenceId,
                (steps.LastOrDefault()?.StepOrder ?? 0) + (i - steps.Count) + 1, input.DelayDays, input.Body, "email", input.Subject, false));
        }
        db.AuditEvents.Add(new AuditEvent(Guid.NewGuid(), companyId, "user", actorId, "marketing.welcome.edited", "sales_campaign",
            campaignId.ToString("D"), "succeeded", "The draft campaign email sequence was updated."));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public Task<CampaignOfferLink?> IssueAsync(Guid companyId, Guid campaignId, Guid variantId, int briefVersion, Guid actorId, CancellationToken ct)
    {
        int attempt = 0;
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () => {
            if (attempt++ > 0) db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            if (!await LiveCampaigns(db,companyId).AnyAsync(c => c.Id == campaignId,ct) || !(await Offers(db,companyId,campaignId)
                .ToListAsync(ct)).Any(o => o.Id == variantId && o.BriefVersion == briefVersion)) return null;
            if (!await db.SalesAutomationPolicies.AnyAsync(x => x.CompanyId == companyId, ct)) throw new InvalidOperationException("capture_unconfigured");
            var catalog = await CampaignCatalog.ReadAsync(db, companyId, campaignId, ct, "website");
            if (!catalog.Available) return null;
            var reviews = await db.ApprovalRequests.Where(x => x.CompanyId == companyId && x.TargetEntityType == MarketingOfferApprovalHandler.Target &&
                x.TargetEntityId == variantId && x.ApprovalType == MarketingOfferApprovalHandler.Purpose).OrderByDescending(x => x.CreatedUtc).ToListAsync(ct);
            var existing = reviews.FirstOrDefault(x => MarketingOfferApprovalHandler.Matches(x,campaignId,briefVersion,catalog.RevisionId));
            CampaignOfferLink result;
            if (existing is null)
            {
                var context = new Dictionary<string, System.Text.Json.Nodes.JsonNode?>
                    { ["campaignId"] = campaignId.ToString("D"), ["briefVersion"] = briefVersion };
                if (catalog.RevisionId is Guid id) context["offeringRevisionId"] = id.ToString("D");
                var review = await approvals.CreateAsync(companyId,new(MarketingOfferApprovalHandler.Target,variantId,"user",actorId,
                    MarketingOfferApprovalHandler.Purpose,context,"manager"),ct);
                result = new(null,review.Id,review.Status);
            }
            else
            {
                var source = new CampaignInquirySource(companyId,campaignId,variantId,briefVersion,existing.Id,catalog.RevisionId);
                var token = existing.Status == ApprovalRequestStatus.Approved ? tokens.Protect(JsonSerializer.Serialize(source)) : null;
                result = new(token,existing.Id,existing.Status.ToStorageValue());
            }
            await tx.CommitAsync(ct);
            return result;
        });
    }

    private CampaignInquirySource? Decode(string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 1500) return null;
        try { return JsonSerializer.Deserialize<CampaignInquirySource>(tokens.Unprotect(token)); }
        catch (CryptographicException) { return null; }
    }

    public async Task<PublicCampaignOffer?> OpenAsync(string token, CancellationToken ct)
    {
        var source = Decode(token);
        if (source is null || !await IsAvailableAsync(db, source, ct)) return null;
        var offer = (await Offers(db, source.CompanyId, source.CampaignId).ToListAsync(ct)).SingleOrDefault(x => x.Id == source.VariantId && x.BriefVersion == source.BriefVersion);
        if (offer is null) return null;
        var followUp = await db.SalesCampaigns.IgnoreQueryFilters().AnyAsync(c => c.CompanyId == source.CompanyId && c.Id == source.CampaignId
            && c.OutboundEnabled && db.SalesAutomationPolicies.IgnoreQueryFilters().Any(p => p.CompanyId == c.CompanyId && p.OutboundEnabled)
            && db.SalesSequences.IgnoreQueryFilters().Any(s => s.CompanyId == c.CompanyId && s.Id == c.SalesSequenceId && s.Status == SalesStatuses.Active)
            && db.SalesSequenceSteps.IgnoreQueryFilters().Any(s => s.CompanyId == c.CompanyId && s.SalesSequenceId == c.SalesSequenceId && s.Channel == "email")
            && !db.SalesSequenceSteps.IgnoreQueryFilters().Any(s => s.CompanyId == c.CompanyId && s.SalesSequenceId == c.SalesSequenceId && s.Channel != "email"), ct);
        return new(offer.Body, offer.CallToAction, followUp);
    }

    public async Task<bool> SubmitAsync(string token, CampaignInquiry inquiry, CancellationToken ct)
    {
        var source = Decode(token);
        if (source is null || inquiry.SubmissionId == Guid.Empty || !await IsAvailableAsync(db, source, ct)) return false;
        var key = await db.SalesAutomationPolicies.IgnoreQueryFilters().Where(x => x.CompanyId == source.CompanyId)
            .Select(x => x.WebsiteLeadFormKey).SingleOrDefaultAsync(ct);
        if (key is null) return false;
        const string prefix = "offer-v1";
        var id = $"{prefix}:{source.CampaignId:N}:{inquiry.SubmissionId:N}";
        await capture.SubmitCampaignAsync(source, new WebsiteLeadSubmissionRequest(key, inquiry.Email, inquiry.Name, inquiry.CompanyName,
            inquiry.Message, null, FormId(source.CampaignId), ExternalSubmissionId: id, Utm: inquiry.Utm,
            Metadata: new Dictionary<string,string?> { ["variant"] = source.VariantId.ToString("D"), ["briefVersion"] = source.BriefVersion.ToString(),
                ["followUpConsent"] = inquiry.FollowUpConsent.ToString(), ["consentTextVersion"] = prefix },
            ContactConsent: inquiry.FollowUpConsent, ConsentLegalBasis: "consent"), ct);
        return true;
    }
}
