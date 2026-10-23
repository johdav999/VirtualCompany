using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Documents;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyPopulationService(VirtualCompanyDbContext db, ICurrentUserCompanyService users,
    ITestCompanyFixtureService fixtures, ICompanyOutboxEnqueuer outbox, ICompanyDocumentStorage storage,
    IAuditEventWriter audit, ITestCompanyPolicyService policies, ITestCompanyExecutionBoundary execution, ITestCompanyTemplateRegistry templates) : ITestCompanyPopulationService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] BaselineSteps = ["finance_setup", "master_data", "product_catalog", "history"];

    public async Task<TestCompanyRunDto> PopulateAsync(Guid companyId, PopulateTestCompanyRequest request, CancellationToken ct)
    {
        var executionActor = await OwnerAsync(companyId, ct);
        request = templates.Normalize(request);
        var generation = TestCompanyExecutionContext.Current?.CompanyId == companyId ? TestCompanyExecutionContext.Current.Generation : await CurrentGenerationAsync(companyId, ct);
        return await execution.ExecuteAsync(new(companyId, generation, executionActor, "population-command:" + request.IdempotencyKey), "generation", ct => PopulateAsyncCoreAsync(companyId, request, ct), ct);
    }

    private async Task<TestCompanyRunDto> PopulateAsyncCoreAsync(Guid companyId, PopulateTestCompanyRequest request, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        var p = templates.Normalize(request);
        var definition = templates.Resolve(p.TemplateVersion);
        var generation = TestCompanyExecutionContext.Current!.Generation;
        var json = JsonSerializer.Serialize(p, Json); var fingerprint = TestCompanyPopulationTemplateV1.Hash(json);
        var runId = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await LockAsync(companyId, ct); await RequireOwnerAsync(companyId, actor, ct);
            var existing = await Runs(companyId).SingleOrDefaultAsync(x => x.ExecutionGeneration == generation && x.IdempotencyKey == p.IdempotencyKey, ct);
            if (existing is not null)
            {
                if (existing.RequestFingerprint != fingerprint) throw Conflict("This key already describes different population parameters. Use the original request.");
                RequireDefinition(existing);
                return existing.Id;
            }
            var previous = await Runs(companyId).Where(x => x.Kind == "population" && x.ExecutionGeneration == generation).OrderByDescending(x => x.CreatedUtc).ToListAsync(ct);
            if (previous.Count == 0)
            {
                if (p.AdditionalPopulation) throw Conflict("Complete an initial population before requesting additional history.");
                await fixtures.ValidateBaselineAsync(companyId, ct);
            }
            else
            {
                if (!p.AdditionalPopulation || previous.Any(x => x.Status != "completed"))
                    throw Conflict("Population already exists. Inspect its run, or explicitly request additional history after all runs complete.");
                var baselineRun = previous.Single(x => x.IsBaseline);
                RequireDefinition(baselineRun);
                var baseline = Parameters(baselineRun);
                if (p.Seed != baseline.Seed || p.Size != baseline.Size || p.TemplateVersion != baseline.TemplateVersion ||
                    p.StartDate <= previous.Max(x => Parameters(x).EndDate))
                    throw Conflict("Additional history must keep the baseline template, seed and size, and start after every previous history window.");
            }
            var currency = (await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == companyId, ct)).Currency?.ToUpperInvariant();
            if (currency is null || currency.Length != 3 || currency.Any(x => x < 'A' || x > 'Z'))
                throw new TestCompanyException(TestCompanyPopulationReasonCodes.Invalid, "Configure a three-letter company currency before population.");
            if (previous.Any(x => x.Currency != currency)) throw Conflict("Company currency differs from its population baseline. Restore the baseline currency before adding history.");
            if (p.AdditionalPopulation) await fixtures.ValidateAdditionalAsync(companyId, p, currency, ct);
            var run = new TestCompanyRun(Guid.NewGuid(), companyId, "population", p.TemplateVersion, p.IdempotencyKey,
                fingerprint, json, actor, previous.Count == 0, currency);
            run.PinDefinition(definition.Identity.DefinitionHash);
            var keys = run.IsBaseline ? BaselineSteps : ["history"];
            for (var i = 0; i < keys.Length; i++) run.Steps.Add(new(companyId, run.Id, keys[i], i));
            run.BindGeneration(TestCompanyExecutionContext.Current?.CompanyId == run.CompanyId ? TestCompanyExecutionContext.Current.Generation : 0); db.TestCompanyRuns.Add(run); Enqueue(run, keys[0]);
            await AuditAsync(run, "company.test_population_requested", "Queued historical fixture preparation.", ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return run.Id;
        });
        return (await GetAsync(companyId, runId, ct))!;
    }

    public async Task<IReadOnlyList<TestCompanyRunDto>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var runs = await Runs(companyId).Where(x => x.Kind == "population").AsNoTracking().Include(x => x.Steps).ThenInclude(x => x.Records)
            .OrderByDescending(x => x.CreatedUtc).Take(50).ToListAsync(ct);
        return await MapAsync(runs, ct);
    }
    public async Task<TestCompanyRunDto?> GetAsync(Guid companyId, Guid runId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var run = await Runs(companyId).Where(x => x.Kind == "population").AsNoTracking().Include(x => x.Steps).ThenInclude(x => x.Records).SingleOrDefaultAsync(x => x.Id == runId, ct);
        return run is null ? null : (await MapAsync([run], ct))[0];
    }

    // Each invocation comes from the existing durable outbox. A separate scope keeps the
    // processor's claim/execution tracking separate from rollback and transient retries.
    internal async Task ExecuteAsync(TestCompanyPopulationRequestedMessage message, CancellationToken ct)
    {
        await execution.ExecuteAsync(new(message.CompanyId, message.ExecutionGeneration, Guid.Empty, "population:" + message.RunId + ":" + message.StepKey), "generation", ct => ExecuteAsyncCoreAsync(message, ct), ct);
    }

    private async Task ExecuteAsyncCoreAsync(TestCompanyPopulationRequestedMessage message, CancellationToken ct)
    {
        var reserved = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await LockAsync(message.CompanyId, ct);
            var run = await LoadJobAsync(message, ct); var step = run.Steps.Single(x => x.Key == message.StepKey);
            if (step.Status == "completed") return 0;
            if (step.Attempts >= 5 * (step.RecoveryCount + 1) || step.Status == "failed")
            {
                step.Fail("test_company_population_attempts_exhausted", "Population exhausted its safe attempt limit. Preserve the run for inspection; create a fresh company if replacement is required.", true);
                run.SetStatus("failed"); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return 2;
            }
            step.Start(); run.SetStatus("running"); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return 1;
        });
        if (reserved == 0) return;
        if (reserved == 2) throw new TestCompanyException(TestCompanyPopulationReasonCodes.Baseline, "Population step exhausted its safe attempt limit. Inspect the failed run.");
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await LockAsync(message.CompanyId, ct);
                var run = await LoadJobAsync(message, ct); var step = run.Steps.Single(x => x.Key == message.StepKey);
                if (step.Status == "completed") return;
                var p = Parameters(run);
                var company = await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == message.CompanyId, ct);
                if (!StringComparer.OrdinalIgnoreCase.Equals(company.Currency, run.Currency))
                    throw Conflict("Company currency changed after population was queued. Preserve this partial run for inspection and create a fresh test company.");
                var records = step.Key == "product_catalog" ? await WriteCatalogAsync(run, p, run.Currency, ct) :
                    await fixtures.ApplyAsync(run.CompanyId, run.ActorUserId, p, run.Currency, step.Key, ct);
                foreach (var record in records) step.Records.Add(new(run.CompanyId, run.Id, step.Key, record.RecordType, record.RecordId, record.Purpose));
                step.Complete();
                var next = run.Steps.OrderBy(x => x.Order).FirstOrDefault(x => x.Status != "completed");
                if (next is null) run.SetStatus("completed"); else Enqueue(run, next.Key);
                await AuditAsync(run, "company.test_population_step_completed", "Prepared historical fixtures: " + step.Key, ct);
                await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only bounded, non-secret diagnostics are persisted. Uncommitted business rows
            // are rolled back; the same outbox instruction can safely retry this step.
            db.ChangeTracker.Clear();
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct); await LockAsync(message.CompanyId, ct);
                var run = await Runs(message.CompanyId).Include(x => x.Steps).SingleAsync(x => x.Id == message.RunId, ct);
                var step = run.Steps.Single(x => x.Key == message.StepKey);
                if (step.Status != "completed")
                {
                    var permanent = ex is TestCompanyException or UnauthorizedAccessException or ArgumentException || step.Attempts >= 5 * (step.RecoveryCount + 1);
                    step.Fail(ex is TestCompanyException te ? te.Code : "test_company_population_step_failed",
                        ex is TestCompanyException known ? known.Message : "Fixture preparation failed. Inspect server diagnostics and the owning outbox attempt; committed previous steps are preserved.", permanent);
                    run.SetStatus(step.Status);
                    await db.SaveChangesAsync(ct);
                }
                await tx.CommitAsync(ct);
            });
            throw;
        }
    }

    private async Task<TestCompanyRun> LoadJobAsync(TestCompanyPopulationRequestedMessage m, CancellationToken ct)
    {
        var run = await Runs(m.CompanyId).Include(x => x.Steps).ThenInclude(x => x.Records).SingleOrDefaultAsync(x => x.Id == m.RunId, ct)
            ?? throw new TestCompanyException(TestCompanyPopulationReasonCodes.Invalid, "Population run does not belong to this company.");
        if (run.ExecutionGeneration != m.ExecutionGeneration) throw new TestCompanyException("test_company_stale_generation", "The persisted run belongs to another generation.");
        await RequireOwnerAsync(m.CompanyId, run.ActorUserId, ct);
        var step = run.Steps.SingleOrDefault(x => x.Key == m.StepKey);
        if (run.Kind != "population" || step is null ||
            run.Steps.Any(x => x.Order < step.Order && x.Status != "completed"))
            throw new TestCompanyException(TestCompanyPopulationReasonCodes.Invalid, "Population step is unavailable or its predecessor has not completed.");
        RequireDefinition(run);
        return run;
    }
    public async Task<TestCompanyRunDto> ResumeAsync(Guid companyId, Guid runId, CancellationToken ct)
    {
        var executionActor = await OwnerAsync(companyId, ct);
        var run = await Runs(companyId).AsNoTracking().SingleOrDefaultAsync(x => x.Id == runId && x.Kind == "population", ct)
            ?? throw Conflict("Population was not found in this company.");
        RequireDefinition(run);
        return await execution.ExecuteAsync(new(companyId, run.ExecutionGeneration, executionActor, "population-resume:" + runId), "generation", ct => ResumeAsyncCoreAsync(companyId, runId, ct), ct);
    }

    private async Task<TestCompanyRunDto> ResumeAsyncCoreAsync(Guid companyId, Guid runId, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () => {
            db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await LockAsync(companyId, ct); await RequireOwnerAsync(companyId, actor, ct);
            var r = await Runs(companyId).Include(x => x.Steps).SingleOrDefaultAsync(x => x.Id == runId && x.Kind == "population", ct)
                ?? throw Conflict("Population was not found in this company.");
            await RequireOwnerAsync(companyId, r.ActorUserId, ct);
            var s = r.Steps.OrderBy(x => x.Order).FirstOrDefault(x => x.Status != "completed");
            if (s is null) { await tx.CommitAsync(ct); return; }
            var prefix = $"population:{r.Id:N}:{s.Key}";
            var job = await db.CompanyOutboxMessages.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && (x.IdempotencyKey == prefix || x.IdempotencyKey!.StartsWith(prefix + ":resume:"))).OrderByDescending(x => x.CreatedUtc).FirstOrDefaultAsync(ct);
            if (s.Status != "failed" && job?.Status != CompanyOutboxMessageStatus.Failed) { await tx.CommitAsync(ct); return; }
            if (s.RecoveryCount >= 3) throw Conflict("This population exhausted three owner-authorised recovery batches. Preserve its records and inspect the remaining blocker.");
            s.AuthorizeRecovery(); r.SetStatus("queued");
            outbox.Enqueue(companyId, CompanyOutboxTopics.TestCompanyPopulationRequested, new TestCompanyPopulationRequestedMessage(companyId,r.Id,s.Key) { ExecutionGeneration = r.ExecutionGeneration },r.CorrelationId,idempotencyKey:prefix+":resume:"+s.RecoveryCount);
            await AuditAsync(r,"company.test_population_recovery_requested","Owner authorised another bounded recovery batch; completed steps and cumulative attempts are preserved.",ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        });
        return (await GetAsync(companyId,runId,ct))!;
    }

    private async Task<IReadOnlyList<TestCompanyRunRecordDto>> WriteCatalogAsync(TestCompanyRun run, PopulateTestCompanyRequest p, string currency, CancellationToken ct)
    {
        var definition = templates.Resolve(p.TemplateVersion);
        var text = new StringBuilder("# " + definition.CatalogHeading + "\n\nHistorical fixture setup; no statutory or delivery acceptance is asserted.\n\n| Product | Unit price | Currency |\n|---|---:|---|\n");
        for (var i = 0; i < definition.Counts(p.Size).Products; i++)
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"| {definition.ProductPrefix} {i + 1:00} | {definition.Price(p.Seed, "product:" + i):0.00} | {currency} |\n");
        var bytes = Encoding.UTF8.GetBytes(text.ToString()); var id = definition.Id(run.CompanyId, run.ExecutionGeneration, "product-catalog");
        var key = $"companies/{run.CompanyId:N}/knowledge/{id:N}/fictional-product-catalog.md";
        await using var content = new MemoryStream(bytes, false);
        var stored = await storage.WriteAsync(new(run.CompanyId, id, key, "fictional-product-catalog.md", "text/markdown", content), ct);
        var access = new CompanyKnowledgeDocumentAccessScope(run.CompanyId, CompanyKnowledgeDocumentAccessScope.CompanyVisibility,
            new Dictionary<string, JsonNode?> { ["data_scopes"] = new JsonArray("knowledge", "operations", "sales", "finance") });
        db.CompanyKnowledgeDocuments.Add(new CompanyKnowledgeDocument(id, run.CompanyId, "Fictional product and service catalog",
            CompanyKnowledgeDocumentType.Reference, stored.StorageKey, stored.StorageUrl, "fictional-product-catalog.md", "text/markdown", ".md", bytes.Length,
            new Dictionary<string, JsonNode?> { ["purpose"] = "historical_fixture", ["templateVersion"] = run.TemplateVersion, ["definitionHash"] = run.DefinitionHash, ["executionGeneration"] = run.ExecutionGeneration, ["runId"] = run.Id.ToString("D"), ["contentHash"] = TestCompanyPopulationTemplateV1.Hash(text.ToString()) }, access, "test-company-population:" + run.Id));
        return [new("company_knowledge_document", id, "fixture_product_catalog")];
    }

    private async Task<Guid> OwnerAsync(Guid companyId, CancellationToken ct)
    {
        var user = await users.GetCurrentUserAsync(ct) ?? throw new UnauthorizedAccessException("An authenticated owner is required.");
        await RequireOwnerAsync(companyId, user.Id, ct); return user.Id;
    }
    private async Task RequireOwnerAsync(Guid companyId, Guid actorId, CancellationToken ct)
    {
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.UserId == actorId && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct))
            throw new UnauthorizedAccessException("Active owner membership is required for test company population.");
        if (!await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.IsTestCompany && !x.IsDemoTenant, ct) ||
            !await db.TestCompanyProfiles.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct))
            throw new TestCompanyException(TestCompanyPopulationReasonCodes.Invalid, "Population requires a persistent test company profile.");
    }
    private IQueryable<TestCompanyRun> Runs(Guid companyId) => db.TestCompanyRuns.IgnoreQueryFilters().Where(x => x.CompanyId == companyId);
    private static PopulateTestCompanyRequest Parameters(TestCompanyRun run) => JsonSerializer.Deserialize<PopulateTestCompanyRequest>(run.ParametersJson, Json)!;
    private void Enqueue(TestCompanyRun run, string key) => outbox.Enqueue(run.CompanyId, CompanyOutboxTopics.TestCompanyPopulationRequested,
        new TestCompanyPopulationRequestedMessage(run.CompanyId, run.Id, key) { ExecutionGeneration = run.ExecutionGeneration }, run.CorrelationId, idempotencyKey: $"population:{run.Id:N}:{key}");
    private Task AuditAsync(TestCompanyRun run, string type, string description, CancellationToken ct) => audit.WriteAsync(new(run.CompanyId,
        AuditActorTypes.User, run.ActorUserId, type, AuditTargetTypes.Company, run.CompanyId.ToString("D"), AuditEventOutcomes.Succeeded,
        description, ["historical_fixture"], new Dictionary<string, string?> { ["runId"] = run.Id.ToString("D"), ["templateVersion"] = run.TemplateVersion,
            ["definitionHash"] = run.DefinitionHash, ["executionGeneration"] = run.ExecutionGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture) }), ct);
    private Task<long> CurrentGenerationAsync(Guid companyId, CancellationToken ct) => db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId).Select(x => x.ExecutionGeneration).SingleAsync(ct);
    private void RequireDefinition(TestCompanyRun run)
    {
        var definition = templates.Resolve(run.TemplateVersion);
        if (run.DefinitionHash != definition.Identity.DefinitionHash)
            throw Conflict("The pinned template definition does not match its executor. Preserve the run and restore the matching version.");
    }
    private static TestCompanyException Conflict(string message) => new(TestCompanyPopulationReasonCodes.Conflict, message);
    private async Task LockAsync(Guid companyId, CancellationToken ct)
    {
        if (!db.Database.IsSqlServer()) return;
        var resource = $"test-company-population:{companyId:D}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
            IF @result < 0 THROW 51000, 'Test company population is busy. Retry the original request.', 1;
            """, ct);
    }
    private async Task<IReadOnlyList<TestCompanyRunDto>> MapAsync(IReadOnlyList<TestCompanyRun> runs, CancellationToken ct)
    {
        if (runs.Count == 0) return [];
        var companyId = runs[0].CompanyId;
        var resets = await db.TestCompanyResetOperations.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.CompletedStages >= 2).ToListAsync(ct);
        var correlations = runs.Select(x => x.CorrelationId).ToArray();
        var jobs = await db.CompanyOutboxMessages.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.Topic == CompanyOutboxTopics.TestCompanyPopulationRequested && correlations.Contains(x.CorrelationId!)).ToListAsync(ct);
        var requirements = (await fixtures.GetSetupRequirementsAsync(companyId, ct)).ToList();
        var policy = await policies.GetAsync(companyId, ct);
        if (!policy.EmailReady) requirements.Add(policy.Explanation);
        return runs.Select(r =>
        {
            var steps = r.Steps.OrderBy(x => x.Order).Select(s =>
            {
                var prefix = $"population:{r.Id:N}:{s.Key}";
                var job = jobs.Where(j => j.IdempotencyKey == prefix || j.IdempotencyKey?.StartsWith(prefix + ":resume:", StringComparison.Ordinal) == true).OrderByDescending(j => j.CreatedUtc).FirstOrDefault();
                var failed = s.Status != "completed" && job?.Status == CompanyOutboxMessageStatus.Failed;
                return new TestCompanyRunStepDto(s.Key, s.Order, failed ? "failed" : s.Status, s.Attempts, s.StartedUtc, s.CompletedUtc,
                    failed ? s.FailureCode ?? "test_company_population_dispatch_failed" : s.FailureCode,
                    failed ? s.FailureMessage ?? "The durable instruction failed before fixture preparation. Inspect its outbox diagnostics." : s.FailureMessage,
                    failed ? "operator_review" : s.WaitingCondition, s.Records.OrderBy(x => x.RecordType).ThenBy(x => x.RecordId).Select(x =>
                    {
                        var reset = resets.SingleOrDefault(reset => reset.SourceGeneration == r.ExecutionGeneration &&
                            (x.RecordType != "company_knowledge_document" || reset.CompletedStages >= 3));
                        return new TestCompanyRunRecordDto(x.RecordType, x.RecordId, x.Purpose) { Available = reset is null, RetiredByResetId = reset?.Id };
                    }).ToArray());
            }).ToArray();
            return new TestCompanyRunDto(r.Id, r.CompanyId, r.Kind, r.TemplateVersion, r.Currency, Parameters(r), r.ActorUserId, r.CorrelationId,
                steps.Any(x => x.Status == "failed") ? "failed" : r.Status, r.CreatedUtc, r.CompletedUtc,
                requirements, steps) { DefinitionHash = r.DefinitionHash, ExecutionGeneration = r.ExecutionGeneration };
        }).ToArray();
    }
}

public sealed class TestCompanyPopulationDispatcher(IServiceScopeFactory scopes) : ITestCompanyPopulationDispatcher
{
    public async Task ProcessAsync(TestCompanyPopulationRequestedMessage message, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<TestCompanyPopulationService>().ExecuteAsync(message, ct);
    }
}
