using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyService(
    VirtualCompanyDbContext db, ICurrentUserCompanyService currentUsers,
    ITestCompanyOnboardingService onboarding, IAuditEventWriter audit,
    IOptions<TestCompanyOptions> options, ITestCompanyPolicyService policies) : ITestCompanyService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<CreateTestCompanyResult> CreateAsync(CreateTestCompanyRequest request, CancellationToken ct)
    {
        var user = await currentUsers.GetCurrentUserAsync(ct)
            ?? throw new UnauthorizedAccessException("An authenticated user is required.");
        var normalized = Normalize(request);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalized, JsonOptions))));
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // Retry the whole transaction after transient database errors, including uncertain commit outcomes.
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await TestCompanyProvisioningLock.AcquireAsync(db, user.Id, ct);
            var existing = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.CreatedByUserId == user.Id && x.IdempotencyKey == normalized.IdempotencyKey, ct);
            if (existing is not null)
            {
                await RequireOwnerAsync(existing.CompanyId, user.Id, ct);
                if (!StringComparer.Ordinal.Equals(existing.RequestFingerprint, fingerprint))
                    throw new TestCompanyException(TestCompanyReasonCodes.IdempotencyConflict,
                        "This request key was already used with different company settings. Retry the original request or use a new key.");
                return JsonSerializer.Deserialize<CreateTestCompanyResult>(existing.OnboardingResultJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored test company creation result is unavailable.");
            }
            if (!options.Value.CreationEnabled)
                throw new TestCompanyException(TestCompanyReasonCodes.Disabled, "Test company creation is disabled in this environment.");

            // The actor's provisioning lock also serializes different request keys.
            // Match only their active test-company memberships, without exposing other tenants.
            var existingNames = await db.CompanyMemberships.AsNoTracking()
                .Where(x => x.UserId == user.Id && x.Status == CompanyMembershipStatus.Active && x.Company.IsTestCompany)
                .Select(x => x.Company.Name).ToListAsync(ct);
            if (existingNames.Any(name => string.Equals(name.Trim(), normalized.Name, StringComparison.OrdinalIgnoreCase)))
                throw new TestCompanyException(TestCompanyReasonCodes.NameConflict,
                    "You already have a test company with this name. Select the existing company or choose a different name.");

            var companyId = Guid.NewGuid();
            var operationId = Guid.NewGuid();
            var created = await onboarding.CreateAsync(new CreateCompanyCommand(
                normalized.Name, normalized.Industry, normalized.BusinessType, null, null,
                normalized.Timezone, normalized.Currency, normalized.Language, normalized.ComplianceRegion,
                null, normalized.ExplicitNewCompany), companyId, ct);
            var result = new CreateTestCompanyResult(operationId, created.CompanyId, created.CompanyName,
                created.DashboardPath, created.StarterGuidance, true, true,
                created.ResponsibilitySetupRequired, created.ResponsibilitySettingsPath);
            db.TestCompanyProfiles.Add(new TestCompanyProfile(companyId, operationId, user.Id,
                normalized.IdempotencyKey, fingerprint, JsonSerializer.Serialize(result, JsonOptions)));
            await audit.WriteAsync(new AuditEventWriteRequest(companyId, AuditActorTypes.User, user.Id,
                "company.test_created", AuditTargetTypes.Company, companyId.ToString("D"), AuditEventOutcomes.Succeeded,
                "Created an isolated test company through ordinary onboarding with external actions disabled.",
                ["company_onboarding", "test_company_profile"], new Dictionary<string, string?>
                {
                    ["operationId"] = operationId.ToString("D"),
                    ["profileVersion"] = "1", ["externalActionsBlocked"] = "true"
                }), ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return result;
        });
    }

    public async Task<TestCompanyProfileDto?> GetProfileAsync(Guid companyId, CancellationToken ct)
    {
        var user = await currentUsers.GetCurrentUserAsync(ct)
            ?? throw new UnauthorizedAccessException("An authenticated user is required.");
        await RequireOwnerAsync(companyId, user.Id, ct);
        var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId)
            .Join(db.Companies.AsNoTracking(), x => x.CompanyId, x => x.Id,
                (profile, company) => new TestCompanyProfileDto(company.Id, profile.OperationId, company.Name,
                    profile.ProfileVersion, profile.CreatedUtc, company.IsTestCompany, true,
                    TestCompanyReasonCodes.ExternalActionsDisabled,
                    "External actions are disabled. Test destinations and permitted connections must be configured before live activity."))
            .SingleOrDefaultAsync(ct);
        if (profile is null) return null;
        var policy = await policies.GetAsync(companyId, ct);
        return profile with { ExternalActionsBlocked = !policy.EmailReady, ReadinessCode = policy.ReadinessCode, Explanation = policy.Explanation };
    }

    private async Task RequireOwnerAsync(Guid companyId, Guid userId, CancellationToken ct)
    {
        if (companyId == Guid.Empty || !await db.CompanyMemberships.AsNoTracking().AnyAsync(x =>
            x.CompanyId == companyId && x.UserId == userId && x.Role == CompanyMembershipRole.Owner &&
            x.Status == CompanyMembershipStatus.Active, ct))
            throw new UnauthorizedAccessException("Active owner membership is required for test company controls.");
    }

    private static CreateTestCompanyRequest Normalize(CreateTestCompanyRequest request)
    {
        if (!request.ConfirmSyntheticDataOnly)
            throw new TestCompanyException(TestCompanyReasonCodes.InvalidRequest, "Confirm that this company will contain only synthetic test data.");
        static string Required(string? value, int limit)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > limit)
                throw new TestCompanyException(TestCompanyReasonCodes.InvalidRequest, $"Company settings must be non-empty and within their length limits ({limit}).");
            return value.Trim();
        }
        return request with
        {
            IdempotencyKey = Required(request.IdempotencyKey, 128).ToLowerInvariant(), Name = Required(request.Name, 200),
            Industry = Required(request.Industry, 100), BusinessType = Required(request.BusinessType, 100),
            Timezone = Required(request.Timezone, 100), Currency = Required(request.Currency, 16),
            Language = Required(request.Language, 16), ComplianceRegion = Required(request.ComplianceRegion, 50)
        };
    }
}
