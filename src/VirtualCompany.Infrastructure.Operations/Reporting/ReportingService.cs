using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed partial class ReportingService(VirtualCompanyDbContext db, IEnumerable<IReportProvider> providers,
    IEnumerable<IReportRenderer> renderers, IEnumerable<IReportCompletionHandler> completionHandlers, ICurrentUserAccessor currentUser,
    ICompanyMembershipContextResolver memberships, IAuditEventWriter audit, TimeProvider clock,
    ILogger<ReportingService>? logger = null) : IReportingService
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record ExecutionItem(string ReportKey, ReportParameters Parameters);
    private const int MaximumResultBytes = 8 * 1024 * 1024;

    public async Task<IReadOnlyList<ReportCatalogEntry>> GetCatalogAsync(Guid companyId, Guid actorUserId,
        string? module, CancellationToken ct)
    {
        await RequireActorAsync(companyId, actorUserId, ct);
        var entries = new List<ReportCatalogEntry>();
        foreach (var provider in providers.Where(x => module is null || x.Module == module))
        {
            try { entries.AddRange(await provider.GetCatalogAsync(companyId, actorUserId, ct)); }
            catch (UnauthorizedAccessException) { }
        }
        return entries.OrderBy(x => x.Module).ThenBy(x => x.Title).ToArray();
    }

    public async Task<ReportResult> PreviewAsync(Guid companyId, Guid actorUserId, string reportKey,
        ReportParameters parameters, CancellationToken ct)
    {
        await RequireActorAsync(companyId, actorUserId, ct);
        var provider = Provider(reportKey);
        await provider.AuthorizeAsync(companyId, actorUserId, reportKey, ct);
        var result = await provider.GenerateAsync(companyId, actorUserId, reportKey, Normalize(parameters), ct);
        await provider.AuthorizeAsync(companyId, actorUserId, reportKey, ct);
        ValidateResult(reportKey, result);
        return result;
    }

    public async Task<ReportRunDetail> GenerateAsync(Guid companyId, Guid actorUserId, GenerateReportRequest request, CancellationToken ct)
    {
        await RequireActorAsync(companyId, actorUserId, ct);
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 200)
            throw new ArgumentException("Supply a request identity of up to 200 characters.");
        var provider = Provider(request.ReportKey);
        await provider.AuthorizeAsync(companyId, actorUserId, request.ReportKey, ct);
        var entry = (await provider.GetCatalogAsync(companyId, actorUserId, ct)).SingleOrDefault(x => x.Key == request.ReportKey)
            ?? throw new UnauthorizedAccessException();
        if (!entry.Available) throw new ReportingException("report_unavailable", entry.UnavailableReason ?? "This report is unavailable.");
        var items = new[] { new ExecutionItem(request.ReportKey, Normalize(request.Parameters)) };
        var requestJson = JsonSerializer.Serialize(items, Json);
        var requestHash = Hash(requestJson);
        var existing = await Runs(companyId).SingleOrDefaultAsync(x => x.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing != null) return await ReplayAsync(existing, actorUserId, requestHash, ct);
        var run = new ReportRun(Guid.NewGuid(), companyId, actorUserId, entry.Key, entry.Module, entry.Title,
            request.IdempotencyKey, requestHash, requestJson, "manual", UtcNow);
        db.ReportRuns.Add(run);
        await AuditAsync(companyId, actorUserId, "report.queued", run.Id, "queued", ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            existing = await Runs(companyId).SingleOrDefaultAsync(x => x.IdempotencyKey == request.IdempotencyKey, ct);
            if (existing == null) throw;
            return await ReplayAsync(existing, actorUserId, requestHash, ct);
        }
        return Detail(run, []);
    }

    public async Task<IReadOnlyList<ReportRunSummary>> GetHistoryAsync(Guid companyId, Guid actorUserId,
        string? module, int skip, int take, CancellationToken ct)
    {
        await RequireActorAsync(companyId, actorUserId, ct);
        if (skip is < 0 or > 10000 || take is < 1 or > 100) throw new ArgumentException("Choose a bounded history page.");
        var rows = await Runs(companyId).AsNoTracking().Where(x => module == null || x.Module == module)
            .OrderByDescending(x => x.CreatedUtc).ThenByDescending(x => x.Id).Skip(skip).Take(take).ToListAsync(ct);
        var result = new List<ReportRunSummary>();
        foreach (var row in rows)
        {
            try { await AuthorizeRunAsync(row, actorUserId, ct); result.Add(Summary(row)); }
            catch (UnauthorizedAccessException) { }
        }
        return result;
    }

    public async Task<ReportRunDetail> GetRunAsync(Guid companyId, Guid actorUserId, Guid runId, CancellationToken ct)
    {
        await RequireActorAsync(companyId, actorUserId, ct);
        var row = await Runs(companyId).AsNoTracking().SingleOrDefaultAsync(x => x.Id == runId, ct) ?? throw new KeyNotFoundException();
        await AuthorizeRunAsync(row, actorUserId, ct);
        var suffix = ReportExportLabels.CacheSuffix;
        var artifacts = await db.ReportArtifacts.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.RunId == runId)
            .Where(x => x.Format == "json" || (suffix == "" ? !x.Format.Contains(".") : x.Format.EndsWith(suffix)))
            .Select(x => new ReportArtifactSummary(x.Id, x.Format == "json" || suffix == "" ? x.Format : x.Format.Substring(0, x.Format.Length - suffix.Length), x.FileName, x.ContentType, x.Checksum, x.CreatedUtc)).ToListAsync(ct);
        return Detail(row, artifacts);
    }

    public async Task<ReportDownload> ExportAsync(Guid companyId, Guid actorUserId, Guid runId, string format, CancellationToken ct)
    {
        var artifact = await PrepareExportCoreAsync(companyId, actorUserId, runId, format, ct);
        await AuditAsync(companyId, actorUserId, "report.export.downloaded", runId, format, ct);
        await db.SaveChangesAsync(ct);
        return new(artifact.FileName, artifact.ContentType, artifact.Content, artifact.Checksum);
    }

    public async Task<ReportArtifactSummary> PrepareExportAsync(Guid companyId, Guid actorUserId, Guid runId, string format, CancellationToken ct)
    {
        var artifact = await PrepareExportCoreAsync(companyId, actorUserId, runId, format, ct);
        await AuditAsync(companyId, actorUserId, "report.export.prepared", runId, format, ct);
        await db.SaveChangesAsync(ct);
        return new(artifact.Id, format, artifact.FileName, artifact.ContentType, artifact.Checksum, artifact.CreatedUtc);
    }

    private async Task<ReportArtifact> PrepareExportCoreAsync(Guid companyId, Guid actorUserId, Guid runId, string format, CancellationToken ct)
    {
        var detail = await GetRunAsync(companyId, actorUserId, runId, ct);
        if (detail.Summary.Status != "completed" || detail.Result == null)
            throw new ReportingException("report_not_complete", "Open a completed report before exporting.", true);
        var renderer = renderers.SingleOrDefault(x => x.Format == format)
            ?? throw new ArgumentException("Choose a supported export format.");
        // Existing artifacts use the bare format. JSON is the invariant evidence export.
        var storageFormat = format == "json" ? format : format + ReportExportLabels.CacheSuffix;
        var artifact = await Artifacts(companyId, runId).SingleOrDefaultAsync(x => x.Format == storageFormat, ct);
        if (artifact == null)
        {
            var display = format == "json" ? detail : detail with { Result = LocalizeForExport(detail.Result) };
            var download = await renderer.RenderAsync(display, ct);
            if (download.Content.Length > 32 * 1024 * 1024)
                throw new ReportingException("report_export_limit", "The export exceeds the 32 MiB limit. Use a smaller report scope.");
            artifact = new ReportArtifact(Guid.NewGuid(), companyId, runId, storageFormat, download.FileName,
                download.ContentType, Convert.ToHexString(SHA256.HashData(download.Content)), download.Content, UtcNow);
            db.ReportArtifacts.Add(artifact);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                artifact = await Artifacts(companyId, runId).SingleOrDefaultAsync(x => x.Format == storageFormat, ct);
                if (artifact == null) throw;
            }
        }
        if (Convert.ToHexString(SHA256.HashData(artifact.Content)) != artifact.Checksum)
            throw new ReportingException("report_artifact_integrity", "The retained artifact failed its integrity check.");
        await GetRunAsync(companyId, actorUserId, runId, ct);
        return artifact;
    }

    private ReportResult LocalizeForExport(ReportResult retained)
    {
        if (retained.ReportKey == "reporting.pack" && retained.NativePayload is { ValueKind: JsonValueKind.Array } payload)
        {
            var children = payload.Deserialize<ReportResult[]>(Json);
            if (children is { Length: > 0 })
                return WithPackContents(retained, children.Select(LocalizeForExport).ToArray());
        }
        var owner = providers.FirstOrDefault(provider => provider.ReportKeys.Contains(retained.ReportKey));
        return owner?.LocalizeForExport(retained) ?? retained;
    }

    internal async Task RequireActorAsync(Guid companyId, Guid actorUserId, CancellationToken ct)
    {
        if (companyId == Guid.Empty || actorUserId == Guid.Empty || currentUser.UserId != actorUserId || !currentUser.IsAuthenticated)
            throw new UnauthorizedAccessException();
        if (await memberships.ResolveAsync(companyId, ct) == null) throw new UnauthorizedAccessException();
    }

    private async Task AuthorizeRunAsync(ReportRun row, Guid actor, CancellationToken ct)
    {
        foreach (var item in Items(row)) await Provider(item.ReportKey).AuthorizeAsync(row.CompanyId, actor, item.ReportKey, ct);
    }

    private async Task<ReportRunDetail> ReplayAsync(ReportRun row, Guid actor, string hash, CancellationToken ct)
    {
        if (row.ActorUserId != actor || row.RequestHash != hash)
            throw new ReportingException("report_request_conflict", "This request identity is already bound to other report inputs.", true);
        return await GetRunAsync(row.CompanyId, actor, row.Id, ct);
    }

    internal IReportProvider Provider(string key) => providers.SingleOrDefault(x => x.ReportKeys.Contains(key))
        ?? throw new ReportingException("report_unknown", "Choose an available report.");
    internal static ReportParameters Normalize(ReportParameters parameters)
    {
        if (parameters?.Values == null || parameters.Values.Count > 40 || parameters.Values.Any(x =>
            string.IsNullOrWhiteSpace(x.Key) || x.Key.Length > 80 || x.Value == null || x.Value.Length > 2000))
            throw new ArgumentException("Report filters are invalid or too large.");
        return new(new SortedDictionary<string, string>(parameters.Values.ToDictionary(x => x.Key, x => x.Value), StringComparer.Ordinal));
    }

    internal static ExecutionItem[] Items(ReportRun row)
    {
        if (Hash(row.RequestJson) != row.RequestHash) throw new ReportingException("report_request_integrity", "The report request failed its integrity check.");
        return JsonSerializer.Deserialize<ExecutionItem[]>(row.RequestJson, Json) ?? throw new ReportingException("report_request_integrity", "The report request is unavailable.");
    }
    private static ReportRunDetail Detail(ReportRun row, IReadOnlyList<ReportArtifactSummary> artifacts)
    {
        ReportResult? result = null;
        if (row.ResultJson != null)
        {
            if (Hash(row.ResultJson) != row.Checksum) throw new ReportingException("report_integrity", "The retained report failed its integrity check.");
            result = JsonSerializer.Deserialize<ReportResult>(row.ResultJson, Json) ?? throw new ReportingException("report_integrity", "The retained report is unavailable.");
        }
        var monitor = row.ScheduleDefinitionJson == null ? null : JsonSerializer.Deserialize<ReportScheduleRequest>(row.ScheduleDefinitionJson, Json)?.Monitor;
        return new(Summary(row), Items(row).First().Parameters, result, artifacts, monitor);
    }
    internal static ReportRunSummary Summary(ReportRun row) => new(row.Id, row.CompanyId, row.ReportKey,
        row.Title, row.Status, row.Trigger, row.CreatedUtc, row.CompletedUtc, row.FailureCode, row.FailureMessage, row.Checksum, row.ScheduleId);
    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal DateTime UtcNow => clock.GetUtcNow().UtcDateTime;
    private IQueryable<ReportRun> Runs(Guid company) => db.ReportRuns.IgnoreQueryFilters().Where(x => x.CompanyId == company);
    private IQueryable<ReportArtifact> Artifacts(Guid company, Guid run) => db.ReportArtifacts.IgnoreQueryFilters().Where(x => x.CompanyId == company && x.RunId == run);
    internal Task AuditAsync(Guid company, Guid actor, string action, Guid target, string outcome, CancellationToken ct) =>
        audit.WriteAsync(new(company, "user", actor, action, "report", target.ToString(), outcome,
            DataSources: [target.ToString()], CorrelationId: $"report:{target:N}", OccurredUtc: UtcNow), ct);
    private static void ValidateResult(string reportKey, ReportResult result)
    {
        if (result.ReportKey != reportKey) throw new ReportingException("report_provider_contract", "The report provider returned an inconsistent identity.");
        ReportChartValidation.Validate(result);
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result, Json)) > MaximumResultBytes)
            throw new ReportingException("report_result_limit", "The report exceeds the 8 MiB retained-result limit. Use a smaller scope.");
    }
}
