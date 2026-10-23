using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Security;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Tenancy;

public sealed class TestCompanyExternalActionGuard(VirtualCompanyDbContext db, IFieldEncryptionService encryption,
    ITestCompanyExecutionBoundary? execution = null,
    IEnumerable<VirtualCompany.Application.Finance.ITestCompanyFinancialDispatchPolicy>? financialPolicies = null) : ITestCompanyExternalActionGuard
{
    public ITestCompanyExecutionBoundary? ExecutionBoundary => execution;
    public async Task<bool> IsBlockedAsync(Guid companyId, CancellationToken ct)
    {
        var company = await CompanyAsync(companyId, ct);
        return company is null || company.IsTestCompany || company.IsDemoTenant;
    }

    public async Task<TestCompanyActionDecision> EvaluateDispatchAsync(Guid companyId, TestCompanyActionKind kind, CancellationToken ct)
    {
        var company = await CompanyAsync(companyId, ct);
        if (company is null) return Deny(TestCompanyPolicyReasonCodes.MissingContext, "The company execution context is unavailable.");
        if (company.IsDemoTenant) return Deny(TestCompanyPolicyReasonCodes.LegacyDemo, "External integrations are blocked for this sales demo.");
        if (!company.IsTestCompany) return Allow("ordinary_company", "Ordinary company execution policies apply.");
        if (execution is not null)
        {
            try { await execution.CheckAsync(companyId, TestCompanyExecutionContext.Current is { } current && current.CompanyId == companyId ? current.Generation : 0, ct); }
            catch (TestCompanyException ex) { return Deny(ex.Code, ex.Message); }
        }
        else
        {
            var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
            if (profile is not null && (profile.ExecutionGeneration != 0 || profile.ExecutionLifecycle != "active"))
                return Deny("test_company_generation_fenced", "The test company execution boundary is unavailable or fenced.");
        }
        if (!await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId, ct))
            return Deny(TestCompanyPolicyReasonCodes.MissingProfile, "The test company profile is unavailable.");
        if (kind == TestCompanyActionKind.InternalWorkflow) return Allow("internal_workflow", "Internal company processing is permitted.");
        if (kind == TestCompanyActionKind.SimulatedPaymentDispatch)
        {
            var policies = financialPolicies?.ToArray() ?? [];
            return policies.Length == 1 ? await policies[0].EvaluateAsync(companyId, ct)
                : Deny("test_company_simulated_binding_denied", "The simulated financial execution policy is unavailable.");
        }
        if (kind != TestCompanyActionKind.EmailDispatch)
            return Deny(TestCompanyPolicyReasonCodes.Unsupported, "This external provider action is unsupported for test companies in Release 1.");
        var policy = await PolicyAsync(companyId, ct);
        if (policy is null || (!policy.EmailSendingAllowed && !policy.EmailDraftsAllowed))
            return Deny(TestCompanyReasonCodes.ExternalActionsDisabled, "External actions are disabled for this test company.");
        if (!await OwnerCurrentAsync(policy, ct))
            return Deny(TestCompanyPolicyReasonCodes.OwnerRemoved, "An active owner must reconfirm the test email policy.");
        return Allow("email_execution_recheck_required", "The resolved connection and complete email envelope must pass the execution check.");
    }

    public async Task<TestCompanyActionDecision> EvaluateEmailAsync(TestCompanyEmailExecutionContext context, string? credential, CancellationToken ct)
    {
        var preflight = await EvaluateDispatchAsync(context.CompanyId, TestCompanyActionKind.EmailDispatch, ct);
        if (!preflight.Allowed || preflight.ReasonCode == "ordinary_company") return preflight;
        var policy = (await PolicyAsync(context.CompanyId, ct))!;
        if (context.CreateDraft ? !policy.EmailDraftsAllowed : !policy.EmailSendingAllowed)
            return Deny(TestCompanyReasonCodes.ExternalActionsDisabled, "This email action is not enabled in the test company policy.");
        if (context.ConnectionId == Guid.Empty || context.Recipients is null || context.Recipients.Count == 0 || string.IsNullOrWhiteSpace(context.Provider))
            return Deny(TestCompanyPolicyReasonCodes.MissingContext, "Resolve the sender connection and complete recipient envelope before execution.");
        var allowedAddresses = await db.TestCompanyApprovedRecipients.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == context.CompanyId).Select(x => x.Address).ToListAsync(ct);
        foreach (var recipient in context.Recipients)
        {
            string address;
            try { address = TestCompanyMailboxBinding.NormalizeAddress(recipient); }
            catch (ArgumentException) { return Deny(TestCompanyPolicyReasonCodes.RecipientDenied, "An email destination is invalid or not approved."); }
            if (!allowedAddresses.Contains(address, StringComparer.Ordinal))
                return Deny(TestCompanyPolicyReasonCodes.RecipientDenied, "Every To, Cc, and Bcc destination must be expressly approved.");
        }
        var approved = await db.TestCompanyApprovedConnections.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == context.CompanyId && x.ConnectionId == context.ConnectionId, ct);
        var connection = await db.MailboxConnections.IgnoreQueryFilters().AsNoTracking().Include(x => x.ExternalAccountConnection)
            .SingleOrDefaultAsync(x => x.CompanyId == context.CompanyId && x.Id == context.ConnectionId, ct);
        if (approved is null || connection is null || connection.Status != MailboxConnectionStatus.Active ||
            !connection.CapabilityFlags.HasFlag(MailboxCapability.SendMessages))
            return Deny(TestCompanyPolicyReasonCodes.ConnectionDenied, "The resolved sender is not an active approved company connection.");
        if (approved.BindingFingerprint != TestCompanyMailboxBinding.Fingerprint(connection) ||
            context.Provider != connection.Provider.ToStorageValue() ||
            (context.SenderAddress is not null && !StringComparer.OrdinalIgnoreCase.Equals(context.SenderAddress, connection.EmailAddress)))
            return Deny(TestCompanyPolicyReasonCodes.BindingChanged, "The sender binding changed. An owner must approve its current identity and endpoint again.");
        try
        {
            string expected;
            if (connection.Provider == MailboxProvider.StandardEmail)
            {
                if (context.TransportFingerprint != TestCompanyMailboxBinding.TransportFingerprint(connection))
                    return Deny(TestCompanyPolicyReasonCodes.BindingChanged, "The resolved SMTP or IMAP endpoint does not match the approved connection.");
                expected = StandardMailboxSessionCodec.Decode(StandardMailboxSessionCodec.Create(connection, encryption)).Credential.Secret;
            }
            else
            {
                var external = await db.ExternalAccountConnections.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(x => x.CompanyId == context.CompanyId && x.Id == connection.ExternalAccountConnectionId, ct);
                var provider = connection.Provider == MailboxProvider.Gmail ? ExternalAccountProvider.Google : ExternalAccountProvider.Microsoft365;
                if (external is null || external.Status != ExternalConnectionStatus.Active || external.Provider != provider ||
                    !StringComparer.OrdinalIgnoreCase.Equals(external.AccountEmail, connection.EmailAddress) ||
                    external.AccessTokenExpiresUtc <= DateTime.UtcNow || string.IsNullOrWhiteSpace(external.EncryptedAccessToken))
                    return Deny(TestCompanyPolicyReasonCodes.BindingChanged, "The connected OAuth sender is unavailable or expired.");
                expected = encryption.Decrypt(context.CompanyId, external.CredentialPurpose("access_token"), external.EncryptedAccessToken);
            }
            if (string.IsNullOrEmpty(credential) || !CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(credential))))
                return Deny(TestCompanyPolicyReasonCodes.BindingChanged, "The execution credential does not belong to the approved sender connection.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or CryptographicException or ArgumentException)
        {
            return Deny(TestCompanyPolicyReasonCodes.BindingChanged, "Reconnect and reapprove the sender before executing test email.");
        }
        return Allow("test_email_allowed", "The current owner policy, connection binding, and full email envelope are approved.");
    }

    private Task<Company?> CompanyAsync(Guid id, CancellationToken ct) => db.Companies.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
    private Task<TestCompanyActionPolicy?> PolicyAsync(Guid id, CancellationToken ct) => db.TestCompanyActionPolicies.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == id, ct);
    private Task<bool> OwnerCurrentAsync(TestCompanyActionPolicy policy, CancellationToken ct) => db.CompanyMemberships.AsNoTracking().AnyAsync(x =>
        x.CompanyId == policy.CompanyId && x.UserId == policy.ConfiguredByUserId && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct);
    private static TestCompanyActionDecision Deny(string code, string explanation) => new(false, code, explanation);
    private static TestCompanyActionDecision Allow(string code, string explanation) => new(true, code, explanation);
}
