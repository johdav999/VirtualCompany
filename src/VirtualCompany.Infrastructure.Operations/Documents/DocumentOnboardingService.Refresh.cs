using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Documents;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Shared.Contracts.Documents;

namespace VirtualCompany.Infrastructure.Documents;

public sealed partial class DocumentOnboardingService
{
    private const string RefreshChannel = "documentation_refresh";

    public async Task SourceIndexedAsync(DocumentationSourceIndexed source, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().SingleAsync(x => x.Id == source.CompanyId, ct);
        var mode = Mode(company.Settings);
        if (mode == DocumentationRefreshModes.Disabled || company.IsDemoTenant) return;
        var doc = await Ready(source.CompanyId).AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == source.DocumentId && x.CurrentChunkSetVersion == source.Version, ct);
        if (doc is null || !DocumentOnboardingWriter.CanCopyToWorkspace(policy, doc)) return;

        var recipients = await db.CompanyMemberships.AsNoTracking().Where(x => x.CompanyId == company.Id &&
            x.UserId.HasValue && x.Status == CompanyMembershipStatus.Active &&
            (x.Role == CompanyMembershipRole.Owner || x.Role == CompanyMembershipRole.Admin))
            .OrderBy(x => x.Role == CompanyMembershipRole.Owner ? 0 : 1).ThenBy(x => x.Id).ToListAsync(ct);
        if (recipients.Count == 0) return;
        var owner = recipients[0];
        var actor = new CompanyKnowledgeAccessContext(company.Id, owner.Id, owner.UserId!.Value, owner.Role.ToStorageValue());
        if (!await SourceAvailableAsync(doc, actor, ct)) return;

        var id = ThreadId(source);
        if (await Threads(company.Id).AnyAsync(x => x.Id == id, ct)) return;
        var advisor = await CompanyOnboardingWorkshopService.EnsureAdvisorAsync(db, company.Id, ct);
        var previous = await JobsAsync(company.Id, ct);
        var canStart = HasExtractor(doc) && Available(advisor) && await CanProcessAsync(doc, actor, advisor, ct);
        var automatically = mode == DocumentationRefreshModes.Enabled && canStart;
        var status = !canStart ? "access_required" : automatically ? "queued" : "awaiting_confirmation";
        var sv = (company.Language ?? company.Settings.Locale)?.StartsWith("sv", StringComparison.OrdinalIgnoreCase) == true;
        var (heading, body) = (status, sv) switch
        {
            ("queued", true) => ("Eva uppdaterar företagsdokumentationen", "En ny eller ändrad fil har indexerats. Eva uppdaterar företagsinformationen och länkar till resultatet."),
            ("queued", false) => ("Eva is refreshing your documentation", "A new or changed file was indexed. Eva is updating company information and linking the results."),
            ("awaiting_confirmation", true) => ("Företagsdokument väntar på bekräftelse", "En ny eller ändrad fil är redo. Öppna dokumenttråden och välj Uppdatera dokumentationen för att fortsätta."),
            ("awaiting_confirmation", false) => ("Documentation refresh needs confirmation", "A new or changed file is ready. Open its documentation thread and choose Refresh documentation to proceed."),
            (_, true) => ("Dokumentuppdatering kräver åtgärd", "Kontrollera Evas åtkomst till källan och AI-inställningen. Försök sedan igen i dokumenttråden."),
            _ => ("Documentation refresh needs attention", "Check Eva’s access to the source and the AI configuration, then retry in the documentation thread.")
        };

