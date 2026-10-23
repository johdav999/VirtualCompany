using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Security;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Finance;

// Deployment configuration, never client input. Evidence must identify a test database
// independently verified in the provider developer portal by the environment operator.
public sealed class TestCompanyAccountingOptions
{
    public const string SectionName = "TestCompanyAccounting";
    public List<ApprovedAccountingTestOrganisation> FortnoxOrganisations { get; set; } = [];
}
public sealed class ApprovedAccountingTestOrganisation
{
    public Guid CompanyId { get; set; }
    public Guid ConnectionId { get; set; }
    public string DatabaseNumber { get; set; } = "";
    public string OrganisationNumber { get; set; } = "";
    public string EvidenceReference { get; set; } = "";
}

public sealed class TestCompanyAccountingPolicy(VirtualCompanyDbContext db,
    IOptionsMonitor<TestCompanyAccountingOptions> settings, IOptionsMonitor<FortnoxOptions> fortnox,
    IFieldEncryptionService encryption, IHttpClientFactory clients, ITestCompanyExecutionBoundary execution,
    IAccountingAuthorityPolicy authority) : ITestCompanyAccountingGate, ITestCompanyProviderBindingVerifier
{
    public const string Endpoint = "https://api.fortnox.se/3/";
    public const string MetadataClient = "test-accounting-metadata";
    public string Provider => "fortnox";
    public ApprovedAccountingTestOrganisation? Approved(Guid companyId, Guid connectionId) =>
        settings.CurrentValue.FortnoxOrganisations.Where(x => x.CompanyId == companyId && x.ConnectionId == connectionId &&
            long.TryParse(x.DatabaseNumber, out var id) && id > 0 && !string.IsNullOrWhiteSpace(x.OrganisationNumber) && x.OrganisationNumber.Length <= 64 &&
            !string.IsNullOrWhiteSpace(x.EvidenceReference) && x.EvidenceReference.Length <= 256).Take(2).ToArray() is [var match] ? match : null;
    public bool EndpointReady => fortnox.CurrentValue.Enabled &&
        FortnoxApiClient.NormalizeBaseAddress(fortnox.CurrentValue.ApiBaseUrl).AbsoluteUri == Endpoint;
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    public static TestCompanyException Denied(string reason) => new("test_company_accounting_" + reason,
        "Accounting test execution is unavailable: " + reason.Replace('_', ' ') + ". Review the dedicated test connection and its owner-approved binding.");

    public async Task<(FortnoxConnection Connection, string Token, string Fingerprint)> CredentialsAsync(Guid companyId, Guid connectionId, CancellationToken ct, bool requireProjection = true)
    {
        var c = await db.FortnoxConnections.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == connectionId, ct);
        if (c is null || c.Status != FortnoxConnectionStatus.Connected || (c.AccessTokenExpiresUtc is null || c.AccessTokenExpiresUtc <= DateTime.UtcNow) ||
            string.IsNullOrWhiteSpace(c.EncryptedAccessToken) || string.IsNullOrWhiteSpace(c.EncryptedRefreshToken) ||
            !c.GrantedScopes.Contains("companyinformation") || !c.GrantedScopes.Contains("bookkeeping") ||
            (requireProjection && !await db.FinanceIntegrationConnections.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId &&
                x.Id == connectionId && x.ProviderKey == Provider && x.Status == FinanceIntegrationConnectionStatuses.Connected, ct)))
            throw Denied("normal_connection_setup_required");
        try
        {
            var token = encryption.Decrypt(companyId, "fortnox:access_token", c.EncryptedAccessToken);
            var refresh = encryption.Decrypt(companyId, "fortnox:refresh_token", c.EncryptedRefreshToken);
            return (c, token, Hash(JsonSerializer.Serialize(new { token, refresh, c.ProviderTenantId, c.ConnectedByUserId, c.GrantedScopes, fortnox.CurrentValue.ClientId, fortnox.CurrentValue.TokenUrl, fortnox.CurrentValue.AuthorizationUrl })));
        }
        catch (CryptographicException) { throw Denied("credentials_require_reconnection"); }
    }

    public async Task VerifyMetadataAsync(Guid companyId, Guid connectionId, string token, CancellationToken ct)
    {
        var allowed = Approved(companyId, connectionId) ?? throw Denied("test_environment_unavailable");
        if (!EndpointReady) throw Denied("endpoint_changed");
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint + "companyinformation");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var client = clients.CreateClient(MetadataClient);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw Denied("identity_verification_failed");
        JsonDocument json;
        try { json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)); }
        catch (JsonException) { throw Denied("identity_verification_failed"); }
        using var metadata = json;
        if (!json.RootElement.TryGetProperty("CompanyInformation", out var info) ||
            !info.TryGetProperty("DatabaseNumber", out var database) || database.ToString() != allowed.DatabaseNumber ||
            !info.TryGetProperty("OrganizationNumber", out var organisation) || organisation.ValueKind != JsonValueKind.String || organisation.GetString() != allowed.OrganisationNumber)
            throw Denied("organisation_mismatch");
    }

    public async Task<TestCompanyAccountingBinding> CurrentAsync(Guid companyId, CancellationToken ct, bool checkExecution = true)
    {
        var b = await db.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct)
            ?? throw Denied("binding_required");
        if (b.Revoked) throw Denied("binding_revoked");
        if (b.Provider != Provider || b.Environment != "dedicated_test_organisation" || b.AllowedOperation != "export_committed_voucher")
            throw Denied("binding_mode_unsupported");
        var approved = Approved(companyId, b.ConnectionId);
        if (approved is null) throw Denied("test_environment_unavailable");
        if (!EndpointReady || b.Endpoint != Endpoint || b.OrganisationId != approved.DatabaseNumber ||
            b.OrganisationNumber != approved.OrganisationNumber || b.EvidenceReference != approved.EvidenceReference)
            throw Denied("binding_changed");
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId &&
            x.UserId == b.ReviewedByUserId && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct))
            throw Denied("owner_removed");
        var c = await CredentialsAsync(companyId, b.ConnectionId, ct);
        if (c.Fingerprint != b.CredentialFingerprint) throw Denied("credentials_changed");
        if (checkExecution) await execution.CheckAsync(companyId, b.Generation, ct);
        else if (!await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId &&
            x.ExecutionGeneration == b.Generation && x.ExecutionLifecycle == "active", ct)) throw Denied("generation_fenced");
        return b;
    }

    public async Task<TestCompanyProviderBindingDecision> VerifyAsync(TestCompanyProviderBindingRequest request, CancellationToken ct)
    {
        try
        {
            var b = await CurrentAsync(request.CompanyId, ct);
            if (request.Generation != b.Generation || request.ConnectionId != b.ConnectionId || request.Mode != "sandbox" ||
                request.Provider != Provider || request.OrganisationId != b.OrganisationId || request.BindingFingerprint != b.BindingFingerprint)
                throw Denied("binding_changed");
            return new(true, "sandbox", Provider, b.ConnectionId, b.OrganisationId, b.BindingFingerprint, "verified_test_organisation");
        }
        catch (TestCompanyException ex) { return new(false, request.Mode, Provider, request.ConnectionId, request.OrganisationId, null, ex.Code); }
    }

    public async Task<bool> CheckRouteAsync(FortnoxRequestContext context, string method, string path, string endpoint, CancellationToken ct)
    {
        var company = await db.Companies.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.Id == context.CompanyId, ct);
        if (company is null || company.IsDemoTenant) throw Denied("company_unavailable");
        if (!company.IsTestCompany) return false;
        if (method != "POST" || path != "vouchers" || endpoint != Endpoint || context.ConnectionId is null || context.WriteRequestId is null)
            throw Denied("operation_unsupported");
        await IntentAsync(context, ct);
        return true;
    }

    private async Task<(TestCompanyAccountingBinding Binding, FinanceIntegrationWriteCommandRecord Command)> IntentAsync(FortnoxRequestContext context, CancellationToken ct)
    {
        var b = await CurrentAsync(context.CompanyId, ct);
        var intent = await db.Set<TestCompanyAccountingExportIntent>().IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == context.CompanyId && x.WriteRequestId == context.WriteRequestId, ct);
        if (intent is null || intent.ConnectionId != context.ConnectionId || b.ConnectionId != context.ConnectionId ||
            intent.Generation != b.Generation || intent.BindingRevision != b.Revision || intent.BindingFingerprint != b.BindingFingerprint)
            throw Denied("export_binding_changed");
        if (TestCompanyExecutionContext.Current is null && intent.Generation != 0) throw Denied("stale_generation");
        if (TestCompanyExecutionContext.Current is { } current && (current.CompanyId != context.CompanyId || current.Generation != intent.Generation))
            throw Denied("stale_generation");
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == context.CompanyId &&
            x.UserId == intent.ActorUserId && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct))
            throw Denied("owner_removed");
        var command = await db.FinanceIntegrationWriteCommands.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x =>
            x.CompanyId == context.CompanyId && x.Id == intent.WriteRequestId, ct) ?? throw Denied("export_missing");
        var approval = await db.ApprovalRequests.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x =>
            x.CompanyId == context.CompanyId && x.Id == command.ApprovalId, ct);
        if (command.ConnectionId != b.ConnectionId || command.HttpMethod != "POST" || command.Path != "vouchers" ||
            command.ApprovalId is null || command.ApprovalId != context.ApprovedApprovalId ||
            command.Status is not (FinanceIntegrationWriteCommandRecordStatuses.AwaitingApproval or FinanceIntegrationWriteCommandRecordStatuses.Approved or FinanceIntegrationWriteCommandRecordStatuses.Executing) ||
            approval is null || approval.Status != ApprovalRequestStatus.Approved ||
            approval.TargetEntityType != ApprovalTargetEntityType.FinanceIntegrationWrite.ToStorageValue() || approval.TargetEntityId != command.Id ||
            !approval.ThresholdContext.TryGetValue("payloadHash", out var approvedHash) ||
            approvedHash?.ToString() != command.PayloadHash) throw Denied("approval_required");
        var export = await db.AccountingProviderExports.IgnoreQueryFilters().AsNoTracking().Include(x => x.LedgerEntry)
            .SingleAsync(x => x.CompanyId == context.CompanyId && x.Id == intent.ExportId, ct);
        if (export.Status is AccountingProviderExportStatuses.Exported or AccountingProviderExportStatuses.ReconciliationRequired or AccountingProviderExportStatuses.Cancelled ||
            !LedgerEntryStatuses.IsPosted(export.LedgerEntry.Status) || export.LedgerEntry.PostingDate is not DateOnly date)
            throw Denied("export_not_executable");
        var decision = await authority.EvaluateAsync(new(context.CompanyId, date, AccountingAuthorityOperationValues.DownstreamExport, Provider), ct);
        if (!decision.IsAllowed || decision.AuthorityPeriodId != export.AuthorityPeriodId ||
            !await db.AccountingAuthorityPeriods.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == context.CompanyId &&
                x.Id == export.AuthorityPeriodId && x.Version == intent.AuthorityVersion, ct)) throw Denied("authority_changed");
        return (b, command);
    }

    public async Task VerifySubmissionAsync(FortnoxRequestContext context, string endpoint, string accessToken, string payloadHash, CancellationToken ct)
    {
        await CheckRouteAsync(context, "POST", "vouchers", endpoint, ct);
        var (binding, command) = await IntentAsync(context, ct);
        var credentials = await CredentialsAsync(context.CompanyId, binding.ConnectionId, ct);
        if (credentials.Token != accessToken || !string.Equals(command.PayloadHash, payloadHash, StringComparison.OrdinalIgnoreCase))
            throw Denied("submission_changed");
        await VerifyMetadataAsync(context.CompanyId, binding.ConnectionId, accessToken, ct);
        // A metadata round trip must not hide revocation, credential rotation or approval changes.
        var final = await IntentAsync(context, ct);
        if (final.Binding.Revision != binding.Revision || final.Command.PayloadHash != command.PayloadHash) throw Denied("submission_changed");
    }
}
