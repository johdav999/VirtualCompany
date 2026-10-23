using System.ComponentModel.DataAnnotations;

namespace VirtualCompany.Shared.Contracts.Companies;

public sealed record CreateTestCompanyRequest(
    [Required, StringLength(128, MinimumLength = 1)] string IdempotencyKey,
    [Required, StringLength(200, MinimumLength = 1)] string Name,
    bool ConfirmSyntheticDataOnly,
    bool ExplicitNewCompany = false,
    [StringLength(100)] string Industry = "Professional services",
    [StringLength(100)] string BusinessType = "Test company",
    [StringLength(100)] string Timezone = "Europe/Stockholm",
    [StringLength(16)] string Currency = "SEK",
    [StringLength(16)] string Language = "en",
    [StringLength(50)] string ComplianceRegion = "SE");

public sealed record CreateTestCompanyResult(
    Guid OperationId, Guid CompanyId, string CompanyName, string DashboardPath,
    IReadOnlyList<string> StarterGuidance, bool IsTestCompany, bool ExternalActionsBlocked,
    bool ResponsibilitySetupRequired, string? ResponsibilitySettingsPath);

public sealed record TestCompanyProfileDto(
    Guid CompanyId, Guid OperationId, string CompanyName, int ProfileVersion,
    DateTime CreatedUtc, bool IsTestCompany, bool ExternalActionsBlocked,
    string ReadinessCode, string Explanation);

public static class TestCompanyReasonCodes
{
    public const string NameConflict = "test_company_name_conflict";
    public const string ExternalActionsDisabled = "test_company_external_actions_disabled";
    public const string IdempotencyConflict = "test_company_idempotency_conflict";
    public const string Disabled = "test_company_creation_disabled";
    public const string InvalidRequest = "test_company_invalid_request";
}