        var thread = new Conversation(id, company.Id, RefreshChannel, doc.Title[..Math.Min(doc.Title.Length, 200)],
            owner.UserId.Value, null, new Dictionary<string, JsonNode?>
            {
                ["documentId"] = doc.Id.ToString("D"), ["sourceVersion"] = source.Version, ["initialStatus"] = status,
                ["advisorId"] = advisor.Id.ToString("D")
            });
        db.Conversations.Add(thread);
        db.Messages.Add(new Message(Guid.NewGuid(), company.Id, id, "system", null, "text", body));
        var link = $"/settings/document-repositories?companyId={company.Id:D}&documentationThread={id:D}#documentation-refresh";
        foreach (var recipient in recipients.DistinctBy(x => x.UserId))
        {
            db.CompanyNotifications.Add(new CompanyNotification(Guid.NewGuid(), company.Id, recipient.UserId!.Value,
                CompanyNotificationType.ProactiveMessage, CompanyNotificationPriority.Normal, heading, body,
                RefreshChannel, id, link, null, $"documentation-refresh:{id:N}:{recipient.UserId:N}"));
        }
        if (automatically) EnqueueDocument(doc, owner.UserId.Value, previous, automatic: true);
        await SaveQueuedAsync(company.Id, ct);
    }

    public async Task<DocumentationRefreshState> GetRefreshStateAsync(Guid companyId, CancellationToken ct, Guid? refreshRunId = null)
    {
        var member = await MemberAsync(companyId, ct);
        if (!Manager(member.MembershipRole)) throw new UnauthorizedAccessException();
        var mode = await ModeAsync(companyId, ct);
        var threads = await Threads(companyId).Include(x => x.Messages).AsNoTracking()
            .OrderByDescending(x => x.CreatedUtc).ThenBy(x => x.Id).Take(50).ToListAsync(ct);
        var documentIds = threads.Select(DocumentId).ToArray();
        var docs = await Ready(companyId).AsNoTracking().Where(x => documentIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var allJobs = await JobsAsync(companyId, ct);
        var jobs = allJobs.ToLookup(x => x.CausationId);
        var actor = Context(member);
        var accessible = new HashSet<Guid>();
        foreach (var doc in docs.Values)
            if (DocumentOnboardingWriter.CanCopyToWorkspace(policy, doc) && policy.CanAccess(actor, doc) &&
                await SourceAvailableAsync(doc, actor, ct)) accessible.Add(doc.Id);
        var result = new List<DocumentationThread>();
        foreach (var thread in threads)
        {
            var documentId = DocumentId(thread);
            if (!accessible.Contains(documentId)) continue;
            var doc = docs[documentId];
            var version = thread.Metadata["sourceVersion"]!.GetValue<int>();
            var status = thread.Metadata["initialStatus"]!.GetValue<string>();
            if (version != doc.CurrentChunkSetVersion) status = "superseded";
            else
            {
                var latest = BatchStarts(doc)
                    .Select(index => LatestJob(jobs, doc, index))
                    .OfType<Job>().ToArray();
                if (latest.Any(x => x.Status is not (CompanyOutboxMessageStatus.Dispatched or CompanyOutboxMessageStatus.Failed))) status = "queued";
                else if (latest.Any(x => x.Status == CompanyOutboxMessageStatus.Failed)) status = "failed";
                else if (latest.Length > 0) status = "completed";
            }
            result.Add(new(thread.Id, thread.Subject!, version, status,
                thread.Messages.OrderBy(x => x.CreatedUtc).First().Body, thread.CreatedUtc,
                status is "awaiting_confirmation" or "access_required" or "failed"));
        }
        var correlation = RefreshCorrelation(refreshRunId);
        var progress = await BuildProgressAsync(companyId, actor, refreshRunId,
            allJobs.Where(job => correlation is null || job.CorrelationId == correlation), ct);
        return new(mode, CanChangeMode(member.MembershipRole), result, progress);
    }

    public async Task<DocumentationRefreshProgress> GetRefreshProgressAsync(Guid companyId, Guid? refreshRunId, CancellationToken ct)
    {
        var member = await MemberAsync(companyId, ct);
        if (!Manager(member.MembershipRole)) throw new UnauthorizedAccessException();
        return await BuildProgressAsync(companyId, Context(member), refreshRunId,
            await JobsAsync(companyId, ct, RefreshCorrelation(refreshRunId)), ct);
    }

    private async Task<DocumentationRefreshProgress> BuildProgressAsync(Guid companyId, CompanyKnowledgeAccessContext actor,
        Guid? refreshRunId, IEnumerable<Job> jobs, CancellationToken ct)
    {
        var latest = jobs.Where(job => job.CausationId is not null).GroupBy(job => job.CausationId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.MaxBy(job => job.CreatedUtc)!.Status, StringComparer.Ordinal);
        var documentIds = latest.Keys.Select(BatchDocumentId).Where(id => id.HasValue)
            .Select(id => id.GetValueOrDefault()).Distinct().ToArray();
        if (documentIds.Length == 0) return new(refreshRunId, 0, 0, 0, 0);

        var documents = await Ready(companyId).AsNoTracking().Where(doc => documentIds.Contains(doc.Id)).ToListAsync(ct);
        var queued = 0;
        var processing = 0;
        var completed = 0;
        var failed = 0;
        foreach (var doc in documents)
        {
            if (!DocumentOnboardingWriter.CanCopyToWorkspace(policy, doc) || !policy.CanAccess(actor, doc)) continue;
            foreach (var index in BatchStarts(doc))
            {
                if (!latest.TryGetValue(Key(doc, index), out var status) && !latest.TryGetValue(V3Key(doc, index), out status) &&
                    !latest.TryGetValue(LegacyKey(doc, index), out status)) continue;
                switch (status)
                {
                    case CompanyOutboxMessageStatus.InProgress: processing++; break;
                    case CompanyOutboxMessageStatus.Dispatched: completed++; break;
                    case CompanyOutboxMessageStatus.Failed: failed++; break;
                    case CompanyOutboxMessageStatus.Pending or CompanyOutboxMessageStatus.RetryScheduled: queued++; break;
                }
            }
        }
        return new(refreshRunId, queued, processing, completed, failed);
    }

    private static Guid? BatchDocumentId(string key)
    {
        var parts = key.Split(':');
        return parts.Length == 4 && (parts[0] is "onboard-v2" or "onboard-v3" or "onboard-v4" or "onboard-v5") && Guid.TryParseExact(parts[1], "N", out var documentId)
            ? documentId : null;
    }

    private static string? RefreshCorrelation(Guid? refreshRunId) => refreshRunId is Guid id
        ? $"documentation-refresh-run:{id:N}" : null;

    public async Task SetRefreshModeAsync(Guid companyId, string mode, CancellationToken ct)
    {
        var member = await MemberAsync(companyId, ct);
        if (!CanChangeMode(member.MembershipRole)) throw new UnauthorizedAccessException();
        if (!DocumentationRefreshModes.IsValid(mode)) throw new ArgumentException("Unknown documentation refresh mode.", nameof(mode));
        var company = await db.Companies.SingleAsync(x => x.Id == companyId, ct);
        company.Settings.DocumentationRefreshMode = mode;
        db.Entry(company).Property(x => x.Settings).IsModified = true;
        await db.SaveChangesAsync(ct);
    }

    public async Task RefreshThreadAsync(Guid companyId, Guid threadId, CancellationToken ct, Guid? refreshRunId = null)
    {
        var member = await MemberAsync(companyId, ct);
        if (!Manager(member.MembershipRole)) throw new UnauthorizedAccessException();
        var thread = await Threads(companyId).AsNoTracking().SingleOrDefaultAsync(x => x.Id == threadId, ct);
        if (thread is null) throw new KeyNotFoundException();
        var documentId = DocumentId(thread);
        var version = thread.Metadata["sourceVersion"]!.GetValue<int>();
        var doc = await Ready(companyId).AsNoTracking().SingleOrDefaultAsync(x => x.Id == documentId && x.CurrentChunkSetVersion == version, ct);
        if (doc is null) throw new KeyNotFoundException();
        var advisor = await AdvisorAsync(companyId, ct);
        if (!reasoning.IsConfigured || advisor is null || !Available(advisor) ||
            !DocumentOnboardingWriter.CanCopyToWorkspace(policy, doc) || !await CanProcessAsync(doc, Context(member), advisor, ct))
            throw new InvalidOperationException("Documentation processing is unavailable for this source.");
        EnqueueDocument(doc, member.UserId, await JobsAsync(companyId, ct), automatic: false, refreshRunId: refreshRunId);
        await SaveQueuedAsync(companyId, ct);
    }

    private IQueryable<Conversation> Threads(Guid companyId) => db.Conversations.Where(x =>
        x.CompanyId == companyId && x.ChannelType == RefreshChannel);

    private async Task<string> ModeAsync(Guid companyId, CancellationToken ct) => Mode(await db.Companies.AsNoTracking()
        .Where(x => x.Id == companyId).Select(x => x.Settings).SingleAsync(ct));

    private static string Mode(CompanySettings settings) => DocumentationRefreshModes.IsValid(settings.DocumentationRefreshMode)
        ? settings.DocumentationRefreshMode! : DocumentationRefreshModes.Enabled;

    private static bool CanChangeMode(CompanyMembershipRole role) => role is CompanyMembershipRole.Owner or CompanyMembershipRole.Admin;

    private static Guid DocumentId(Conversation thread) => Guid.Parse(thread.Metadata["documentId"]!.GetValue<string>());

    private static Guid ThreadId(DocumentationSourceIndexed source) => new(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"documentation-refresh:{source.CompanyId:N}:{source.DocumentId:N}:{source.Version}")).AsSpan(0, 16));
}
