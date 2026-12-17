using Microsoft.AspNetCore.Components;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages.Finance;

public abstract class FinancePageBase : ComponentBase
{
    [Inject] protected OnboardingApiClient ApiClient { get; set; } = default!;
    [Inject] protected FinanceAccessResolver FinanceAccessResolver { get; set; } = default!;
    [Inject] protected NavigationManager Navigation { get; set; } = default!;

    [Parameter]
    public Guid? CompanyId { get; set; }

    [SupplyParameterFromQuery(Name = FinanceRoutes.CompanyIdQueryKey)]
    public Guid? CompanyIdFromQuery
    {
        get => CompanyId;
        set
        {
            if (value.HasValue)
            {
                CompanyId = value;
            }
        }
    }

    [SupplyParameterFromQuery(Name = DashboardRoutes.SourceQueryKey)]
    public string? Source { get; set; }

    [SupplyParameterFromQuery(Name = DashboardRoutes.ActionQueryKey)]
    public string? Action { get; set; }

    [SupplyParameterFromQuery(Name = DashboardRoutes.RangeQueryKey)]
    public string? Range { get; set; }

    [SupplyParameterFromQuery(Name = "financeSource")]
    public string? FinanceSource { get; set; }
    protected string? OperationalSource => FinanceSource is "operational" or "fortnox" or "spiris" ? FinanceSource
        : CurrentUserContext?.Memberships.Any(x => x.CompanyId == AccessState.CompanyId && x.IsTestCompany) == true
            ? "operational" : null;

    protected bool IsLoading { get; private set; } = true;
    protected CurrentUserContextViewModel? CurrentUserContext { get; private set; }
    protected string? ErrorMessage { get; private set; }
    protected FinanceAccessState AccessState { get; private set; } =
        FinanceAccessState.Forbidden("Finance access is unavailable.", "FinanceAccessUnavailable");

    protected string BuildFinancePath(string path) => AccessState.CompanyId is Guid company
        ? FinanceJourneyRoutes.Build(path, company, Navigation.Uri) : path;

    protected string BuildAccountingPath(string path) => AccessState.CompanyId is Guid company
        ? AccountingJourneyRoutes.Build(path, company, Navigation.Uri) : path;

    private int contextVersion;

    protected override async Task OnParametersSetAsync()
    {
        IsLoading = true;
        ErrorMessage = null;
        var read = ++contextVersion; var location = Navigation.Uri;
        CurrentUserContext = null; AccessState = FinanceAccessState.Forbidden("Finance access is unavailable.", "FinanceAccessUnavailable");

        try
        {
            var context = await ApiClient.GetCurrentUserContextAsync(CompanyId);
            if (read != contextVersion || location != Navigation.Uri) return;
            CurrentUserContext = context;

            AccessState = FinanceAccessResolver.Resolve(CurrentUserContext, CompanyId);

            // Normalize direct finance navigation onto an explicit company-scoped URL.
            if (AccessState.IsAllowed && CompanyId is null && AccessState.CompanyId is Guid resolvedCompanyId)
            {
                Navigation.NavigateTo(Navigation.GetUriWithQueryParameter(FinanceRoutes.CompanyIdQueryKey, resolvedCompanyId), replace: true);
            }
        }
        catch (OnboardingApiException ex)
        {
            if (read != contextVersion || location != Navigation.Uri) return;
            ErrorMessage = ex.Message;
            CurrentUserContext = null;
            AccessState = FinanceAccessState.Forbidden("Finance is unavailable while the active company context cannot be resolved.", "FinanceAccessContextUnavailable");
        }
        finally { if (read == contextVersion) IsLoading = false; }
    }
}
