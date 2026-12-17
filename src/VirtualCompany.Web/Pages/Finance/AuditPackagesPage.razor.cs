using Microsoft.AspNetCore.Components;
using VirtualCompany.Shared;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages.Finance;

public partial class AuditPackagesPage : FinancePageBase
{
    [Inject] private FinanceApiClient FinanceApi { get; set; } = default!;
    private AuditPackageWorkspaceResponse? Workspace;
    private AuditPackageResponse? Selected;
    private List<AccountingPeriodResponse> ClosedPeriods = [];
    private Guid SelectedPeriodId;
    private Guid? LoadedCompany;
    private string? WorkspaceMessage;
    private bool HasError;
    private bool IsWorking;
    private Guid? CurrentUserId => CurrentUserContext?.User.Id;
    private bool CanManage => FinanceAccess.CanManageAccounting(AccessState.MembershipRole);
    private bool CanApprove => FinanceAccess.CanApproveInvoices(AccessState.MembershipRole);
    private AuditPackageResponse? CurrentPackage => Workspace?.Packages.FirstOrDefault(x => x.FiscalPeriodId == SelectedPeriodId && x.Status is not "cancelled" and not "expired");
    private int ArtifactCount => Selected?.Artifacts.Count ?? 0;
    private int IncludedCount => Selected?.Artifacts.Count(x => x.Status == "included") ?? 0;
    private int MissingCount => Selected?.Artifacts.Count(x => x.Status == "missing") ?? 0;
    private int InaccessibleCount => Selected?.Artifacts.Count(x => x.Status == "inaccessible") ?? 0;
    private int CorruptCount => Selected?.Artifacts.Count(x => x.Status == "corrupt") ?? 0;
    private int EvidencePercentage => ArtifactCount == 0 ? 0 : (int)Math.Round(100m * IncludedCount / ArtifactCount);
    private bool HasBlockingEvidence => Selected?.Artifacts.Any(x => x.IsRequired && x.Status != "included") == true;
    private string ReadinessLabel => Selected is null ? FinanceText["AuditPackagesUiNotRequested"].Value : Selected.IsFinal ? FinanceText["AuditPackagesUiFinal"].Value : Label(Selected.Status);
    private string ReadinessClass => Selected?.IsFinal == true ? "success" : Selected?.Status == "incomplete" ? "danger" : "warning";
    private string RequiredEvidenceSummary => Selected is null ? FinanceText["AuditPackagesUiChoosePeriod"].Value : FinanceText["AuditPackagesUiRequiredCount", Selected.Artifacts.Count(x => x.IsRequired && x.Status == "included"), Selected.Artifacts.Count(x => x.IsRequired)].Value;
    private string RetentionLabel => Selected is null ? "—" : Selected.RetainUntilUtc > DateTime.UtcNow ? "Active" : "Expired";
    private string RetentionDetail => Selected is null ? FinanceText["SevenYearDefault"].Value : FinanceText["Until0D", Selected.RetainUntilUtc.ToLocalTime()].Value;
    private string LastVerificationLabel => Selected?.Verifications.FirstOrDefault()?.IsValid == true ? FinanceText["AuditPackagesUiVerified"].Value : Selected?.Verifications.Count > 0 ? FinanceText["AuditPackagesUiFailed"].Value : FinanceText["AuditPackagesUiNotRun"].Value;
    private string LastVerificationDetail => Selected?.Verifications.FirstOrDefault() is { } result ? result.VerifiedUtc.ToLocalTime().ToString("g") : FinanceText["AuditPackagesUiHashPending"].Value;
    private string ActionHeading => HasBlockingEvidence ? FinanceText["AuditPackagesUiIncomplete"].Value : CurrentPackage is null ? FinanceText["AuditPackagesUiRequest"].Value : Selected?.Status == "pending_approval" ? FinanceText["AuditPackagesUiApprovalRequired"].Value : FinanceText["AuditPackagesUiBackground"].Value;
    private string ActionExplanation => HasBlockingEvidence ? FinanceText["AuditPackagesUiResolveEvidence"].Value : FinanceText["AuditPackagesUiRepeatRequests"].Value;
    private string InsightHeading => Selected?.IsFinal == true ? FinanceText["AuditPackagesUiReady"].Value : Selected?.Status == "incomplete" ? FinanceText["AuditPackagesUiEvidenceAction"].Value : FinanceText["AuditPackagesUiControlled"].Value;
    private string InsightText => Selected?.IsFinal == true ? FinanceText["AuditPackagesUiRestoreVerification"].Value : Selected?.Status == "incomplete" ? FinanceText["AuditPackagesUiBlockedCount", MissingCount + InaccessibleCount + CorruptCount].Value : FinanceText["AuditPackagesUiPendingCompletion"].Value;

