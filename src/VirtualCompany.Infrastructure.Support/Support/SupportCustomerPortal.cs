using System.Data;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportCustomerPortal(VirtualCompanyDbContext db, IDataProtectionProvider protection,
    ICompanyExecutionScopeFactory scopes, ISupportTriageService triage, IAuditEventWriter audit,
    IConfiguration config, TimeProvider time, ISupportReplyDraftService replies) : ISupportCustomerPortal
{
    private readonly IDataProtector tokens = protection.CreateProtector("Support.CustomerCaseLink.v1");
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private Uri? Origin => Uri.TryCreate(config["SupportCustomerPortal:WebOrigin"], UriKind.Absolute, out var u)
        && (u.Scheme == "https" || (u.IsLoopback && u.Scheme == "http"))
        && u.AbsolutePath == "/" && u.UserInfo.Length == 0 && u.Query.Length == 0 && u.Fragment.Length == 0 ? u : null;

    private IQueryable<SupportCustomerAccess> Grants => db.Set<SupportCustomerAccess>().IgnoreQueryFilters();

    public async Task<string?> ReceiptAsync(Guid companyId, Guid caseId, string recipient, string? language, CancellationToken ct)
    {
        if (Origin is not { } origin) return null;
        if (await db.SupportMessages.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.SupportCaseId == caseId &&
            x.ClaimedCaseId.HasValue && !x.SenderReviewedUtc.HasValue, ct)) return null;
        var firstSender = await db.SupportMessages.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.SupportCaseId == caseId && x.Direction == SupportMessageDirections.Inbound && x.Channel == "email")
            .OrderBy(x => x.CreatedUtc).ThenBy(x => x.Id).Select(x => x.Sender).FirstOrDefaultAsync(ct);
        if (firstSender is null || !string.Equals(firstSender, recipient.Trim(), StringComparison.OrdinalIgnoreCase)) return null;

        var grant = await Grants.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.CaseId == caseId, ct);
        if (grant is null)
        {
            grant = new SupportCustomerAccess(companyId, caseId, firstSender, Now);
            db.Add(grant);
        }
        else if (grant.RevokedUtc.HasValue || !string.Equals(grant.Recipient, firstSender, StringComparison.OrdinalIgnoreCase))
            return null;
        else if (grant.ExpiresUtc <= Now) grant.Renew(Now);

        await db.SaveChangesAsync(ct);
        var token = tokens.Protect($"{companyId:N}.{caseId:N}.{grant.Version:N}");
        language ??= await db.Companies.AsNoTracking().Where(x => x.Id == companyId).Select(x => x.Language).SingleOrDefaultAsync(ct);
        var label = language?.Split('-')[0].ToLowerInvariant() switch
        {
            "sv" => "Följ ditt ärende och lämna återkoppling",
            "es" => "Consulta tu caso y valora la atención",
            "fr" => "Suivez votre demande et évaluez notre aide",
            _ => "Track your case and rate your support"
        };
        return label + "\n" + new Uri(origin, "help/case#" + token).AbsoluteUri;
    }

    public async Task RecordDeliveryAsync(Guid companyId, Guid caseId, CancellationToken ct)
    {
        var grant = await Grants.SingleAsync(x => x.CompanyId == companyId && x.CaseId == caseId, ct);
        grant.MarkDelivered(Now);
    }

    public async Task<SupportCustomerAccessState> AccessAsync(Guid companyId, Guid caseId, CancellationToken ct)
    {
        var c = await db.SupportCases.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == caseId, ct) ?? throw new KeyNotFoundException();
        var grant = await Grants.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.CaseId == caseId, ct);
        var receiptId = SupportCustomerAcknowledgement.DraftId(companyId, caseId);
        var pendingDelivery = await db.SupportReplyDrafts.AsNoTracking().Where(x => x.CompanyId == companyId && x.Id == receiptId &&
            x.ApprovedUtc != null && x.SentUtc == null).Select(x => x.DeliveryStatus).SingleOrDefaultAsync(ct);
        var problem = pendingDelivery switch
        {
            SupportReplyDeliveryStatuses.Failed => "ReceiptFailed",
            SupportReplyDeliveryStatuses.ReconciliationRequired => "ReceiptUncertain",
            _ => null
        };
        var queued = pendingDelivery != null && problem == null;
        string? preview = null;
        if (Origin != null && pendingDelivery == null && grant?.DeliveredUtc == null && grant?.RevokedUtc == null && c.FirstResponseSentUtc == null &&
            c.Status is not (SupportCaseStatuses.Resolved or SupportCaseStatuses.Closed) &&
            await db.SupportMessages.AnyAsync(x => x.CompanyId == companyId && x.SupportCaseId == caseId && x.Channel == "email" && x.Direction == SupportMessageDirections.Inbound, ct) &&
            !await db.SupportMessages.AnyAsync(x => x.CompanyId == companyId && x.SupportCaseId == caseId && x.ClaimedCaseId.HasValue && !x.SenderReviewedUtc.HasValue, ct))
        {
            var language = c.ConversationLanguage ?? await db.Companies.AsNoTracking().Where(x => x.Id == companyId).Select(x => x.Language).SingleOrDefaultAsync(ct);
            preview = SupportCustomerAcknowledgement.Body(c.CaseNumber, language);
        }
        return new(Origin != null, grant?.DeliveredUtc != null, grant?.RevokedUtc != null, grant?.ExpiresUtc, grant?.Score, preview, queued, problem);
    }

    public async Task<SupportCustomerAccessState> AcknowledgeAsync(Guid companyId, Guid caseId, Guid actor, string reviewedText, CancellationToken ct)
    {
        var current = await AccessAsync(companyId, caseId, ct);
        if (current.ReceiptQueued || current.Delivered) return current;
        if (current.ReceiptPreview == null || !string.Equals(current.ReceiptPreview, reviewedText, StringComparison.Ordinal)) throw new InvalidOperationException("receipt_changed");
        var id = SupportCustomerAcknowledgement.DraftId(companyId, caseId);
        var draft = await db.SupportReplyDrafts.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id && x.SupportCaseId == caseId, ct);
        if (draft is null)
        {
            draft = new(id, companyId, caseId, reviewedText, "Helpful", 1m, 1m, null, SupportCustomerAcknowledgement.Source, null, actor);
            db.SupportReplyDrafts.Add(draft);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                db.Entry(draft).State = EntityState.Detached;
                draft = await db.SupportReplyDrafts.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id && x.SupportCaseId == caseId, ct);
                if (draft is null) throw;
            }
        }
        if (draft.DraftBody != reviewedText || draft.SourceReferencesJson != SupportCustomerAcknowledgement.Source)
            throw new InvalidOperationException("receipt_changed");
        var first = await db.SupportMessages.AsNoTracking().Where(x => x.CompanyId == companyId && x.SupportCaseId == caseId &&
            x.Direction == SupportMessageDirections.Inbound && x.Channel == "email").OrderBy(x => x.CreatedUtc).ThenBy(x => x.Id).FirstAsync(ct);
        await replies.ApproveAndSendDraftAsync(companyId, actor, id, new(draft.UpdatedUtc,
            new(MailboxConnectionId: first.MailboxConnectionId, ToEmail: first.Sender, OriginalMessageId: first.ProviderMessageId, ProviderThreadId: first.ProviderThreadId)), ct);
        return await AccessAsync(companyId, caseId, ct);
    }

    public async Task<SupportCustomerAccessState> ChangeAccessAsync(Guid companyId, Guid caseId, Guid actor, bool revoke, CancellationToken ct)
    {
        var grant = await Grants.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.CaseId == caseId, ct) ?? throw new KeyNotFoundException();
        if (revoke) grant.Revoke(Now); else if (grant.RevokedUtc.HasValue) grant.Renew(Now);
        await audit.WriteAsync(new(companyId, AuditActorTypes.Human, actor, revoke ? "support.portal.revoked" : "support.portal.restored",
            "support_case", caseId.ToString("D"), AuditEventOutcomes.Succeeded, "Customer access changed.", ["support"]), ct);
        await db.SaveChangesAsync(ct);
        return await AccessAsync(companyId, caseId, ct);
    }

    public async Task<SupportCustomerCaseView> ViewAsync(string token, CancellationToken ct)
    {
        var grant = await AuthenticateAsync(token, ct);
        using var scope = scopes.BeginScope(grant.CompanyId);
        var c = await db.SupportCases.AsNoTracking().SingleAsync(x => x.Id == grant.CaseId && x.CompanyId == grant.CompanyId, ct);
        var company = await db.Companies.AsNoTracking().Where(x => x.Id == grant.CompanyId).Select(x => x.Name).SingleAsync(ct);
        var recipient = grant.Recipient.ToLowerInvariant();
        var messages = await db.SupportMessages.AsNoTracking().Where(x => x.SupportCaseId == grant.CaseId && x.CompanyId == grant.CompanyId &&
            (x.Channel == "email" || x.Channel == "portal") && !x.ProviderDeleted &&
            ((x.Direction == SupportMessageDirections.Inbound && x.Sender.ToLower() == recipient) ||
            (x.Direction == SupportMessageDirections.Outbound && x.Recipient != null && x.Recipient.ToLower() == recipient)))
            .OrderByDescending(x => x.OccurredUtc).ThenByDescending(x => x.Id).Take(30)
            .Select(x => new SupportCustomerMessageView(x.Direction == SupportMessageDirections.Inbound, x.Body, x.OccurredUtc)).ToListAsync(ct);
        messages.Reverse();
        var status = c.Status switch
        {
            SupportCaseStatuses.Resolved or SupportCaseStatuses.Closed => "Resolved",
            SupportCaseStatuses.WaitingForCustomer => "AwaitingYou",
            _ => "Open"
        };
        return new(grant.CompanyId, company, c.CaseNumber, c.Subject, status, status == "Resolved" && !grant.Score.HasValue, grant.Score, messages);
    }

    public Task ReplyAsync(string token, SupportCustomerReplyRequest input, CancellationToken ct)
    {
        if (input.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(input.Body) || input.Body.Length > 8000)
            throw new ArgumentException("invalid_reply");
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
            var grant = await AuthenticateAsync(token, ct);
            using var scope = scopes.BeginScope(grant.CompanyId);
            var reference = $"portal:{grant.CaseId:N}:{input.OperationId:N}";
            var prior = await db.SupportMessages.AsNoTracking().AnyAsync(x => x.CompanyId == grant.CompanyId && x.SupportCaseId == grant.CaseId &&
                x.ProviderMessageId == reference, ct);
            if (!prior)
            {
                var c = await db.SupportCases.SingleAsync(x => x.CompanyId == grant.CompanyId && x.Id == grant.CaseId, ct);
                var now = Now;
                db.SupportMessages.Add(new(Guid.NewGuid(), grant.CompanyId, grant.CaseId, SupportMessageDirections.Inbound, "portal",
                    grant.Recipient, null, input.Body, now, providerMessageId: reference));
                c.MarkCustomerMessage(now);
                db.SupportCaseEvents.Add(new(Guid.NewGuid(), grant.CompanyId, grant.CaseId, SupportCaseEventTypes.MessageReceived,
                    "Customer replied through the case link.", AuditActorTypes.System, null, now));
                await db.SaveChangesAsync(ct);
                await triage.TriageAsync(grant.CompanyId, Guid.Empty, grant.CaseId, ct);
            }
            if (tx != null) await tx.CommitAsync(ct);
        });
    }

    public Task RateAsync(string token, int score, CancellationToken ct)
    {
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
            var grant = await AuthenticateAsync(token, ct);
            using var scope = scopes.BeginScope(grant.CompanyId);
            var resolved = await db.SupportCases.AnyAsync(x => x.CompanyId == grant.CompanyId && x.Id == grant.CaseId &&
                (x.Status == SupportCaseStatuses.Closed || x.Status == SupportCaseStatuses.Resolved), ct);
            if (!resolved) throw new InvalidOperationException("case_open");
            grant.Rate(score, Now);
            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        });
    }

    public async Task<SupportCustomerFeedback> FeedbackAsync(Guid companyId, CancellationToken ct)
    {
        var ratings = await (from g in db.Set<SupportCustomerAccess>().AsNoTracking()
            join c in db.SupportCases.AsNoTracking() on g.CaseId equals c.Id
            where g.CompanyId == companyId && c.CompanyId == companyId && g.DeliveredUtc != null &&
                (g.Score != null || c.Status == SupportCaseStatuses.Resolved || c.Status == SupportCaseStatuses.Closed)
            group g by g.CompanyId into cohort
            select new SupportCustomerFeedback(cohort.Count(), cohort.Count(x => x.Score != null), cohort.Count(x => x.Score >= 4))).SingleOrDefaultAsync(ct);
        return ratings ?? new(0, 0, 0);
    }

    private async Task<SupportCustomerAccess> AuthenticateAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 1024) throw new KeyNotFoundException();
        string[] fields;
        try { fields = tokens.Unprotect(token).Split('.'); }
        catch (CryptographicException) { throw new KeyNotFoundException(); }
        if (fields.Length != 3 || !Guid.TryParseExact(fields[0], "N", out var company) || !Guid.TryParseExact(fields[1], "N", out var id)
            || !Guid.TryParseExact(fields[2], "N", out var version)) throw new KeyNotFoundException();
        var now = Now;
        return await Grants.SingleOrDefaultAsync(x => x.CompanyId == company && x.CaseId == id && x.Version == version &&
            x.RevokedUtc == null && x.ExpiresUtc > now, ct) ?? throw new KeyNotFoundException();
    }
}
