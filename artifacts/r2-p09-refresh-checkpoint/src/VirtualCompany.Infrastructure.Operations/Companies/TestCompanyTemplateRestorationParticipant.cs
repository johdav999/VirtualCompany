using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

// Restores through ordinary population only. Deletion, complete dependency eligibility,
// generation advancement and release of the old fence are exclusively P08 responsibilities.
public sealed class TestCompanyTemplateRestorationParticipant(VirtualCompanyDbContext db,
    ICurrentUserCompanyService users, ITestCompanyPopulationService population,
    ITestCompanyPopulationDispatcher dispatcher, ITestCompanyTemplateRegistry templates,
    ITestCompanyExecutionBoundary execution) : ITestCompanyResetParticipant
{
    public string Key => TestCompanyTemplateRestorationStages.Participant;

    public async Task<TestCompanyResetParticipantPreview> PreviewAsync(TestCompanyExecutionEnvelope envelope, CancellationToken ct)
    {
        await RequireActorAsync(envelope, ct);
        var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == envelope.CompanyId, ct);
        var rows = await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().Include(x => x.Steps).ThenInclude(x => x.Records).Where(x => x.CompanyId == envelope.CompanyId &&
            x.ExecutionGeneration == envelope.Generation && x.Kind == "population").ToListAsync(ct);
        var baseline = rows.SingleOrDefault(x => x.IsBaseline);
        var blockers = new List<string>();
        if (profile.ExecutionGeneration != envelope.Generation) blockers.Add("test_company_stale_generation");
        if (baseline is null || rows.Any(x => x.Status != "completed")) blockers.Add("template_population_incomplete");
        if (baseline is not null && templates.Resolve(baseline.TemplateVersion).Identity.DefinitionHash != baseline.DefinitionHash)
            blockers.Add("template_definition_mismatch");
        var records = rows.SelectMany(x => x.Steps).SelectMany(x => x.Records)
            .Select(x => x.RecordType + ":" + x.RecordId.ToString("D")).Order(StringComparer.Ordinal).ToArray();
        var fingerprint = TestCompanyPopulationTemplateV1.Hash($"{envelope.CompanyId:D}:{envelope.Generation}:{baseline?.Id}:{baseline?.DefinitionHash}:" +
            string.Join("|", rows.OrderBy(x => x.Id).Select(x => x.Id + ":" + x.Status + ":" + x.RequestFingerprint)) + string.Join("|", records));
        return new(Key, blockers.Count == 0, fingerprint, records,
            ["Population/fresh runs, step provenance and audit; deletion eligibility for Finance/mailbox/provider records belongs to their owning participants."], blockers);
    }

    public async Task QuiesceAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, CancellationToken ct)
    {
        await RequireActorAsync(envelope, ct);
        var reset = await ResetAsync(envelope.CompanyId, resetId, ct);
        var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == envelope.CompanyId, ct);
        if (reset.ActorUserId != envelope.ActorUserId || profile.ExecutionGeneration != envelope.Generation || profile.ExecutionLifecycle != "fenced")
            throw Denied("The reset coordinator must fence this owned generation before quiescence.");
        var preview = await PreviewAsync(envelope, ct);
        if (!preview.Supported) throw Denied(string.Join(", ", preview.Blockers));
    }

    public Task RecoverAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, string stage, CancellationToken ct) => RestoreAsync(envelope, resetId, stage, ct);

    public async Task RestoreAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, string stage, CancellationToken ct)
    {
        if (stage != TestCompanyTemplateRestorationStages.Restore) throw Denied("Unknown template restoration stage.");
        await RequireActorAsync(envelope, ct);
        await execution.ExecuteAsync(envelope, "generation", async token =>
        {
            var reset = await ResetAsync(envelope.CompanyId, resetId, token);
            var reference = reset.Steps.SingleOrDefault(x => x.Key == stage)?.Records.SingleOrDefault(x => x.RecordType == "population_run");
            if (envelope.Generation <= 0 || reset.ActorUserId != envelope.ActorUserId || reset.ExecutionGeneration != envelope.Generation ||
                reset.Status is not ("running" or "waiting") || reference is null ||
                !reset.Steps.Any(x => x.Key == TestCompanyTemplateRestorationStages.Eligibility && x.Status == "completed") ||
                !reset.Steps.Any(x => x.Key == TestCompanyTemplateRestorationStages.RemovedManagedData && x.Status == "completed"))
                throw Denied("A current coordinator reset with completed eligibility and managed-data removal is required.");
            var baseline = await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == envelope.CompanyId &&
                x.Id == reference.RecordId && x.Kind == "population" && x.IsBaseline && x.Status == "completed" &&
                x.ExecutionGeneration == envelope.Generation - 1, token) ?? throw Denied("The retained prior-generation baseline is unavailable.");
            if (reset.TemplateVersion != baseline.TemplateVersion || reset.DefinitionHash != baseline.DefinitionHash ||
                templates.Resolve(baseline.TemplateVersion).Identity.DefinitionHash != baseline.DefinitionHash)
                throw Denied("The authorised baseline definition does not match this reset.");
            var request = JsonSerializer.Deserialize<PopulateTestCompanyRequest>(baseline.ParametersJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!
                with { IdempotencyKey = "reset-populate:" + resetId.ToString("N"), AdditionalPopulation = false };
            var run = await population.PopulateAsync(envelope.CompanyId, request, token);
            foreach (var step in run.Steps.OrderBy(x => x.Order))
                await dispatcher.ProcessAsync(new(envelope.CompanyId, run.Id, step.Key) { ExecutionGeneration = envelope.Generation }, token);
        }, ct);
    }

    private async Task RequireActorAsync(TestCompanyExecutionEnvelope envelope, CancellationToken ct)
    {
        var user = await users.GetCurrentUserAsync(ct) ?? throw new UnauthorizedAccessException();
        if (user.Id != envelope.ActorUserId) throw new UnauthorizedAccessException("The reset must belong to the authenticated owner.");
        // Reuse population's authoritative owner/test-company validation; this query never seeds.
        await population.ListAsync(envelope.CompanyId, ct);
    }
    private async Task<TestCompanyRun> ResetAsync(Guid company, Guid resetId, CancellationToken ct) =>
        await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().Include(x => x.Steps).ThenInclude(x => x.Records)
            .SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == resetId && x.Kind == "reset", ct)
        ?? throw Denied("An owning persisted reset is required; template restoration cannot delete or independently reset a company.");
    private static TestCompanyException Denied(string message) => new(TestCompanyPopulationReasonCodes.Conflict, message);
}
