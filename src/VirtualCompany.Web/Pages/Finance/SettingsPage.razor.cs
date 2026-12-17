using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.JSInterop;
using VirtualCompany.Shared;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages.Finance;

public partial class SettingsPage : FinancePageBase, IDisposable
{
    private const string DefaultIntegrationProviderKey = "fortnox";

    [Inject] private FinanceApiClient FinanceApiClient { get; set; } = default!;
    [Parameter] public string? ProviderKey { get; set; }

    private FinanceEmailSettingsResponse? Settings { get; set; }
    private bool IsSettingsLoading { get; set; }
    private bool IsSaving { get; set; }
    private string? SettingsErrorMessage { get; set; }
    private string? SaveErrorMessage { get; set; }
    private string? SuccessMessage { get; set; }
    private string GmailClientId { get; set; } = string.Empty;
    private string GmailClientSecret { get; set; } = string.Empty;
    private string Microsoft365ClientId { get; set; } = string.Empty;
    private string Microsoft365ClientSecret { get; set; } = string.Empty;
    private List<FinanceIntegrationProviderResponse> FinanceIntegrationProviders { get; set; } = [];
    private FinanceIntegrationProviderResponse? SelectedFinanceIntegrationProvider { get; set; }
    private FinanceIntegrationConnectionStatusResponse? FinanceIntegrationStatus { get; set; }
    private FinanceIntegrationSyncHistoryResponse? FinanceIntegrationHistory { get; set; }
    private bool IsFinanceIntegrationLoading { get; set; }
    private bool IsFinanceIntegrationConnecting { get; set; }
    private bool IsFinanceIntegrationSyncing { get; set; }
    private bool IsFinanceIntegrationDisconnecting { get; set; }
    private bool IsFinanceIntegrationHistoryLoading { get; set; }
    private bool ShowFinanceIntegrationHistory { get; set; } = true;
    private string? FinanceIntegrationErrorMessage { get; set; }
    private string? FinanceIntegrationActionErrorMessage { get; set; }
    private string? FinanceIntegrationSuccessMessage { get; set; }
    private string? FinanceIntegrationHistoryErrorMessage { get; set; }
    private string? LoadedSettingsRoute { get; set; }

    private bool IsBusy => IsSettingsLoading || IsSaving;
    private bool IsFinanceIntegrationBusy => IsFinanceIntegrationLoading || IsFinanceIntegrationConnecting || IsFinanceIntegrationSyncing || IsFinanceIntegrationDisconnecting;
    private bool IsFormDisabled => IsBusy || Settings?.IsWritable != true;
    private bool CanManageFinanceIntegrations => FinanceAccess.CanManageFinanceIntegrations(AccessState.MembershipRole);
    private string EmailSettingsHref => FinanceRoutes.WithCompanyContext(FinanceRoutes.EmailProviderSettings, AccessState.CompanyId);
    private string IntegrationSettingsHref => FinanceRoutes.BuildFinanceIntegrationSettingsPath(SelectedProviderKey, AccessState.CompanyId);
    private string MailboxHref => FinanceRoutes.WithCompanyContext(FinanceRoutes.Mailbox, AccessState.CompanyId);
    private bool IsIntegrationSettingsRoute => Navigation.ToBaseRelativePath(Navigation.Uri).StartsWith("finance/settings/integrations/", StringComparison.OrdinalIgnoreCase);
    private bool IsSystemEmailProviderRoute => Navigation.ToBaseRelativePath(Navigation.Uri).StartsWith("system/admin/integrations/email-providers", StringComparison.OrdinalIgnoreCase);
    private string SettingsArea => IsSystemEmailProviderRoute ? "SystemAdmin" : "Finance";
    private string SettingsPageTitle => IsSystemEmailProviderRoute ? FinanceText["EmailIntegrationSettings"] : FinanceText["FinanceSettings"];
    private string SettingsPageDescription => IsSystemEmailProviderRoute
        ? FinanceText["EmailIntegrationSettingsDescription"]
        : FinanceText["FinanceSettingsDescription"];
    private string SelectedProviderKey => string.IsNullOrWhiteSpace(ProviderKey) ? DefaultIntegrationProviderKey : ProviderKey.Trim();
    private string SelectedProviderDisplayName => SelectedFinanceIntegrationProvider?.DisplayName ?? FormatProviderName(SelectedProviderKey);
    private bool IsXero => string.Equals(SelectedProviderKey, "xero", StringComparison.OrdinalIgnoreCase);
    private bool IsSpiris => string.Equals(SelectedProviderKey, "spiris", StringComparison.OrdinalIgnoreCase);
    private string LastFailureSummary => FortnoxIntegrationDisplayMapper.FormatSafeText(FinanceIntegrationStatus?.LastErrorSummary, FinanceText["NoRecentSyncIssues"].Value);

