using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Documents;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Documents;

namespace VirtualCompany.Infrastructure.Documents;

public sealed partial class DocumentOnboardingService : IDocumentOnboardingService
{
    private const int BatchSize = 6;
    private readonly VirtualCompanyDbContext db;
    private readonly ICompanyMembershipContextResolver memberships;
    private readonly IKnowledgeAccessPolicyEvaluator policy;
    private readonly IRemoteKnowledgeSourceAvailabilityGate remote;
    private readonly ICompanyOutboxEnqueuer outbox;
    private readonly IAgentReasoningGateway reasoning;
    private readonly IServiceScopeFactory scopes;

    public DocumentOnboardingService(VirtualCompanyDbContext db, ICompanyMembershipContextResolver memberships,
        IKnowledgeAccessPolicyEvaluator policy, IRemoteKnowledgeSourceAvailabilityGate remote,
        ICompanyOutboxEnqueuer outbox, IAgentReasoningGateway reasoning, IServiceScopeFactory scopes)
    {
        this.db = db;
        this.memberships = memberships;
        this.policy = policy;
        this.remote = remote;
        this.outbox = outbox;
        this.reasoning = reasoning;
        this.scopes = scopes;
    }

    public async Task QueueAsync(Guid companyId, CancellationToken ct, Guid? refreshRunId = null)
    {
        var member = await MemberAsync(companyId, ct);
        if (!Manager(member.MembershipRole)) throw new UnauthorizedAccessException();
        var advisor = await CompanyOnboardingWorkshopService.EnsureAdvisorAsync(db, companyId, ct);
        if (!Available(advisor)) return;
        var actor = Context(member);
        var previous = await JobsAsync(companyId, ct);
        foreach (var doc in await Ready(companyId).AsNoTracking().ToListAsync(ct))
        {
            if (!HasExtractor(doc) || !DocumentOnboardingWriter.CanCopyToWorkspace(policy, doc) || !await CanProcessAsync(doc, actor, advisor, ct)) continue;
            EnqueueDocument(doc, member.UserId, previous, automatic: false, refreshRunId: refreshRunId);
        }
        await SaveQueuedAsync(companyId, ct);
    }

    private void EnqueueDocument(CompanyKnowledgeDocument doc, Guid userId, IReadOnlyList<Job> previous, bool automatic,
        Guid? refreshRunId = null)
    {
        var marketingMarkdown = DocumentOnboardingMarketingMarkdown.Matches(doc);
        var departmentKnowledge = !marketingMarkdown && DocumentOnboardingKnowledgeSource.Matches(doc);
        foreach (var index in BatchStarts(doc))
        {
            var key = MakeKey(doc, index, departmentKnowledge ? "onboard-v5" : marketingMarkdown ? "onboard-v4" : "onboard-v3");
            var attempts = previous.Where(x => x.CausationId == key).ToArray();
            if (attempts.Any(x => x.Status != CompanyOutboxMessageStatus.Failed)) continue;
            outbox.Enqueue(doc.CompanyId, ClassifyOnboardingDocument.Topic,
                new ClassifyOnboardingDocument(doc.CompanyId, doc.Id, doc.CurrentChunkSetVersion, index, userId)
                {
                    ApplyRecords = true, Automatic = automatic, IncludesMarketingStrategy = true,
                    IncludesMarketingMarkdown = marketingMarkdown, IncludesDepartmentKnowledge = departmentKnowledge
                },
                correlationId: RefreshCorrelation(refreshRunId),
                idempotencyKey: $"{key}:{attempts.Length}", causationId: key);
        }
    }

