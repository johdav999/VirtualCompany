using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Documents;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Documents;

internal sealed partial class CompanyDocumentRepositorySynchronizationService
{
    private const string ScannerUnavailableCode = "virus_scanner_unavailable";
    private const string ScannerTimeoutCode = "virus_scan_timeout";
    private const string ScannerRecoveryPrefix = "scanner-recovery:";

    private static bool IsScannerOutage(string? code) => code is ScannerUnavailableCode or ScannerTimeoutCode;

    private async Task<bool> ScheduleScannerRecoveriesAsync(bool recoveryOnly, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var jobs = db.CompanyDocumentRepositorySynchronizationJobs.IgnoreQueryFilters().AsNoTracking();
        var activeJobs = jobs.Where(job => (!recoveryOnly || job.Mode == DocumentRepositorySynchronizationModes.ScannerRecovery)
            && (job.Status == DocumentRepositorySynchronizationStates.Queued
                || job.Status == DocumentRepositorySynchronizationStates.Running
                || job.Status == DocumentRepositorySynchronizationStates.RetryWaiting));
        var imports = db.CompanyDocumentRepositoryImportJobs.IgnoreQueryFilters().AsNoTracking();
        var candidates = await db.CompanyKnowledgeDocumentRemoteSources.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(source => (source.IsAvailable || source.UnavailableReason == "replacement_pending")
                && source.Connection.LifecycleState == DocumentRepositoryLifecycleStates.Active
                && source.Connection.SynchronizationPausedUtc == null
                && source.Document.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Failed
                && source.Document.CanRetry
                && (source.Document.FailureCode == ScannerUnavailableCode || source.Document.FailureCode == ScannerTimeoutCode)
                && !imports.Any(job => job.CompanyId == source.CompanyId && job.ConnectionId == source.ConnectionId
                    && (job.Status == DocumentRepositoryImportStates.Queued || job.Status == DocumentRepositoryImportStates.Running))
                && !activeJobs.Any(job => job.CompanyId == source.CompanyId && job.ConnectionId == source.ConnectionId)
                && !jobs.Any(job => job.CompanyId == source.CompanyId && job.ConnectionId == source.ConnectionId
                    && job.Mode == DocumentRepositorySynchronizationModes.ScannerRecovery
                    && job.IdempotencyKey.StartsWith(ScannerRecoveryPrefix + source.DocumentId.ToString().ToLower() + ":")
                    && job.UpdatedUtc >= source.Document.UpdatedUtc))
            .OrderBy(source => source.Document.UpdatedUtc).ThenBy(source => source.DocumentId)
            .Select(source => new { source.CompanyId, source.ConnectionId, source.DocumentId, source.Document.UpdatedUtc })
            .Take(20)
            .ToListAsync(cancellationToken);

        var hasDueRecovery = candidates.Count != 0 || await activeJobs.AnyAsync(job =>
            job.Mode == DocumentRepositorySynchronizationModes.ScannerRecovery
            && job.Connection.SynchronizationPausedUtc == null
            && (job.Status == DocumentRepositorySynchronizationStates.Queued
                || (job.Status == DocumentRepositorySynchronizationStates.RetryWaiting && job.NextRetryUtc <= now)
                || (job.Status == DocumentRepositorySynchronizationStates.Running && job.LeaseExpiresUtc <= now)),
            cancellationToken);
        if (!hasDueRecovery || !await scanner.IsAvailableAsync(cancellationToken)) return false;

        // Share the connection's ordinary job queue so regular synchronization and recovery do not
        // intentionally process the same file at the same time.
        foreach (var item in candidates.DistinctBy(item => (item.CompanyId, item.ConnectionId)))
        {
            var key = $"{ScannerRecoveryPrefix}{item.DocumentId:D}:{item.UpdatedUtc.Ticks}";
            var job = CompanyDocumentRepositorySynchronizationJob.RecoverScannerFailure(
                item.CompanyId, item.ConnectionId, key, correlation.CorrelationId ?? Guid.NewGuid().ToString("N"), now);
            db.CompanyDocumentRepositorySynchronizationJobs.Add(job);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException)
            {
                db.Entry(job).State = EntityState.Detached;
                if (!await jobs.AnyAsync(other => other.CompanyId == item.CompanyId && other.ConnectionId == item.ConnectionId
                    && other.IdempotencyKey == key, cancellationToken)) throw;
                continue;
            }
            await WriteAuditAsync(job, AuditEventActions.DocumentRepositorySynchronizationQueued, AuditEventOutcomes.Succeeded,
                "Queued repository synchronization.", cancellationToken);
        }
        return true;
    }

    private async Task RetryScannerBlockedFileAsync(CompanyDocumentRepositorySynchronizationJob job, GraphRepositoryContext context,
        CancellationToken cancellationToken)
    {
        if (!job.IdempotencyKey.StartsWith(ScannerRecoveryPrefix, StringComparison.Ordinal)
            || job.IdempotencyKey.Length <= ScannerRecoveryPrefix.Length + 36
            || !Guid.TryParseExact(job.IdempotencyKey.Substring(ScannerRecoveryPrefix.Length, 36), "D", out var documentId))
            throw new DocumentRepositoryUnavailableException("invalid_recovery_target", "Repository synchronization could not complete.");

        var source = await db.CompanyKnowledgeDocumentRemoteSources.IgnoreQueryFilters().AsNoTracking()
            .Include(item => item.Document)
            .SingleOrDefaultAsync(item => item.CompanyId == job.CompanyId && item.ConnectionId == job.ConnectionId
                && item.DocumentId == documentId && (item.IsAvailable || item.UnavailableReason == "replacement_pending"), cancellationToken);
        if (source is null
            || source.Document.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Blocked
            || (source.Document.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Failed
                && (!source.Document.CanRetry || !IsScannerOutage(source.Document.FailureCode)))
            || (source.Document.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Processed
                && source.Document.IndexingStatus == CompanyKnowledgeDocumentIndexingStatus.Indexed))
        {
            job.Complete(clock.GetUtcNow().UtcDateTime);
            return;
        }

        // Enumerate the approved root again to recover the current version and avoid retrying a file
        // that was removed or moved outside the root while the scanner was unavailable.
        var files = await graph.EnumerateFilesAsync(context, cancellationToken);
        var file = files.SingleOrDefault(item => item.ItemId == source.ItemId)
            ?? throw new DocumentRepositoryUnavailableException(DocumentRepositoryValidationCodes.NotFound, "The repository file is not available.");
        var change = new GraphRepositoryChange(file.ItemId, null, file.Name, false, false, file.SizeBytes,
            file.RemoteVersion, file.WebUrl, file.ContentType, file.LastModifiedUtc);
        var changed = await SynchronizeFileAsync(job, change, context, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        job.RecordPage(null, null, 1, changed ? 1 : 0, 0, 0, now);
        job.Complete(now);
    }
}
