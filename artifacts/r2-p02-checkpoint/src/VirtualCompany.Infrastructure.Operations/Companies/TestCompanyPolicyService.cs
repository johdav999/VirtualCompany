using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyPolicyService(VirtualCompanyDbContext db, ICurrentUserCompanyService users,
    IAuditEventWriter audit) : ITestCompanyPolicyService
{
    public async Task<TestCompanyPolicyDto> GetAsync(Guid companyId, CancellationToken ct)
    {
        await RequireOwnerAsync(companyId, ct);
        return await ReadAsync(companyId, ct);
    }

    public async Task<TestCompanyPolicyDto> UpdateAsync(Guid companyId, UpdateTestCompanyPolicyRequest request, CancellationToken ct)
    {
        await RequireOwnerAsync(companyId, ct);
        if (request.ExpectedRevision < 0 || request.PermittedActions is null || request.ApprovedRecipients is null || request.ApprovedConnectionIds is null ||
            request.PermittedActions.Count > 2 || request.ApprovedRecipients.Count > 100 || request.ApprovedConnectionIds.Count > 25)
            throw Invalid("Supply bounded action, recipient, and connection lists and a non-negative policy revision.");
        if (request.PermittedActions.Any(x => x is not TestCompanyEmailActions.Send and not TestCompanyEmailActions.Draft))
            throw new TestCompanyException(TestCompanyPolicyReasonCodes.Unsupported, "Only test email sending and drafts are supported. Financial, accounting, electronic, and other provider actions remain blocked.");
        string[] addresses;
        try { addresses = request.ApprovedRecipients.Select(TestCompanyMailboxBinding.NormalizeAddress).Distinct(StringComparer.Ordinal).Order().ToArray(); }
        catch (ArgumentException ex) { throw Invalid(ex.Message); }
        var ids = request.ApprovedConnectionIds.Distinct().ToArray();
        if (ids.Contains(Guid.Empty)) throw Invalid("An approved connection must have a complete identity.");
        if (request.PermittedActions.Count > 0 && (addresses.Length == 0 || ids.Length == 0))
            throw Invalid("Enabling email requires at least one explicit recipient and sender connection.");
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await TestCompanyPolicyMutationLock.AcquireAsync(db, companyId, ct);
            var userId = await RequireOwnerAsync(companyId, ct);
            var connections = await db.MailboxConnections.IgnoreQueryFilters().AsNoTracking().Include(x => x.ExternalAccountConnection)
                .Where(x => x.CompanyId == companyId && ids.Contains(x.Id)).ToListAsync(ct);
            if (connections.Count != ids.Length || connections.Any(x => x.Status != MailboxConnectionStatus.Active || !x.CapabilityFlags.HasFlag(MailboxCapability.SendMessages)))
                throw Invalid("Every approved sender must be an active, send-capable connection owned by this company.");
            if (connections.Any(x => x.Provider != MailboxProvider.StandardEmail && (x.ExternalAccountConnection is null ||
                x.ExternalAccountConnection.CompanyId != companyId || x.ExternalAccountConnection.Status != ExternalConnectionStatus.Active ||
                !StringComparer.OrdinalIgnoreCase.Equals(x.ExternalAccountConnection.AccountEmail, x.EmailAddress))))
                throw Invalid("The OAuth sender must resolve to this company's active account and mailbox identity.");
            var policy = await db.TestCompanyActionPolicies.IgnoreQueryFilters().Include(x => x.Recipients).Include(x => x.Connections)
                .SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
            if ((policy?.Revision ?? 0) != request.ExpectedRevision) throw Conflict();
            var before = policy?.Revision ?? 0;
            if (policy is null) { policy = new TestCompanyActionPolicy(companyId); db.TestCompanyActionPolicies.Add(policy); }
            policy.Configure(userId, request.PermittedActions.Contains(TestCompanyEmailActions.Send), request.PermittedActions.Contains(TestCompanyEmailActions.Draft));
            foreach (var removed in policy.Recipients.Where(x => !addresses.Contains(x.Address)).ToArray()) { policy.Recipients.Remove(removed); db.Remove(removed); }
            foreach (var address in addresses.Where(address => !policy.Recipients.Any(x => x.Address == address))) policy.Recipients.Add(new(companyId, address));
            foreach (var removed in policy.Connections.Where(x => !ids.Contains(x.ConnectionId)).ToArray()) { policy.Connections.Remove(removed); db.Remove(removed); }
            foreach (var connection in connections)
            {
                var existing = policy.Connections.SingleOrDefault(x => x.ConnectionId == connection.Id);
                var fingerprint = TestCompanyMailboxBinding.Fingerprint(connection);
                if (existing is null) policy.Connections.Add(new(companyId, connection.Id, connection.Provider.ToStorageValue(), connection.EmailAddress, fingerprint));
                else existing.Rebind(connection.Provider.ToStorageValue(), connection.EmailAddress, fingerprint);
            }
            await audit.WriteAsync(new AuditEventWriteRequest(companyId, AuditActorTypes.User, userId,
                "company.test_policy_updated", AuditTargetTypes.Company, companyId.ToString("D"), AuditEventOutcomes.Succeeded,
                "Updated explicit test email actions, destinations, and connection bindings.", ["test_company_profile", "mailbox_connections"],
                new Dictionary<string, string?> { ["previousRevision"] = before.ToString(), ["revision"] = policy.Revision.ToString(),
                    ["recipientCount"] = addresses.Length.ToString(), ["connectionCount"] = ids.Length.ToString() }), ct);
            try { await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); }
            catch (DbUpdateConcurrencyException) { throw Conflict(); }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 }) { throw Conflict(); }
            return await ReadAsync(companyId, ct);
        });
    }

    private async Task<Guid> RequireOwnerAsync(Guid companyId, CancellationToken ct)
    {
        var user = await users.GetCurrentUserAsync(ct) ?? throw new UnauthorizedAccessException();
        if (!await db.CompanyMemberships.AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.UserId == user.Id &&
            x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct)) throw new UnauthorizedAccessException();
        if (!await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId, ct))
            throw Invalid("This company does not have a test company profile.");
        return user.Id;
    }

    private async Task<TestCompanyPolicyDto> ReadAsync(Guid companyId, CancellationToken ct)
    {
        var policy = await db.TestCompanyActionPolicies.IgnoreQueryFilters().AsNoTracking().Include(x => x.Recipients).Include(x => x.Connections)
            .SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        var current = await db.MailboxConnections.IgnoreQueryFilters().AsNoTracking().Include(x => x.ExternalAccountConnection).Where(x => x.CompanyId == companyId).ToListAsync(ct);
        var routes = policy?.Connections.OrderBy(x => x.ConnectionId).Select(x => new TestCompanyApprovedConnectionDto(x.ConnectionId, x.Provider, x.SenderAddress,
            current.Any(connection => connection.Id == x.ConnectionId && connection.Status == MailboxConnectionStatus.Active &&
                connection.CapabilityFlags.HasFlag(MailboxCapability.SendMessages) && TestCompanyMailboxBinding.Fingerprint(connection) == x.BindingFingerprint))).ToArray() ?? [];
        List<string> actions = [];
        if (policy?.EmailSendingAllowed == true) actions.Add(TestCompanyEmailActions.Send);
        if (policy?.EmailDraftsAllowed == true) actions.Add(TestCompanyEmailActions.Draft);
        var ownerCurrent = policy is not null && await db.CompanyMemberships.AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.UserId == policy.ConfiguredByUserId &&
            x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct);
        var ready = actions.Count > 0 && routes.Any(x => x.BindingCurrent) && policy!.Recipients.Count > 0 && ownerCurrent;
        var code = ready ? TestCompanyPolicyReasonCodes.EmailReady : actions.Count == 0 ? TestCompanyReasonCodes.ExternalActionsDisabled :
            !ownerCurrent ? TestCompanyPolicyReasonCodes.OwnerRemoved : TestCompanyPolicyReasonCodes.BindingChanged;
        return new(companyId, policy?.Revision ?? 0, actions, policy?.Recipients.Select(x => x.Address).Order().ToArray() ?? [], routes,
            ready, code, ready ? "Only the listed test email routes are ready; normal approvals still apply." : "An active owner must enable email and approve current sender bindings and explicit recipients.",
            ["payments", "accounting", "electronic_delivery", "calendar", "teams", "other_external"],
            current.Where(x => x.Status == MailboxConnectionStatus.Active && x.CapabilityFlags.HasFlag(MailboxCapability.SendMessages) &&
                (x.Provider == MailboxProvider.StandardEmail || x.ExternalAccountConnection is { Status: ExternalConnectionStatus.Active } account &&
                 account.CompanyId == companyId && StringComparer.OrdinalIgnoreCase.Equals(account.AccountEmail, x.EmailAddress)))
                .OrderBy(x => x.EmailAddress).Select(x => new TestCompanyApprovedConnectionDto(x.Id, x.Provider.ToStorageValue(), x.EmailAddress, true)).ToArray());
    }
    private static TestCompanyException Invalid(string message) => new(TestCompanyReasonCodes.InvalidRequest, message);
    private static TestCompanyException Conflict() => new(TestCompanyPolicyReasonCodes.Conflict, "The test policy changed. Reload its current revision before updating.");
}
