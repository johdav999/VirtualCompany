using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Finance;
namespace VirtualCompany.Infrastructure.Finance;

public sealed class TestCompanyAccountingService(VirtualCompanyDbContext db, ICurrentUserCompanyService users,
    TestCompanyAccountingPolicy policy, ITestCompanyExecutionBoundary execution, IAccountingProviderExportService exports,
    ICompanyOutboxEnqueuer outbox, IAuditEventWriter audit, TimeProvider clock) : ITestCompanyAccountingService
{
    private async Task<(Guid Actor, long Generation)> OwnerAsync(Guid companyId, CancellationToken ct)
    {
        var user = await users.GetCurrentUserAsync(ct) ?? throw new UnauthorizedAccessException();
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.UserId == user.Id &&
            x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct)) throw new UnauthorizedAccessException();
        var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        if (profile is null || !await db.Companies.AsNoTracking().AnyAsync(x => x.Id == companyId && x.IsTestCompany && !x.IsDemoTenant, ct))
            throw TestCompanyAccountingPolicy.Denied("test_company_required");
        return (user.Id, profile.ExecutionGeneration);
    }
    public async Task<TestCompanyAccountingSetupDto> GetAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var b = await db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        var code = "test_company_accounting_test_environment_unavailable";
        var ready = false;
        if (b is not null)
        {
            try { await policy.CurrentAsync(companyId, ct, checkExecution: false); ready = true; code = "verified_test_organisation"; }
            catch (TestCompanyException ex) { code = ex.Code; }
        }
        var connections = await db.FortnoxConnections.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId).Select(x => x.Id).ToListAsync(ct);
        var available = policy.EndpointReady && connections.Any(x => policy.Approved(companyId, x) is not null);
        return new([new("fortnox", "dedicated_test_organisation", available, ready ? code : available ? "owner_binding_required" : code,
            "Fortnox requires a developer-portal test database approved by the environment operator, companyinformation/bookkeeping scopes, an owner-reviewed connection and normal journal export approval. Other accounting providers have no installed adapter.",
            available ? ["export_committed_voucher"] : [])], b is null ? null : Dto(b, ready, code));
    }
    public async Task<TestCompanyAccountingBindingDto> BindAsync(Guid companyId, BindTestCompanyAccountingRequest request, CancellationToken ct)
    {
        var owner = await OwnerAsync(companyId, ct);
        if (request.Provider != "fortnox" || request.ExpectedRevision < 0) throw TestCompanyAccountingPolicy.Denied("provider_unavailable");
        return await execution.ExecuteAsync(new(companyId, owner.Generation, owner.Actor, $"accounting-bind:{request.ExpectedRevision}"), "generation", async token =>
        {
            var initialRevision = await db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId).Select(x => (long?)x.Revision).SingleOrDefaultAsync(token) ?? 0;
            if (initialRevision != request.ExpectedRevision) throw TestCompanyAccountingPolicy.Denied("revision_conflict");
            var approved = policy.Approved(companyId, request.ConnectionId) ?? throw TestCompanyAccountingPolicy.Denied("test_environment_unavailable");
            var credentials = await policy.CredentialsAsync(companyId, request.ConnectionId, token, requireProjection: false);
            await policy.VerifyMetadataAsync(companyId, request.ConnectionId, credentials.Token, token);
            await OwnerAsync(companyId, token);
            var currentCredentials = await policy.CredentialsAsync(companyId, request.ConnectionId, token, requireProjection: false);
            if (currentCredentials.Fingerprint != credentials.Fingerprint || policy.Approved(companyId, request.ConnectionId) is not { } current ||
                current.DatabaseNumber != approved.DatabaseNumber || current.OrganisationNumber != approved.OrganisationNumber || current.EvidenceReference != approved.EvidenceReference)
                throw TestCompanyAccountingPolicy.Denied("binding_changed");
            var projection = await db.FinanceIntegrationConnections.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == request.ConnectionId, token);
            if (projection is null)
                db.FinanceIntegrationConnections.Add(new FinanceIntegrationConnection(request.ConnectionId, companyId, "fortnox",
                    FinanceIntegrationConnectionStatuses.Connected, credentials.Connection.ConnectedByUserId, credentials.Connection.CreatedUtc));
            else if (projection.ProviderKey != "fortnox" || projection.Status != FinanceIntegrationConnectionStatuses.Connected)
                throw TestCompanyAccountingPolicy.Denied("normal_connection_setup_required");
            var b = await db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId, token);
            if ((b?.Revision ?? 0) != request.ExpectedRevision) throw TestCompanyAccountingPolicy.Denied("revision_conflict");
            if (b is null) { b = new(companyId); db.Add(b); }
            var fingerprint = TestCompanyAccountingPolicy.Hash($"{companyId:N}|{request.ConnectionId:N}|{owner.Generation}|{credentials.Fingerprint}|{approved.DatabaseNumber}|{approved.OrganisationNumber}|{approved.EvidenceReference}|{request.ExpectedRevision + 1}");
            b.Bind(request.ConnectionId, approved.DatabaseNumber, approved.OrganisationNumber, TestCompanyAccountingPolicy.Endpoint,
                credentials.Fingerprint, fingerprint, approved.EvidenceReference, owner.Generation, owner.Actor, clock.GetUtcNow().UtcDateTime);
            await AuditAsync(companyId, owner.Actor, "bound", token);
            await SaveAsync(token);
            return Dto(b, true, "verified_test_organisation");
        }, ct);
    }
    public async Task RevokeAsync(Guid companyId, RevokeTestCompanyAccountingRequest request, CancellationToken ct)
    {
        var owner = await OwnerAsync(companyId, ct);
        // Revocation remains available even while generation execution is fenced.
        var b = await db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        if (b is null || b.Revision != request.ExpectedRevision) throw TestCompanyAccountingPolicy.Denied("revision_conflict");
        b.Revoke(); await AuditAsync(companyId, owner.Actor, "revoked", ct); await SaveAsync(ct);
    }
    public async Task<TestCompanyAccountingOperationDto> QueueAsync(Guid companyId, QueueTestCompanyAccountingExportRequest request, CancellationToken ct)
    {
        var owner = await OwnerAsync(companyId, ct);
        return await execution.ExecuteAsync(new(companyId, owner.Generation, owner.Actor, $"accounting-export:{request.LedgerEntryId:N}"), "generation", async token =>
        {
            var b = await policy.CurrentAsync(companyId, token);
            if (b.Revision != request.ExpectedBindingRevision) throw TestCompanyAccountingPolicy.Denied("revision_conflict");
            var result = await exports.QueueAsync(new(companyId, request.LedgerEntryId, "fortnox", owner.Actor), token);
            var intent = await db.Set<TestCompanyAccountingExportIntent>().IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.ExportId == result.Id, token);
            if (intent is not null)
            {
                if (intent.BindingRevision != b.Revision || intent.Generation != b.Generation) throw TestCompanyAccountingPolicy.Denied("export_binding_changed");
                return Operation(result, intent);
            }
            var command = await db.FinanceIntegrationWriteCommands.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(x => x.CompanyId == companyId && x.Id == result.WriteRequestId, token);
            if (command.ConnectionId != b.ConnectionId || result.AttemptCount != 0 || result.Status != AccountingProviderExportStatuses.AwaitingApproval)
                throw TestCompanyAccountingPolicy.Denied("export_not_executable");
            var finalBinding = await policy.CurrentAsync(companyId, token);
            if (finalBinding.Revision != b.Revision) throw TestCompanyAccountingPolicy.Denied("binding_changed");
            var authorityVersion = await db.AccountingAuthorityPeriods.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.Id == command.AuthorityPeriodId).Select(x => x.Version).SingleAsync(token);
            intent = new(b, result.Id, result.WriteRequestId, owner.Actor, clock.GetUtcNow().UtcDateTime, authorityVersion);
            db.Add(intent); await AuditAsync(companyId, owner.Actor, "export_requested", token); await SaveAsync(token);
            return Operation(result, intent);
        }, ct);
    }
    public async Task<IReadOnlyList<TestCompanyAccountingOperationDto>> OperationsAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        return await (from i in db.Set<TestCompanyAccountingExportIntent>().IgnoreQueryFilters().AsNoTracking()
                      join e in db.AccountingProviderExports.IgnoreQueryFilters().AsNoTracking() on new { i.CompanyId, Id = i.ExportId } equals new { e.CompanyId, e.Id }
                      where i.CompanyId == companyId orderby i.CreatedUtc descending
                      select new TestCompanyAccountingOperationDto(e.Id, e.WriteRequestId, e.ApprovalRequestId, e.Status, e.ProviderExternalId,
                          e.SafeSummary, i.BindingRevision, i.Generation)).Take(100).ToListAsync(ct);
    }
    public async Task RequestExecutionAsync(Guid companyId, Guid exportId, CancellationToken ct)
    {
        var owner = await OwnerAsync(companyId, ct);
        await execution.ExecuteAsync(new(companyId, owner.Generation, owner.Actor, $"accounting-queue:{exportId:N}"), "workflow", async token =>
        {
            var i = await db.Set<TestCompanyAccountingExportIntent>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.ExportId == exportId, token)
                ?? throw TestCompanyAccountingPolicy.Denied("export_missing");
            var command = await db.FinanceIntegrationWriteCommands.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == companyId && x.Id == i.WriteRequestId, token);
            await policy.CheckRouteAsync(new(companyId, i.ConnectionId, ApprovedApprovalId: command.ApprovalId, WriteRequestId: i.WriteRequestId), "POST", "vouchers", TestCompanyAccountingPolicy.Endpoint, token);
            outbox.Enqueue(companyId, TestCompanyAccountingRequestedMessage.Topic, new TestCompanyAccountingRequestedMessage(companyId, exportId, i.Generation),
                idempotencyKey: $"test-accounting:{i.Generation}:{exportId:N}");
            await AuditAsync(companyId, owner.Actor, "execution_queued", token); await db.SaveChangesAsync(token);
        }, ct);
    }
    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw TestCompanyAccountingPolicy.Denied("revision_conflict"); }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        { throw TestCompanyAccountingPolicy.Denied("revision_conflict"); }
    }
    private Task AuditAsync(Guid companyId, Guid actor, string action, CancellationToken ct) => audit.WriteAsync(new(companyId,
        AuditActorTypes.User, actor, "company.test_accounting_" + action, AuditTargetTypes.Company, companyId.ToString("D"),
        AuditEventOutcomes.Succeeded, "Dedicated accounting test organisation: " + action, ["test_company_accounting_bindings"]), ct);
    private static TestCompanyAccountingBindingDto Dto(TestCompanyAccountingBinding b, bool ready, string code) =>
        new(b.CompanyId, b.Provider, b.ConnectionId, b.OrganisationId, b.Environment, b.Generation, b.Revision, b.Revoked, ready, code, b.VerifiedUtc);
    private static TestCompanyAccountingOperationDto Operation(AccountingProviderExportDto e, TestCompanyAccountingExportIntent i) =>
        new(e.Id, e.WriteRequestId, e.ApprovalRequestId, e.Status, e.ProviderExternalId, e.SafeSummary, i.BindingRevision, i.Generation);
}