    protected override async Task OnParametersSetAsync()
    {
        await base.OnParametersSetAsync();
        if (!AccessState.IsAllowed || AccessState.CompanyId is not Guid company || company == LoadedCompany) return;
        LoadedCompany = company;
        await LoadPeriodsAsync(company);
        await LoadAsync(company);
    }

    private async Task LoadPeriodsAsync(Guid company)
    {
        var years = await FinanceApi.GetAccountingFiscalYearsAsync(company);
        ClosedPeriods = years.SelectMany(x => x.Periods).Where(x => x.IsClosed).OrderByDescending(x => x.StartDate).ToList();
        if (SelectedPeriodId == Guid.Empty) SelectedPeriodId = ClosedPeriods.FirstOrDefault()?.Id ?? Guid.Empty;
    }

    private async Task LoadAsync(Guid company)
    {
        try
        {
            HasError = false;
            Workspace = await FinanceApi.GetAuditPackagesAsync(company, SelectedPeriodId == Guid.Empty ? null : SelectedPeriodId);
            Selected = Workspace?.Packages.FirstOrDefault(x => x.Id == Selected?.Id) ?? Workspace?.Packages.FirstOrDefault();
        }
        catch (FinanceApiException ex) { HasError = true; WorkspaceMessage = ex.Message; }
    }

    private Task PeriodChangedAsync() => AccessState.CompanyId is Guid company ? LoadAsync(company) : Task.CompletedTask;
    private void Select(AuditPackageResponse package) => Selected = package;
    private Task RefreshAsync() => Work(async company => await LoadAsync(company), reload: false);
    private Task RequestAsync() => Work(async company =>
    {
        Selected = await FinanceApi.RequestAuditPackageAsync(company, SelectedPeriodId, $"audit-package-ui-{SelectedPeriodId:N}-{Guid.NewGuid():N}");
        WorkspaceMessage = FinanceText["AuditPackagesUiRequestCreated"].Value;
    });
    private Task ApproveAsync(AuditPackageResponse package) => Work(async company =>
    {
        Selected = await FinanceApi.ApproveAuditPackageAsync(company, package.Id, package.Version, "Approved for bounded evidence assembly.");
        WorkspaceMessage = FinanceText["AuditPackagesUiApproved"].Value;
    });
    private Task CancelAsync(AuditPackageResponse package) => Work(async company =>
    {
        Selected = await FinanceApi.CancelAuditPackageAsync(company, package.Id, package.Version);
        WorkspaceMessage = FinanceText["AuditPackagesUiCancelled"].Value;
    });
    private Task VerifyAsync(AuditPackageResponse package) => Work(async company =>
    {
        var result = await FinanceApi.VerifyAuditPackageAsync(company, package.Id);
        WorkspaceMessage = result.SafeSummary;
    });
    private Task DownloadAsync(AuditPackageResponse package) => Work(async company =>
    {
        var authorization = await FinanceApi.AuthorizeAuditPackageDownloadAsync(company, package.Id);
        Navigation.NavigateTo(authorization.DownloadPath, forceLoad: true);
        WorkspaceMessage = FinanceText["OneTimeDownloadAuthorizationIssuedUntil0", authorization.ExpiresUtc.ToLocalTime()].Value;
    }, reload: false);

    private async Task Work(Func<Guid, Task> operation, bool reload = true)
    {
        if (AccessState.CompanyId is not Guid company) return;
        IsWorking = true; HasError = false; WorkspaceMessage = null;
        try { await operation(company); if (reload) await LoadAsync(company); }
        catch (FinanceApiException ex) { HasError = true; WorkspaceMessage = ex.Message; }
        finally { IsWorking = false; }
    }

    private static string Label(string value) => string.Join(' ', value.Split('_', StringSplitOptions.RemoveEmptyEntries)).Replace("vat", "VAT", StringComparison.OrdinalIgnoreCase);
    private static string StatusClass(string value) => value switch { "final" or "included" => "green", "incomplete" or "corrupt" or "failed" => "red", "missing" or "pending_approval" or "retry_scheduled" => "amber", "inaccessible" => "red", "queued" or "generating" => "blue", _ => "neutral" };
    private static string ShortHash(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value.Length > 20 ? value[..20] + "…" : value;
}