    private async Task SaveQueuedAsync(Guid companyId, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException)
            {
                // A concurrent Onboard may already have scheduled some of this batch.
                var keys = await db.CompanyOutboxMessages.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && x.Topic == ClassifyOnboardingDocument.Topic)
                    .Select(x => x.IdempotencyKey).ToListAsync(ct);
                var existing = keys.ToHashSet(StringComparer.Ordinal);
                var duplicates = db.ChangeTracker.Entries<CompanyOutboxMessage>().Where(x =>
                    x.State == EntityState.Added && x.Entity.CompanyId == companyId &&
                    x.Entity.Topic == ClassifyOnboardingDocument.Topic && existing.Contains(x.Entity.IdempotencyKey)).ToArray();
                if (duplicates.Length == 0) throw;
                foreach (var duplicate in duplicates) duplicate.State = EntityState.Detached;
            }
        }
    }

    public async Task ProcessAsync(ClassifyOnboardingDocument request, CancellationToken ct)
    {
        if (!request.ApplyRecords) return; // Pre-upgrade jobs only authorized excerpt classification.
        if (request.Automatic && await ModeAsync(request.CompanyId, ct) != DocumentationRefreshModes.Enabled)
            throw new InvalidOperationException("Automatic documentation refresh now requires manual confirmation.");
        var member = await db.CompanyMemberships.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == request.CompanyId &&
            x.UserId == request.UserId && x.Status == CompanyMembershipStatus.Active, ct);
        var doc = await Ready(request.CompanyId).AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.DocumentId &&
            x.CurrentChunkSetVersion == request.Version, ct);
        if (doc is null) return; // A replacement or removal supersedes this work item.
        var advisor = await AdvisorAsync(request.CompanyId, ct);
        if (member is null || !Manager(member.Role) || advisor is null || !Available(advisor) ||
            !DocumentOnboardingWriter.CanCopyToWorkspace(policy, doc) ||
            !await CanProcessAsync(doc, new(request.CompanyId, member.Id, request.UserId, member.Role.ToStorageValue()), advisor, ct))
            throw new InvalidOperationException("Document onboarding access is unavailable.");
        var batch = ActiveChunks(doc).AsNoTracking();
        if (!request.IncludesDepartmentKnowledge)
            batch = batch.Where(x => x.ChunkIndex >= request.FirstChunk && x.ChunkIndex < request.FirstChunk + BatchSize);
        var chunks = await batch.OrderBy(x => x.ChunkIndex).ToListAsync(ct);
        var annotation = AnnotationFor(request);
        var pending = chunks.Where(x => !x.Metadata.ContainsKey(annotation)).ToArray();
        if (pending.Length == 0) return;
        var fields = new List<DocumentOnboardingClassifier.Field>();
        if (request.IncludesDepartmentKnowledge)
        {
            if (request.FirstChunk != 0 || !DocumentOnboardingKnowledgeSource.Matches(doc)) return;
            fields.AddRange(DocumentOnboardingKnowledgeSource.Read(doc, chunks));
            if (fields.Count == 0) throw new InvalidOperationException("No indexed evidence was found for the structured knowledge document.");
        }
        else if (request.IncludesMarketingMarkdown)
        {
            if (!DocumentOnboardingMarketingMarkdown.Matches(doc)) return;
            // Choose the same evidence chunk on retries and when adjacent chunks overlap.
            var indexedChunks = await ActiveChunks(doc).AsNoTracking().OrderBy(x => x.ChunkIndex).ToListAsync(ct);
            fields.AddRange(DocumentOnboardingMarketingMarkdown.Read(doc, indexedChunks));
        }
        else
        {
            if (request.IncludesMarketingStrategy && DocumentOnboardingMarketingMarkdown.Matches(doc)) return;
            var context = new DocumentOnboardingClassifier.ClassifyContext(doc.CompanyId, advisor.Id, request.UserId, doc.Title);
            foreach (var group in pending.GroupBy(chunk => chunk.Metadata.ContainsKey(DocumentOnboardingClassifier.Annotation)))
                fields.AddRange(await DocumentOnboardingClassifier.ClassifyAsync(reasoning, context, group.ToArray(), ct,
                    strategyOnly: group.Key, includeStrategy: request.IncludesMarketingStrategy));
        }
        var ids = pending.Select(x => x.Id).ToArray();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(request.CompanyId);
            await scope.ServiceProvider.GetRequiredService<DocumentOnboardingWriter>().ApplyAsync(request, advisor.Id, ids, fields, ct);
        });
    }

    public async Task<DocumentOnboardingReport> ReadAsync(Guid companyId, string? section, CancellationToken ct)
    {
        var member = await MemberAsync(companyId, ct);
        var actor = Context(member);
        var records = new List<OnboardingDestination>();
        var ready = 0;
        var pending = 0;
        var failed = 0;
        var unqueued = 0;
        var jobs = (await JobsAsync(companyId, ct)).ToLookup(x => x.CausationId);
        foreach (var doc in await Ready(companyId).AsNoTracking().OrderBy(x => x.Title).ThenBy(x => x.Id).ToListAsync(ct))
        {
            if (!policy.CanAccess(actor, doc) || !await SourceAvailableAsync(doc, actor, ct)) continue;
            ready++;
            if (!jobs.Contains(Key(doc, 0))) unqueued++;
            foreach (var i in BatchStarts(doc))
            {
                var job = LatestJob(jobs, doc, i);
                if (job is null) continue;
                if (job.Status == CompanyOutboxMessageStatus.Failed) failed++;
                else if (job.Status != CompanyOutboxMessageStatus.Dispatched) pending++;
            }
            var chunks = await ActiveChunks(doc).AsNoTracking().OrderBy(x => x.ChunkIndex)
                .Select(x => new { x.Metadata, x.SourceReference }).ToListAsync(ct);
            var passes = DocumentOnboardingMarketingMarkdown.Matches(doc)
                ? new[] { DocumentOnboardingMarketingMarkdown.Annotation }
                : new[] { DocumentOnboardingClassifier.Annotation, DocumentOnboardingClassifier.StrategyAnnotation,
                    DocumentOnboardingKnowledgeSource.Annotation };
            foreach (var chunk in chunks)
            {
                var recordsByPass = passes
                    .Select(key => chunk.Metadata.GetValueOrDefault(key)).OfType<JsonArray>();
                foreach (var item in recordsByPass.SelectMany(items => items))
                {
                    var kind = item!["kind"]!.GetValue<string>();
                    var destination = kind switch
                    {
                        "customer" or "supplier" => "finance",
                        "presentation" or "sales_product" => "sales",
                        "marketing_brief" or "marketing_strategy" or "marketing_segment" or
                            "marketing_objective" or "marketing_plan" or "marketing_campaign" => "marketing",
                        "support_answer" or "support_faq" => "support",
                        _ => "company"
                    };
                    if (section is not null && section != destination) continue;
                    records.Add(new(destination, kind, Guid.Parse(item["id"]!.GetValue<string>()),
                        item["name"]!.GetValue<string>(), doc.Id, doc.Title));
                }
            }
        }
        return new(ready, pending, failed, unqueued, reasoning.IsConfigured,
            [], records.DistinctBy(x => (x.Kind, x.RecordId, x.Name)).ToArray());
    }

    private IQueryable<CompanyKnowledgeDocument> Ready(Guid companyId) => db.CompanyKnowledgeDocuments.Where(x =>
        x.CompanyId == companyId && (x.SourceRef == null || (!x.SourceRef.StartsWith(DocumentOnboardingWriter.SourcePrefix) && !x.SourceRef.StartsWith("guided-onboarding:"))) &&
        x.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Processed &&
        x.IndexingStatus == CompanyKnowledgeDocumentIndexingStatus.Indexed && x.ActiveChunkCount > 0);

    private IQueryable<CompanyKnowledgeChunk> ActiveChunks(CompanyKnowledgeDocument doc) => db.CompanyKnowledgeChunks.Where(x =>
        x.CompanyId == doc.CompanyId && x.DocumentId == doc.Id && x.ChunkSetVersion == doc.CurrentChunkSetVersion && x.IsActive);

    private Task<List<Job>> JobsAsync(Guid companyId, CancellationToken ct, string? correlationId = null) => db.CompanyOutboxMessages.AsNoTracking()
        .Where(x => x.CompanyId == companyId && x.Topic == ClassifyOnboardingDocument.Topic &&
            (correlationId == null || x.CorrelationId == correlationId))
        .Select(x => new Job(x.CausationId, x.Status, x.CreatedUtc, x.CorrelationId)).ToListAsync(ct);

    private Task<Agent?> AdvisorAsync(Guid companyId, CancellationToken ct) => db.Agents.AsNoTracking()
        .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.TemplateId == CompanyOnboardingWorkshopService.FacilitatorTemplateId, ct);

    private async Task<bool> CanProcessAsync(CompanyKnowledgeDocument doc, CompanyKnowledgeAccessContext actor, Agent advisor, CancellationToken ct)
    {
        var agent = actor with { AgentId = advisor.Id, DataScopes = ["knowledge"] };
        return policy.CanAccess(actor, doc) && policy.CanAccess(agent, doc) && await SourceAvailableAsync(doc, agent, ct);
    }

    private async Task<bool> SourceAvailableAsync(CompanyKnowledgeDocument doc, CompanyKnowledgeAccessContext context, CancellationToken ct)
    {
        if (doc.SourceType != CompanyKnowledgeDocumentSourceType.Microsoft365Repository) return true;
        var result = await remote.CheckAsync(doc.CompanyId, doc.Id, context, ct);
        return result.IsAvailable && result.ReasonCode != "local_source";
    }

    private async Task<ResolvedCompanyMembershipContext> MemberAsync(Guid companyId, CancellationToken ct) =>
        await memberships.ResolveAsync(companyId, ct) ?? throw new UnauthorizedAccessException();

    private static CompanyKnowledgeAccessContext Context(ResolvedCompanyMembershipContext member) =>
        new(member.CompanyId, member.MembershipId, member.UserId, member.MembershipRole.ToStorageValue());
    private static bool Manager(CompanyMembershipRole role) => role is CompanyMembershipRole.Owner or CompanyMembershipRole.Admin or CompanyMembershipRole.Manager;
    private static bool Available(Agent advisor) => advisor.Status is AgentStatus.Active or AgentStatus.Restricted;
    private static Job? LatestJob(ILookup<string?, Job> jobs, CompanyKnowledgeDocument doc, int index) =>
        jobs[Key(doc, index)].MaxBy(x => x.CreatedUtc) ?? jobs[V3Key(doc, index)].MaxBy(x => x.CreatedUtc)
            ?? jobs[LegacyKey(doc, index)].MaxBy(x => x.CreatedUtc);

    internal static string AnnotationFor(ClassifyOnboardingDocument job) => job.IncludesDepartmentKnowledge
        ? DocumentOnboardingKnowledgeSource.Annotation
        : job.IncludesMarketingMarkdown ? DocumentOnboardingMarketingMarkdown.Annotation
            : job.IncludesMarketingStrategy ? DocumentOnboardingClassifier.StrategyAnnotation : DocumentOnboardingClassifier.Annotation;

    private bool HasExtractor(CompanyKnowledgeDocument doc) => reasoning.IsConfigured ||
        DocumentOnboardingMarketingMarkdown.Matches(doc) || DocumentOnboardingKnowledgeSource.Matches(doc);
    private static IEnumerable<int> BatchStarts(CompanyKnowledgeDocument doc)
    {
        var step = DocumentOnboardingKnowledgeSource.Matches(doc) ? doc.ActiveChunkCount : BatchSize;
        for (var index = 0; index < doc.ActiveChunkCount; index += step) yield return index;
    }

    private static string Key(CompanyKnowledgeDocument doc, int index) => MakeKey(doc, index,
        DocumentOnboardingMarketingMarkdown.Matches(doc) ? "onboard-v4"
            : DocumentOnboardingKnowledgeSource.Matches(doc) ? "onboard-v5" : "onboard-v3");
    private static string V3Key(CompanyKnowledgeDocument doc, int index) => MakeKey(doc, index, "onboard-v3");
    private static string LegacyKey(CompanyKnowledgeDocument doc, int index) => MakeKey(doc, index, "onboard-v2");
    private static string MakeKey(CompanyKnowledgeDocument doc, int index, string pass) => $"{pass}:{doc.Id:N}:{doc.CurrentChunkSetVersion}:{index}";
    private sealed record Job(string? CausationId, CompanyOutboxMessageStatus Status, DateTime CreatedUtc, string? CorrelationId);
}

