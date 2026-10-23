using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class TestCompanyCustomerScenarioResetParticipant(VirtualCompanyDbContext db) : ITestCompanyResetParticipant
{
    public string Key => "finance.customer-receipts";
    public async Task<TestCompanyResetParticipantPreview> PreviewAsync(TestCompanyExecutionEnvelope e, CancellationToken ct)
    {
        var rows = await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().Include(x => x.Steps).ThenInclude(x => x.Records)
            .Where(x => x.CompanyId == e.CompanyId && x.ExecutionGeneration == e.Generation && x.Kind == TestCompanyCustomerScenarioService.Kind).OrderBy(x => x.Id).ToListAsync(ct);
        var records = rows.SelectMany(x => x.Steps).SelectMany(x => x.Records).Select(x => x.RecordType + ":" + x.RecordId).Distinct().Order().ToArray();
        var blockers = records.Length == 0 ? Array.Empty<string>() : new[] { "customer_receipts_issued_or_reconciliation_dependencies_require_fresh_company" };
        return new(Key, blockers.Length == 0, TestCompanyPopulationTemplateV1.Hash(string.Join('\n', rows.Select(x => x.Id + ":" + x.Status)) + string.Join('\n', records)),
            [], ["Native issued invoices, receipt inputs, payment allocations, journal entries, reminder drafts and audit are preserved.", .. records], blockers);
    }
    public async Task QuiesceAsync(TestCompanyExecutionEnvelope e, Guid resetId, CancellationToken ct)
    {
        var preview = await PreviewAsync(e, ct);
        if (!preview.Supported) throw new TestCompanyException("customer_receipt_reset_blocked", "Issued or reconciled customer dependencies cannot be erased. Create a fresh test company.");
    }
    public Task RestoreAsync(TestCompanyExecutionEnvelope e, Guid id, string stage, CancellationToken ct) => QuiesceAsync(e, id, ct);
    public Task RecoverAsync(TestCompanyExecutionEnvelope e, Guid id, string stage, CancellationToken ct) => QuiesceAsync(e, id, ct);
}
