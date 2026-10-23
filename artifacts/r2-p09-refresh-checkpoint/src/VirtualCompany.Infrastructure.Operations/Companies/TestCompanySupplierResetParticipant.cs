using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

// Supplier inputs and their provenance are retained across reset. Finance and Mailbox
// own deletion eligibility of received business records; this participant never deletes them.
public sealed class TestCompanySupplierResetParticipant(VirtualCompanyDbContext db) : ITestCompanyResetParticipant
{
    public string Key => "supplier-scenario-history";
    public async Task<TestCompanyResetParticipantPreview> PreviewAsync(TestCompanyExecutionEnvelope envelope, CancellationToken ct)
    {
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == envelope.CompanyId &&
            x.UserId == envelope.ActorUserId && x.Role == VirtualCompany.Domain.Enums.CompanyMembershipRole.Owner &&
            x.Status == VirtualCompany.Domain.Enums.CompanyMembershipStatus.Active, ct)) throw new UnauthorizedAccessException();
        var runs = await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().Include(x => x.Steps).ThenInclude(x => x.Records)
            .Where(x => x.CompanyId == envelope.CompanyId && x.ExecutionGeneration == envelope.Generation && x.Kind == TestCompanySupplierBillService.Kind).ToListAsync(ct);
        var blockers = new List<string>();
        if (runs.SelectMany(x => x.Steps).Any(x => x.Status == "ambiguous" || x.WaitingCondition == "submission_reconciliation"))
            blockers.Add("supplier_submission_reconciliation_required");
        if (runs.SelectMany(x => x.Steps).Any(x => x.ExternalMessageId is null && x.Key != "observation" && x.Status != "failed"))
            blockers.Add("supplier_dispatch_pending");
        if (runs.SelectMany(x => x.Steps).SelectMany(x => x.Records).Any(x => x.RecordType is "detected_bill" or "finance_bill" or "original_finance_bill"))
            blockers.Add("supplier_finance_dependency_requires_owning_reset_support");
        var preserved = runs.OrderBy(x => x.Id).SelectMany(x => new[] { $"test_company_run:{x.Id}:{x.Status}" }
            .Concat(x.Steps.OrderBy(s => s.Order).Select(s => $"supplier_step:{x.Id}:{s.Key}:{s.Status}:{s.ExternalMessageId}"))
            .Concat(x.Steps.SelectMany(s => s.Records).OrderBy(r => r.RecordId).Select(r => $"{r.RecordType}:{r.RecordId}"))).ToArray();
        return new(Key, blockers.Count == 0, TestCompanyPopulationTemplateV1.Hash(string.Join('|', preserved)), [], preserved, blockers);
    }
    public async Task QuiesceAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, CancellationToken ct)
    {
        var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == envelope.CompanyId, ct);
        if (resetId == Guid.Empty || profile.ExecutionGeneration != envelope.Generation || profile.ExecutionLifecycle != "fenced")
            throw new TestCompanyException("test_company_reset_boundary_required", "Supplier preservation requires the owning reset's current fenced generation.");
        var preview = await PreviewAsync(envelope, ct);
        if (!preview.Supported) throw new TestCompanyException("test_company_supplier_reset_blocked", string.Join(", ", preview.Blockers));
    }
    public async Task RestoreAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, string stage, CancellationToken ct)
    {
        if (stage != "preserve-supplier-history") throw new TestCompanyException("test_company_reset_stage_unsupported", "Supplier history supports only its explicit preservation stage.");
        await QuiesceAsync(envelope, resetId, ct);
    }
    public Task RecoverAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, string stage, CancellationToken ct) => RestoreAsync(envelope, resetId, stage, ct);
}