    protected override void OnInitialized()
    {
        Navigation.LocationChanged += OnLocationChanged;
    }

    protected override async Task OnParametersSetAsync()
    {
        await base.OnParametersSetAsync();

        await LoadCurrentSettingsSectionAsync(forceReload: true);
    }

    private async void OnLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        await InvokeAsync(async () =>
        {
            var route = GetSettingsRoute(args.Location);
            if (!IsOwnedSettingsRoute(route))
            {
                return;
            }

            if (string.Equals(route, LoadedSettingsRoute, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            await LoadCurrentSettingsSectionAsync(forceReload: true);
            StateHasChanged();
        });
    }

    private async Task LoadCurrentSettingsSectionAsync(bool forceReload)
    {
        var route = GetCurrentSettingsRoute();
        if (!forceReload && string.Equals(route, LoadedSettingsRoute, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        LoadedSettingsRoute = route;
        Settings = null;
        SettingsErrorMessage = null;
        SaveErrorMessage = null;
        SuccessMessage = null;
        GmailClientSecret = string.Empty;
        Microsoft365ClientSecret = string.Empty;
        FinanceIntegrationStatus = null;
        FinanceIntegrationProviders = [];
        SelectedFinanceIntegrationProvider = null;
        FinanceIntegrationSuccessMessage = null;
        FinanceIntegrationActionErrorMessage = null;
        FinanceIntegrationHistory = null;
        ShowFinanceIntegrationHistory = true;
        FinanceIntegrationHistoryErrorMessage = null;

        if (!AccessState.IsAllowed || AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        if (IsIntegrationSettingsRoute)
        {
            await LoadFinanceIntegrationStatusAsync(companyId);
        }
        else if (IsSystemEmailProviderRoute)
        {
            await LoadSettingsAsync(companyId);
        }
        else
        {
            Navigation.NavigateTo(
                FinanceRoutes.WithCompanyContext(FinanceRoutes.EmailProviderSettings, companyId),
                replace: true);
        }
    }

    private string BuildAgentMailboxSettingsHref() =>
        AccessState.CompanyId is Guid companyId
            ? $"/agents/manage?companyId={companyId}#agent-access-configuration"
            : "/agents/manage#agent-access-configuration";

    private string GetCurrentSettingsRoute()
        => GetSettingsRoute(Navigation.Uri);

    private string GetSettingsRoute(string uri)
    {
        var relativePath = Navigation.ToBaseRelativePath(uri);
        var queryIndex = relativePath.IndexOf('?', StringComparison.Ordinal);
        return queryIndex >= 0 ? relativePath[..queryIndex] : relativePath;
    }

    internal static bool IsOwnedSettingsRoute(string route) =>
        string.Equals(route, "finance/settings", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(route, "finance/settings/email-settings", StringComparison.OrdinalIgnoreCase) ||
        route.StartsWith("finance/settings/integrations/", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(route, "system/admin/integrations/email-providers", StringComparison.OrdinalIgnoreCase);

    private async Task ReloadAsync()
    {
        SaveErrorMessage = null;
        SuccessMessage = null;

        if (AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        await LoadSettingsAsync(companyId);
    }

    private async Task LoadSettingsAsync(Guid companyId)
    {
        IsSettingsLoading = true;
        SettingsErrorMessage = null;

        try
        {
            Settings = await FinanceApiClient.GetEmailSettingsAsync(companyId);
            GmailClientId = Settings.Gmail.ClientId;
            Microsoft365ClientId = Settings.Microsoft365.ClientId;
            GmailClientSecret = string.Empty;
            Microsoft365ClientSecret = string.Empty;
        }
        catch (FinanceApiException ex)
        {
            Settings = null;
            SettingsErrorMessage = ex.Message;
        }
        finally
        {
            IsSettingsLoading = false;
        }
    }

    private async Task SaveAsync()
    {
        if (AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        IsSaving = true;
        SaveErrorMessage = null;
        SuccessMessage = null;

        try
        {
            Settings = await FinanceApiClient.UpdateEmailSettingsAsync(
                companyId,
                new UpdateFinanceEmailSettingsRequest
                {
                    Gmail = new UpdateFinanceEmailProviderSettingsRequest
                    {
                        ClientId = GmailClientId,
                        ClientSecret = GmailClientSecret
                    },
                    Microsoft365 = new UpdateFinanceEmailProviderSettingsRequest
                    {
                        ClientId = Microsoft365ClientId,
                        ClientSecret = Microsoft365ClientSecret
                    }
                });

            GmailClientId = Settings.Gmail.ClientId;
            Microsoft365ClientId = Settings.Microsoft365.ClientId;
            GmailClientSecret = string.Empty;
            Microsoft365ClientSecret = string.Empty;
            SuccessMessage = Settings.RequiresRestart
                ? FinanceText["EmailSettingsSavedRestartTheAPIBefore"].Value
                : FinanceText["EmailSettingsSavedYouCanConnectA"].Value;
        }
        catch (FinanceApiException ex)
        {
            SaveErrorMessage = ex.Message;
        }
        finally
        {
            IsSaving = false;
        }
    }

    private async Task ReloadFinanceIntegrationsAsync()
    {
        FinanceIntegrationActionErrorMessage = null;
        FinanceIntegrationSuccessMessage = null;

        if (AccessState.CompanyId is Guid companyId)
        {
            await LoadFinanceIntegrationStatusAsync(companyId);
        }
    }

    private async Task LoadFinanceIntegrationStatusAsync(Guid companyId)
    {
        var key = SelectedProviderKey;
        IsFinanceIntegrationLoading = true;
        FinanceIntegrationErrorMessage = null;

        try
        {
            var providers = await FinanceApiClient.GetFinanceIntegrationProvidersAsync(companyId);
            var selected = providers.FirstOrDefault(p => string.Equals(p.ProviderKey, key, StringComparison.OrdinalIgnoreCase));
            var status = selected?.Status ?? await FinanceApiClient.GetFinanceIntegrationStatusAsync(companyId, key);
            if (!IsCurrentIntegration(companyId, key)) return;
            FinanceIntegrationProviders = providers;
            FinanceIntegrationStatus = status;
            SelectedFinanceIntegrationProvider = selected ?? new FinanceIntegrationProviderResponse
            {
                ProviderKey = key,
                DisplayName = FormatProviderName(key),
                Status = status
            };

            ApplyFinanceIntegrationCallbackMessage();

            if (ShowFinanceIntegrationHistory)
            {
                await LoadFinanceIntegrationHistoryAsync(companyId, surfaceErrors: false);
            }
        }
        catch (FinanceApiException ex)
        {
            if (!IsCurrentIntegration(companyId, key)) return;
            FinanceIntegrationStatus = null;
            FinanceIntegrationErrorMessage = FortnoxIntegrationDisplayMapper.FormatSafeText(ex.Message, FinanceText["FinancialIntegrationsAreUnavailablePleaseTryAgain"].Value);
        }
        finally
        {
            if (IsCurrentIntegration(companyId, key)) IsFinanceIntegrationLoading = false;
        }
    }

    private async Task ConnectFinanceIntegrationAsync() => await StartFinanceIntegrationOAuthAsync(reconnect: false);

    private async Task ReconnectFinanceIntegrationAsync() => await StartFinanceIntegrationOAuthAsync(reconnect: true);

    private async Task StartFinanceIntegrationOAuthAsync(bool reconnect)
    {
        if (!CanManageFinanceIntegrations || AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        IsFinanceIntegrationConnecting = true;
        FinanceIntegrationActionErrorMessage = null;
        FinanceIntegrationSuccessMessage = null;
        FinanceIntegrationStatus = CreateOptimisticStatus("pending");

        try
        {
            if (IsXero || IsSpiris)
            {
                await using var module = await IntegrationBrowser.InvokeAsync<IJSObjectReference>("import", "./js/finance-connection.js");
                await module.InvokeVoidAsync("rememberCompany", SelectedProviderKey.ToLowerInvariant(), companyId);
            }
            var returnUri = IsXero || IsSpiris ? null : Navigation.ToAbsoluteUri(IntegrationSettingsHref).ToString();
            var response = await FinanceApiClient.StartFinanceIntegrationConnectionAsync(companyId, SelectedProviderKey, returnUri, reconnect);
            Navigation.NavigateTo(response.AuthorizationUrl, forceLoad: true);
        }
        catch (Exception ex) when (ex is FinanceApiException or JSException)
        {
            FinanceIntegrationActionErrorMessage = ex is FinanceApiException
                ? FortnoxIntegrationDisplayMapper.FormatSafeText(ex.Message, FinanceText["ProviderConnectFailed", SelectedProviderDisplayName])
                : FinanceText["ProviderConnectFailed", SelectedProviderDisplayName];
            await RefreshFinanceIntegrationStateAsync(companyId);
        }
        finally
        {
            IsFinanceIntegrationConnecting = false;
        }
    }

    private async Task SyncFinanceIntegrationAsync()
    {
        if (!CanManageFinanceIntegrations || AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        if (FinanceIntegrationState is not "connected" and not "syncing" ||
            FinanceIntegrationStatus?.ConnectionId is null)
        {
            FinanceIntegrationActionErrorMessage = FinanceText["ProviderConnectBeforeSync", SelectedProviderDisplayName];
            await RefreshFinanceIntegrationStateAsync(companyId);
            return;
        }

        IsFinanceIntegrationSyncing = true;
        FinanceIntegrationActionErrorMessage = null;
        FinanceIntegrationSuccessMessage = null;

        try
        {
            var result = await FinanceApiClient.SyncFinanceIntegrationNowAsync(companyId, SelectedProviderKey, FinanceIntegrationStatus?.ConnectionId);
            if (result.Errors > 0 || result.Status is "failed" or "partial")
                FinanceIntegrationActionErrorMessage = FinanceText["ProviderSyncFailed"];
            else
                FinanceIntegrationSuccessMessage = FinanceText["ProviderSyncCounts", result.Created, result.Updated, result.Skipped];
            await RefreshFinanceIntegrationStateAsync(companyId);
        }
        catch (FinanceApiException ex)
        {
            FinanceIntegrationActionErrorMessage = FortnoxIntegrationDisplayMapper.FormatSafeText(ex.Message, FinanceText["SyncFailedReviewTheLatestSyncHistory"].Value);
            await RefreshFinanceIntegrationStateAsync(companyId);
        }
        finally
        {
            IsFinanceIntegrationSyncing = false;
        }
    }

    private async Task DisconnectFinanceIntegrationAsync()
    {
        if (!CanManageFinanceIntegrations || AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        IsFinanceIntegrationDisconnecting = true;
        FinanceIntegrationActionErrorMessage = null;
        FinanceIntegrationSuccessMessage = null;
        FinanceIntegrationStatus = CreateOptimisticStatus("disconnected");

        try
        {
            var result = await FinanceApiClient.DisconnectFinanceIntegrationAsync(companyId, SelectedProviderKey);
            FinanceIntegrationSuccessMessage = FinanceText["ProviderDisconnected", SelectedProviderDisplayName];
            await RefreshFinanceIntegrationStateAsync(companyId);
        }
        catch (FinanceApiException ex)
        {
            FinanceIntegrationActionErrorMessage = FortnoxIntegrationDisplayMapper.FormatSafeText(ex.Message, FinanceText["ProviderDisconnectFailed", SelectedProviderDisplayName]);
            await RefreshFinanceIntegrationStateAsync(companyId);
        }
        finally
        {
            IsFinanceIntegrationDisconnecting = false;
        }
    }

    private async Task ToggleFinanceIntegrationHistoryAsync()
    {
        ShowFinanceIntegrationHistory = !ShowFinanceIntegrationHistory;
        if (ShowFinanceIntegrationHistory && FinanceIntegrationHistory is null)
        {
            await LoadFinanceIntegrationHistoryAsync();
        }
    }

    private async Task LoadFinanceIntegrationHistoryAsync()
    {
        if (AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        await LoadFinanceIntegrationHistoryAsync(companyId, surfaceErrors: true);
    }

    private Task RefreshFinanceIntegrationStateAsync(Guid companyId) =>
        LoadFinanceIntegrationStatusAsync(companyId);

    private bool IsCurrentIntegration(Guid companyId, string providerKey) => AccessState.CompanyId == companyId &&
        string.Equals(SelectedProviderKey, providerKey, StringComparison.OrdinalIgnoreCase) && IsIntegrationSettingsRoute;

    private async Task LoadFinanceIntegrationHistoryAsync(Guid companyId, bool surfaceErrors)
    {
        var key = SelectedProviderKey;
        IsFinanceIntegrationHistoryLoading = true;
        FinanceIntegrationHistoryErrorMessage = null;
        try
        {
            var history = await FinanceApiClient.GetFinanceIntegrationSyncHistoryAsync(companyId, key);
            if (IsCurrentIntegration(companyId, key)) FinanceIntegrationHistory = history;
        }
        catch (FinanceApiException ex)
        {
            if (!IsCurrentIntegration(companyId, key)) return;
            FinanceIntegrationHistory = null;
            FinanceIntegrationHistoryErrorMessage = FortnoxIntegrationDisplayMapper.FormatSafeText(ex.Message, FinanceText["SyncHistoryIsUnavailablePleaseTryAgain"].Value);
            if (surfaceErrors)
            {
                FinanceIntegrationErrorMessage = FortnoxIntegrationDisplayMapper.FormatSafeText(ex.Message, FinanceText["FinancialIntegrationsAreUnavailablePleaseTryAgain"].Value);
            }
        }
        finally
        {
            if (IsCurrentIntegration(companyId, key)) IsFinanceIntegrationHistoryLoading = false;
        }
    }

    private FinanceIntegrationConnectionStatusResponse CreateOptimisticStatus(string connectionStatus) =>
        new()
        {
            ProviderKey = SelectedProviderKey,
            IsConnected = string.Equals(connectionStatus, "connected", StringComparison.OrdinalIgnoreCase),
            ConnectionId = FinanceIntegrationStatus?.ConnectionId,
            ConnectionStatus = connectionStatus,
            ConnectedAtUtc = FinanceIntegrationStatus?.ConnectedAtUtc,
            LastSuccessfulSyncUtc = FinanceIntegrationStatus?.LastSuccessfulSyncUtc,
            LastErrorSummary = FinanceIntegrationStatus?.LastErrorSummary
        };

    private void ApplyFinanceIntegrationCallbackMessage()
    {
        var uri = Navigation.ToAbsoluteUri(Navigation.Uri);
        var query = QueryHelpers.ParseQuery(uri.Query);
        if ((query.TryGetValue("integrationConnection", out var state) ||
             query.TryGetValue("fortnoxConnection", out state)) &&
            string.Equals(state, "connected", StringComparison.OrdinalIgnoreCase))
        {
            FinanceIntegrationSuccessMessage = FinanceText["ProviderIsConnected", SelectedProviderDisplayName];
        }
        else if (query.TryGetValue("integrationMessage", out var message) ||
                 query.TryGetValue("fortnoxMessage", out message))
        {
            FinanceIntegrationActionErrorMessage = FortnoxIntegrationDisplayMapper.FormatSafeText(message.ToString(), FinanceText["FinanceIntegrationAuthorizationCouldNotBeCompleted"].Value);
        }
    }

    private string GetProviderStatus(FinanceEmailProviderSettingsResponse? provider) =>
        provider?.IsClientIdConfigured == true && provider.IsClientSecretConfigured
            ? "Configured"
            : FinanceText["MissingSettings"].Value;

    private static string GetProviderBadgeClass(FinanceEmailProviderSettingsResponse? provider) =>
        provider?.IsClientIdConfigured == true && provider.IsClientSecretConfigured
            ? "badge text-bg-success"
            : "badge text-bg-warning";

    private string GetSecretPlaceholder(FinanceEmailProviderSettingsResponse? provider) =>
        provider?.IsClientSecretConfigured == true
            ? FinanceText["AlreadyConfiguredLeaveBlankToKeepExisting"].Value
            : "Required";

    private string FinanceIntegrationState =>
        FortnoxIntegrationDisplayMapper.NormalizeConnectionState(FinanceIntegrationStatus?.ConnectionStatus, IsFinanceIntegrationSyncing);

    private string FinanceIntegrationStateLabel => FinanceText[FinanceIntegrationState switch
    {
        "not_connected" => "NotConnected",
        "connecting" => "ProviderConnectingState",
        "connected" => "Connected",
        "syncing" => "ProviderSyncingState",
        "needs_reconnect" => "ProviderReconnectState",
        _ => "NeedsAttention"
    }];

    private string FinanceIntegrationStateDescription => FinanceIntegrationState switch
    {
        "not_connected" when IsXero => FinanceText["XeroConnectionHelp"],
        "not_connected" when IsSpiris => FinanceText["SpirisImportHelp"],
        "not_connected" => FinanceText["ProviderImportHelp", SelectedProviderDisplayName],
        "connecting" => FinanceText["ProviderAuthorizing", SelectedProviderDisplayName],
        "connected" => FinanceText["ProviderReady", SelectedProviderDisplayName],
        "syncing" => FinanceText["ProviderSyncing", SelectedProviderDisplayName],
        "needs_reconnect" => FinanceText["ProviderAuthorizationRequired", SelectedProviderDisplayName],
        _ => FortnoxIntegrationDisplayMapper.FormatSafeText(FinanceIntegrationStatus?.LastErrorSummary,
            FinanceText["ProviderConnectionIssue", SelectedProviderDisplayName])
    };

    private string FinanceIntegrationConnectionSummary => FinanceIntegrationStatus?.ConnectionId is not null
        ? FinanceIntegrationStateLabel
        : FinanceText["NoAccountingConnectionIsStored"].Value;

    private string FinanceIntegrationBadgeClass =>
        FortnoxIntegrationDisplayMapper.GetConnectionBadgeClass(FinanceIntegrationState);

    private bool ShowConnectAction => FinanceIntegrationState is "not_connected";
    private bool ShowReconnectAction => FinanceIntegrationState is "needs_reconnect" or "error" ||
        IsXero && FinanceIntegrationState == "connecting";
    private bool ShowSyncAction => FinanceIntegrationState is "connected" or "syncing";
    private bool ShowDisconnectAction => FinanceIntegrationStatus?.ConnectionId is not null && FinanceIntegrationState is not "not_connected";
    private bool IsFinanceIntegrationSyncDisabled =>
        IsFinanceIntegrationConnecting ||
        IsFinanceIntegrationDisconnecting ||
        IsFinanceIntegrationSyncing ||
        FinanceIntegrationState is not "connected" and not "syncing" ||
        FinanceIntegrationStatus?.ConnectionId is null;

    private string FinanceIntegrationSyncDisabledReason
    {
        get
        {
            if (IsFinanceIntegrationSyncing)
            {
                return FinanceText["SyncIsAlreadyRunning"].Value;
            }

            if (IsFinanceIntegrationConnecting)
            {
                return FinanceText["ProviderFinishConnect", SelectedProviderDisplayName];
            }

            if (IsFinanceIntegrationDisconnecting)
            {
                return FinanceText["ProviderFinishDisconnect", SelectedProviderDisplayName];
            }

            if (FinanceIntegrationState is not "connected" and not "syncing" ||
                FinanceIntegrationStatus?.ConnectionId is null)
            {
                return FinanceText["ProviderConnectBeforeSync", SelectedProviderDisplayName];
            }

            return FinanceText["ProviderSyncFrom", SelectedProviderDisplayName];
        }
    }

    private string FormatProviderName(string providerKey) =>
        string.IsNullOrWhiteSpace(providerKey)
            ? FinanceText["AccountingSystem"].Value
            : CultureInfo.CurrentCulture.TextInfo.ToTitleCase(providerKey.Replace("-", " ").Replace("_", " "));

    private string FormatDateTime(DateTime? value) =>
        value.HasValue
            ? LocalDateTime.DateTime(value.Value)
            : FinanceText["NotSyncedYet"].Value;

    private string FormatDuration(DateTime startedUtc, DateTime? completedUtc)
    {
        if (!completedUtc.HasValue)
        {
            return FinanceText["StillRunning"].Value;
        }

        var duration = completedUtc.Value - startedUtc;
        if (duration.TotalSeconds < 1)
        {
            return FinanceText["Under1Second"].Value;
        }

        if (duration.TotalMinutes < 1)
        {
            return FinanceText["00Seconds", Math.Round(duration.TotalSeconds)].Value;
        }

        return duration.TotalHours < 1
            ? FinanceText["00Minutes", Math.Round(duration.TotalMinutes)].Value
            : FinanceText["00Hours", duration.TotalHours].Value;
    }

    private string FormatSafeErrorSummary(FinanceIntegrationSyncHistoryItemResponse item) =>
        string.IsNullOrWhiteSpace(item.ErrorSummary)
            ? item.Errors > 0 ? FinanceText["ProviderIssuesCount", item.Errors] : FinanceText["ProviderNoIssues"]
            : FortnoxIntegrationDisplayMapper.FormatSafeText(item.ErrorSummary, FinanceText["ProviderReviewSync"]);

    private string FormatSyncStatus(string? status) => FinanceText[status?.ToLowerInvariant() switch
    {
        "succeeded" or "completed" => "Completed",
        "failed" => "Failed",
        "partial" or "completed_with_errors" or "completed-with-errors" => "ProviderPartial",
        "running" or "in_progress" or "in-progress" => "SandboxRunning",
        "pending" => "ProviderWaiting",
        _ => "NeedsReview"
    }];

    private string FormatEntityType(string type) => type switch
    {
        "accounts" or "bank_accounts" or "bank_balances" => FinanceText["Accounts"],
        "customers" => FinanceText["Customers"],
        "suppliers" => FinanceText["Suppliers"],
        "invoice" or "invoices" or "customer_invoices" => FinanceText["Invoices"],
        "bank_balance" => FinanceText["ProviderBankBalances"],
        "supplier_invoices" or "bills" => FinanceText["ProviderSupplierInvoices"],
        _ => FortnoxIntegrationDisplayMapper.FormatEntityType(type)
    };

    public void Dispose()
    {
        Navigation.LocationChanged -= OnLocationChanged;
    }
}
