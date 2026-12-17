using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Support;
using VirtualCompany.Application.Workflows;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportMailboxRoutingService(VirtualCompanyDbContext db, ISupportMailboxIngestionService ingestion,
    ISupportAgentOrchestrationService? agentOrchestration = null, ILogger<SupportMailboxRoutingService>? logger = null,
    ICompanyExecutionScopeFactory? companyScopes = null, ISupportMailboxEvidenceReader? reader = null,
    IDistributedLockProvider? locks = null) : ISupportMailboxRoutingService
{
    public async Task<SupportMailboxRoutingResult> RouteUnlinkedInboundMessagesAsync(DateTime sinceUtc, int batchSize, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var limit = Math.Clamp(batchSize, 1, 200);
        // Unprocessed durable snapshots survive outages longer than the ordinary mailbox lookback.
        var deferred = db.Set<SupportIntakeFailure>().IgnoreQueryFilters().Where(x => x.RetryUtc == null || x.RetryUtc > now);
        var snapshots = await db.EmailMessageSnapshots.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.FromAddress != null && s.MailboxConnection.Purpose == MailboxPurpose.Support &&
                s.MailboxConnection.CompanyId == s.CompanyId &&
                (!db.SupportMessages.IgnoreQueryFilters().Any(m => m.CompanyId == s.CompanyId && m.EmailMessageSnapshotId == s.Id) ||
                    s.Attachments.Any(a => a.CompanyId == s.CompanyId &&
                        !db.Set<SupportMailAttachment>().IgnoreQueryFilters().Any(f => f.CompanyId == s.CompanyId && f.ProviderId == a.ExternalAttachmentId &&
                            db.SupportMessages.IgnoreQueryFilters().Any(m => m.CompanyId == s.CompanyId && m.Id == f.MessageId && m.EmailMessageSnapshotId == s.Id))) ||
                    db.Set<SupportIntakeFailure>().IgnoreQueryFilters().Any(f => f.CompanyId == s.CompanyId && f.Stage == "intake" && f.ItemId == s.Id)) &&
                !deferred.Any(f => f.CompanyId == s.CompanyId && f.Stage == "intake" && f.ItemId == s.Id))
            .OrderBy(s => s.ReceivedUtc ?? s.CreatedUtc).ThenBy(s => s.Id)
            .Select(s => new { s.Id, s.CompanyId }).Take(limit).ToListAsync(ct);
        int routed = 0, created = 0, duplicates = 0;
        foreach (var item in snapshots)
        {
            using var company = companyScopes?.BeginScope(item.CompanyId);
            await using var lease = locks == null ? null : await locks.TryAcquireAsync($"support-intake:{item.CompanyId:N}:{item.Id:N}", TimeSpan.FromMinutes(5), ct);
            if (locks != null && lease == null) continue;
            try
            {
                var s = await db.EmailMessageSnapshots.AsNoTracking().Include(x => x.MailboxConnection).Include(x => x.Attachments)
                    .SingleAsync(x => x.CompanyId == item.CompanyId && x.Id == item.Id, ct);
                var existing = await db.SupportMessages.AsNoTracking().FirstOrDefaultAsync(m =>
                    m.CompanyId == s.CompanyId && m.Direction == SupportMessageDirections.Inbound &&
                    (m.EmailMessageSnapshotId == s.Id || (m.MailboxConnectionId == s.MailboxConnectionId && m.ProviderMessageId == s.ExternalMessageId)), ct);
                MailboxInboundMessage? full = null;
                if (existing == null && reader != null) full = await reader.MessageAsync(s.CompanyId, s.MailboxConnectionId, s.ExternalMessageId, ct);
                var attachments = s.Attachments.Select(a => new SupportMailboxAttachmentInput(a.ExternalAttachmentId, a.FileName ?? "attachment", a.SizeBytes))
                    .Concat(full?.Attachments.Select(a => new SupportMailboxAttachmentInput(a.ExternalAttachmentId, a.FileName ?? "attachment", a.SizeBytes)) ?? []).ToArray();
                var result = await ingestion.IngestMessageAsync(s.CompanyId, new(s.MailboxConnectionId, s.Id, full?.Sender.Email ?? s.FromAddress!,
                    full?.Sender.DisplayName ?? s.FromDisplayName, full?.Recipients.FirstOrDefault()?.Email ?? s.MailboxConnection.EmailAddress,
                    full?.Subject ?? s.Subject ?? "Support", full != null ? SupportInboundText.Body(full) : s.UntrustedBodyText ?? s.Subject ?? "Support",
                    s.ExternalMessageId, full == null ? null : SupportInboundText.Thread(s.MailboxConnection.Provider, full),
                    full?.ReceivedUtc ?? s.ReceivedUtc ?? s.CreatedUtc, attachments), ct);
                if (result.Deduplicated) duplicates++; else routed++;
                if (result.CreatedCase) created++;
                await ClearFailureAsync(item.CompanyId, item.Id, "intake", ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                await RecordFailureAsync(item.CompanyId, item.Id, "intake", ex, ct);
            }
            finally { db.ChangeTracker.Clear(); }
        }

        if (agentOrchestration is not null)
        {
            var pending = await db.SupportMessages.IgnoreQueryFilters().AsNoTracking().Where(m => m.AgentWorkPending &&
                !db.SupportMessages.IgnoreQueryFilters().Any(h => h.CompanyId == m.CompanyId && h.SupportCaseId == m.SupportCaseId &&
                    h.ClaimedCaseId != null && h.SenderReviewedUtc == null) &&
                !deferred.Any(f => f.CompanyId == m.CompanyId && f.Stage == "draft" && f.ItemId == m.Id))
                .OrderBy(m => m.CreatedUtc).ThenBy(m => m.Id).Select(m => new { m.Id, m.CompanyId, m.SupportCaseId })
                .Take(limit).ToListAsync(ct);
            foreach (var item in pending)
            {
                using var company = companyScopes?.BeginScope(item.CompanyId);
                await using var lease = locks == null ? null : await locks.TryAcquireAsync($"support-agent:{item.CompanyId:N}:{item.Id:N}", TimeSpan.FromMinutes(5), ct);
                if (locks != null && lease == null) continue;
                try
                {
                    if (!await db.SupportMessages.AnyAsync(m => m.CompanyId == item.CompanyId && m.Id == item.Id && m.AgentWorkPending, ct)) continue;
                    await agentOrchestration.RunAsync(item.CompanyId, Guid.Empty, item.SupportCaseId,
                        new RunSupportAgentRequest($"support-inbound:{item.Id:N}"), ct);
                    var message = await db.SupportMessages.SingleAsync(x => x.CompanyId == item.CompanyId && x.Id == item.Id, ct);
                    message.CompleteAgentWork();
                    await ClearFailureAsync(item.CompanyId, item.Id, "draft", ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    await RecordFailureAsync(item.CompanyId, item.Id, "draft", ex, ct);
                }
                finally { db.ChangeTracker.Clear(); }
            }
        }
        return new(snapshots.Count, routed, created, duplicates);
    }

    private async Task ClearFailureAsync(Guid company, Guid item, string stage, CancellationToken ct)
    {
        var failure = await db.Set<SupportIntakeFailure>().SingleOrDefaultAsync(f => f.CompanyId == company && f.ItemId == item && f.Stage == stage, ct);
        if (failure != null) db.Remove(failure);
        await db.SaveChangesAsync(ct);
    }

    private async Task RecordFailureAsync(Guid company, Guid item, string stage, Exception ex, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var failure = await db.Set<SupportIntakeFailure>().SingleOrDefaultAsync(f => f.CompanyId == company && f.ItemId == item && f.Stage == stage, ct);
        if (failure is null) db.Add(failure = new SupportIntakeFailure(company, item, stage));
        failure.Record(DateTime.UtcNow);
        await db.SaveChangesAsync(ct);
        logger?.LogWarning("Support {Stage} failed for company {CompanyId}, item {ItemId}: {ErrorType}. Attempt {Attempt}.",
            stage, company, item, ex.GetType().Name, failure.Attempts);
    }
}
