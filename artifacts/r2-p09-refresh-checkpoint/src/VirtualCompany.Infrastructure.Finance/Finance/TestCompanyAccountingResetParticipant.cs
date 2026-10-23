using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Infrastructure.Finance;

public sealed class TestCompanyAccountingResetParticipant(VirtualCompanyDbContext db) : ITestCompanyResetParticipant
{
    public string Key => "accounting-test-organisation";
    public async Task<TestCompanyResetParticipantPreview> PreviewAsync(TestCompanyExecutionEnvelope envelope, CancellationToken ct)
    {
        var bindings = await db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == envelope.CompanyId)
            .Select(x => new { x.ConnectionId, x.Revision, x.BindingFingerprint, x.Revoked }).ToListAsync(ct);
        var exports = await db.AccountingProviderExports.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == envelope.CompanyId)
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.Version, x.Status, x.ProviderExternalId }).ToListAsync(ct);
        var mappings = await db.FinanceExternalReferences.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == envelope.CompanyId)
            .OrderBy(x => x.Id).Select(x => x.Id).ToListAsync(ct);
        var connections = await db.FinanceIntegrationConnections.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == envelope.CompanyId)
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.Status }).ToListAsync(ct);
        var blocked = bindings.Any(x => !x.Revoked) || exports.Count > 0 || mappings.Count > 0 || connections.Count > 0;
        return new(Key, !blocked, TestCompanyAccountingPolicy.Hash(System.Text.Json.JsonSerializer.Serialize(new { bindings, exports, mappings, connections })),
            [], ["accounting binding reviews", "provider exports and approvals", "external mappings and provider history"],
            blocked ? ["Accounting connections or external history require a fresh company/connection. Revoking a binding does not erase or reconcile provider history."] : []);
    }
    public async Task QuiesceAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, CancellationToken ct)
    { if (!(await PreviewAsync(envelope, ct)).Supported) throw TestCompanyAccountingPolicy.Denied("reset_requires_fresh_company"); }
    public Task RestoreAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, string stage, CancellationToken ct) => QuiesceAsync(envelope, resetId, ct);
    public Task RecoverAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, string stage, CancellationToken ct) => QuiesceAsync(envelope, resetId, ct);
}
