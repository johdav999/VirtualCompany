using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportTriageService(
    VirtualCompanyDbContext db,
    IAuditEventWriter audit,
    ISupportSlaPolicyService? policies = null,
    ICompanyOutboxEnqueuer? outbox = null) : ISupportTriageService
{
    public async Task<SupportTriageResult?> TriageAsync(Guid companyId, Guid userId, Guid supportCaseId, CancellationToken cancellationToken)
    {
        var item = await db.SupportCases.Include(x => x.Messages).Include(x => x.Events)
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == supportCaseId, cancellationToken);
        if (item is null) return null;
        var inbound = item.Messages.Where(x => x.Direction == SupportMessageDirections.Inbound && !x.ProviderDeleted &&
                (x.ClaimedCaseId == null || x.SenderReviewedUtc != null))
            .OrderBy(x => x.OccurredUtc).ThenBy(x => x.CreatedUtc).ThenBy(x => x.Id).ToArray();
        var latest = inbound.LastOrDefault();
        if (latest?.Id == item.LastTriagedMessageId && item.ConfidenceScore.HasValue)
            return Result(item);
        if (latest is null && item.Messages.Any(x => x.ClaimedCaseId.HasValue && x.SenderReviewedUtc == null))
            return null;

        var language = await db.Companies.AsNoTracking().Where(x => x.Id == companyId).Select(x => x.Language)
            .SingleOrDefaultAsync(cancellationToken);
        string Local(string key) => SupportLifecycleText.Get(key, language);
        var signals = SupportTriageSignals.Classify(item.Subject, latest?.Body ?? item.Description ?? string.Empty);
        if (inbound.Length == 1 && item.ConversationLanguage == null && signals.Language != null)
            item.SetConversationLanguage(signals.Language);
        var historicalCategory = item.Events.Any(x => x.ActorType == AuditActorTypes.Human &&
            x.EventType == SupportCaseEventTypes.Triaged && (x.Metadata["field"]?.ToString() == "category" ||
            x.Summary.StartsWith("Category changed to ", StringComparison.Ordinal)));
        var humanPriority = item.Events.Any(x => x.ActorType == AuditActorTypes.Human && x.EventType == SupportCaseEventTypes.PriorityChanged);
        var category = historicalCategory || signals.Category == SupportCaseCategories.GeneralQuestion && item.ConfidenceScore.HasValue
            ? item.Category : signals.Category;
        var priority = humanPriority || item.Status == SupportCaseStatuses.Escalated || item.Priority == SupportPriorities.Urgent
            ? item.Priority : signals.HighPriority ? SupportPriorities.High : item.Priority;
        var confidence = signals.Category != SupportCaseCategories.GeneralQuestion ? .82m : .55m;
        var next = category is SupportCaseCategories.Billing or SupportCaseCategories.Refund or SupportCaseCategories.BugReport or SupportCaseCategories.ChurnRisk
            ? category : SupportCaseCategories.GeneralQuestion;
        var tier = await ResolveCustomerTierAsync(item, latest, cancellationToken);
        var before = item.Status;
        if (latest != null)
        {
            var terminalTime = item.ClosedUtc ?? item.ResolvedUtc;
            var recent = terminalTime == null || latest.OccurredUtc >= terminalTime;
            if (recent && before is (SupportCaseStatuses.Resolved or SupportCaseStatuses.Closed))
            {
                item.SetStatus(SupportCaseStatuses.Reopened);
                db.SupportCaseEvents.Add(new SupportCaseEvent(Guid.NewGuid(), companyId, item.Id, SupportCaseEventTypes.Reopened,
                    Local("Reopened"), AuditActorTypes.System, null, DateTime.UtcNow));
            }
            else if (before == SupportCaseStatuses.WaitingForCustomer &&
                     latest.OccurredUtc >= item.Events.Where(x => x.ToStatus == before || x.EventType == SupportCaseEventTypes.StatusChanged)
                         .Select(x => (DateTime?)x.OccurredUtc).Max().GetValueOrDefault())
                item.SetStatus(SupportCaseStatuses.Triaged);

            var lastSent = item.Messages.Where(x => x.Direction == SupportMessageDirections.Outbound)
                .Select(x => (DateTime?)x.OccurredUtc).Append(item.FirstResponseSentUtc).Max();
            if (lastSent.HasValue && latest.OccurredUtc > lastSent &&
                item.Status is not (SupportCaseStatuses.Resolved or SupportCaseStatuses.Closed))
            {
                var since = inbound.First(x => x.OccurredUtc > lastSent).OccurredUtc;
                item.SetNextResponse(since, since.AddMinutes(SupportSlaPolicyService.DefaultDurations(priority).First));
            }
            if ((inbound.Length > 1 || item.FirstResponseSentUtc.HasValue) && recent)
                NotifyOwner(item, latest.Id, Local("Replied"), string.Format(Local("OpenCase"), item.CaseNumber));
            item.RecordTriagedMessage(latest.Id);
        }

        item.SetTriage(category, priority, signals.Negative ? "Negative" : "Neutral", confidence, Local(next), Local("Triage"),
            item.IsVipRisk, category == SupportCaseCategories.ChurnRisk, item.IsSlaRisk);
        if (policies != null) await SupportCaseTargets.ApplyAsync(policies, item, tier, cancellationToken);
        var actor = userId == Guid.Empty ? AuditActorTypes.System : AuditActorTypes.Human;
        db.SupportCaseEvents.Add(new SupportCaseEvent(Guid.NewGuid(), companyId, item.Id, SupportCaseEventTypes.Triaged,
            Local("Triage"), actor, userId == Guid.Empty ? null : userId, DateTime.UtcNow));
        await audit.WriteAsync(new AuditEventWriteRequest(companyId, actor, userId == Guid.Empty ? null : userId,
            "support.case.triaged", "support_case", item.Id.ToString("D"), AuditEventOutcomes.Succeeded, Local("Triage"), ["support"]), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Result(item);
    }

    private async Task<string?> ResolveCustomerTierAsync(SupportCase item, SupportMessage? latest, CancellationToken ct)
    {
        if (item.CustomerCompanyId == null && latest?.Channel == "email")
        {
            var address = latest.Sender.Trim().ToLowerInvariant();
            var matches = await db.Contacts.AsNoTracking().Where(x => x.CompanyId == item.CompanyId && !x.IsDeleted && x.Email == address)
                .Select(x => new { x.Id, x.CustomerCompanyId }).Take(2).ToListAsync(ct);
            if (matches.Count == 1)
                item.LinkContext(matches[0].Id, matches[0].CustomerCompanyId, item.RelatedInvoiceId, item.RelatedPaymentId);
        }
        return await SupportCaseTargets.GetTierAsync(db, item, ct);
    }

    private void NotifyOwner(SupportCase item, Guid messageId, string title, string body)
    {
        if (outbox is null) return;
        var key = $"support-followup:{item.Id:N}:{messageId:N}";
        outbox.Enqueue(item.CompanyId, CompanyOutboxTopics.NotificationDeliveryRequested,
            new NotificationDeliveryRequestedMessage(item.CompanyId, CompanyNotificationType.ProactiveMessage.ToStorageValue(),
                CompanyNotificationPriority.Normal.ToStorageValue(), title, body, "support_case", item.Id, $"/support/cases/{item.Id:D}",
                item.AssignedUserId, item.AssignedUserId.HasValue ? null : "support_supervisor", null, null, key, null),
            idempotencyKey: key, causationId: messageId.ToString("N"));
    }

    private static SupportTriageResult Result(SupportCase item) =>
        new(item.Id, item.Category, item.Priority, item.Sentiment ?? "Neutral", item.ConfidenceScore ?? 0,
            item.SuggestedNextAction ?? string.Empty, item.RationaleSummary ?? string.Empty, item.IsVipRisk, item.IsChurnRisk, item.IsSlaRisk);
}
