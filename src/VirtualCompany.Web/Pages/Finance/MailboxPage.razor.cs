using System.Globalization;
using Microsoft.AspNetCore.Components;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages.Finance;

public partial class MailboxPage : FinancePageBase
{
    [Inject] private FinanceApiClient FinanceApiClient { get; set; } = default!;

    [SupplyParameterFromQuery(Name = "mailboxConnection")]
    public string? MailboxConnectionResult { get; set; }

    [SupplyParameterFromQuery(Name = "mailboxMessage")]
    public string? MailboxConnectionMessage { get; set; }

    private MailboxConnectionStatusResponse? Status { get; set; }
    private MailboxProviderAvailabilityResponse? ProviderAvailability { get; set; }
    private IReadOnlyList<MailboxScannedMessageResponse> ScannedMessages { get; set; } = [];
    private MailboxScannedMessageResponse? SelectedMessage { get; set; }
    private bool IsStatusLoading { get; set; }
    private bool IsMessagesLoading { get; set; }
    private bool IsScanInFlight { get; set; }
    private string? StatusErrorMessage { get; set; }
    private string? MessagesErrorMessage { get; set; }
    private string? ActionMessage { get; set; }
    private string? ActionErrorMessage { get; set; }
    private string? ProviderSetupMessage { get; set; }

    private bool IsActionBusy => IsScanInFlight;
    private bool CanScan => Status?.IsConnected == true;
    private bool IsScanDisabled => !CanScan || IsActionBusy || IsStatusLoading;

    private string ConnectionStatusLabel =>
        Status is null || string.IsNullOrWhiteSpace(Status.ConnectionStatus)
            ? FinanceText["NotConnected"].Value
            : FormatConnectionStatus(Status.ConnectionStatus);

    private string ConnectionBadgeClass =>
        Status?.IsConnected == true
            ? "badge text-bg-success"
            : Status?.ConnectionStatus is "failed" or "token_expired" or "revoked"
                ? "badge text-bg-danger"
                : "badge text-bg-light";

    private string ProviderLabel => FormatProvider(Status?.Provider);
    private string GmailProviderStatus => GetProviderAvailabilityLabel(ProviderAvailability?.Gmail);
    private string Microsoft365ProviderStatus => GetProviderAvailabilityLabel(ProviderAvailability?.Microsoft365);

    private string MailboxLabel =>
        string.IsNullOrWhiteSpace(Status?.EmailAddress)
            ? FinanceText["NoMailboxConnected"].Value
            : string.IsNullOrWhiteSpace(Status.DisplayName) || string.Equals(Status.DisplayName, Status.EmailAddress, StringComparison.OrdinalIgnoreCase)
                ? Status.EmailAddress!
                : $"{Status.DisplayName} ({Status.EmailAddress})";

    protected override async Task OnParametersSetAsync()
    {
        await base.OnParametersSetAsync();

        Status = null;
        ProviderAvailability = null;
        ScannedMessages = [];
        SelectedMessage = null;
        StatusErrorMessage = null;
        MessagesErrorMessage = null;
        ApplyMailboxConnectionResult();
        ProviderSetupMessage = null;

        if (!AccessState.IsAllowed || AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        await LoadStatusAndProvidersAsync(companyId);
    }

    private async Task ReloadAsync()
    {
        ActionMessage = null;
        ActionErrorMessage = null;
        ProviderSetupMessage = null;

        if (AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        await LoadStatusAndProvidersAsync(companyId);
    }

    private async Task LoadStatusAndProvidersAsync(Guid companyId)
    {
        IsStatusLoading = true;
        StatusErrorMessage = null;

        try
        {
            Status = await FinanceApiClient.GetMailboxConnectionStatusAsync(companyId);
            ProviderAvailability = await FinanceApiClient.GetMailboxProviderAvailabilityAsync(companyId);
            await LoadScannedMessagesAsync(companyId);
        }
        catch (FinanceApiException ex)
        {
            Status = null;
            ProviderAvailability = null;
            ScannedMessages = [];
            SelectedMessage = null;
            StatusErrorMessage = ex.Message;
        }
        finally
        {
            IsStatusLoading = false;
        }
    }

    private async Task LoadScannedMessagesAsync(Guid companyId)
    {
        IsMessagesLoading = true;
        MessagesErrorMessage = null;

        try
        {
            ScannedMessages = await FinanceApiClient.GetMailboxScannedMessagesAsync(companyId);
            SelectedMessage = SelectedMessage is null
                ? ScannedMessages.FirstOrDefault()
                : ScannedMessages.FirstOrDefault(message => message.Id == SelectedMessage.Id) ?? ScannedMessages.FirstOrDefault();
        }
        catch (FinanceApiException ex)
        {
            ScannedMessages = [];
            SelectedMessage = null;
            MessagesErrorMessage = ex.Message;
        }
        finally
        {
            IsMessagesLoading = false;
        }
    }

    private void SelectMessage(MailboxScannedMessageResponse message)
    {
        SelectedMessage = message;
    }

    private string BuildBillReviewHref(Guid billId) =>
        FinanceRoutes.BuildBillInboxDetailPath(billId, AccessState.CompanyId);

    private string BuildSubscriptionProposalHref(Guid proposalId) =>
        FinanceRoutes.BuildSupplierSubscriptionProposalPath(proposalId, AccessState.CompanyId);

    private string BuildAgentMailboxSettingsHref() =>
        AccessState.CompanyId is Guid companyId
            ? $"/agents/manage?companyId={companyId}#agent-access-configuration"
            : "/agents/manage#agent-access-configuration";

    private async Task TriggerScanAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || !CanScan)
        {
            return;
        }

        IsScanInFlight = true;
        ActionMessage = null;
        ActionErrorMessage = null;
        ProviderSetupMessage = null;

        try
        {
            var result = await FinanceApiClient.TriggerManualMailboxScanAsync(companyId);
            ActionMessage = string.Equals(result.Status, "completed", StringComparison.OrdinalIgnoreCase)
                ? FinanceText["ScanCompletedMessagesScanned0CandidatesDetected", result.ScannedMessageCount, result.DetectedCandidateCount].Value
                : FinanceText["MailboxScanStartedRefreshThisPageTo"].Value;
            await LoadStatusAndProvidersAsync(companyId);
        }
        catch (FinanceApiException ex)
        {
            ActionErrorMessage = ex.Message;
        }
        finally
        {
            IsScanInFlight = false;
        }
    }

    private void ApplyMailboxConnectionResult()
    {
        ActionMessage = null;
        ActionErrorMessage = null;

        if (string.IsNullOrWhiteSpace(MailboxConnectionResult))
        {
            return;
        }

        switch (MailboxConnectionResult.Trim().ToLowerInvariant())
        {
            case "connected":
                ActionMessage = FinanceText["MailboxConnectedLauraIsScanningTheInbox"].Value;
                break;
            case "denied":
                ActionErrorMessage = FinanceText["MailboxConnectionWasCancelledBeforeAccessWas"].Value;
                break;
            case "failed":
                ActionErrorMessage = string.IsNullOrWhiteSpace(MailboxConnectionMessage)
                    ? FinanceText["MailboxConnectionFailedTryConnectingAgain"].Value
                    : FinanceText["MailboxConnectionFailed0", MailboxConnectionMessage].Value;
                break;
        }
    }

    private string GetProviderAvailabilityLabel(MailboxProviderAvailability? availability) =>
        availability?.IsConfigured == true ? FinanceText["ReadyForUsers"].Value : FinanceText["AdminSetupRequired"].Value;

    private static string GetProviderAvailabilityBadgeClass(MailboxProviderAvailability? availability) =>
        availability?.IsConfigured == true ? "badge text-bg-success" : "badge text-bg-warning";

    private string FormatProvider(string? provider) => provider switch
    {
        "gmail" => "Gmail",
        "microsoft365" => "Microsoft 365",
        _ => FinanceText["NotConnected"].Value
    };

    private string FormatConnectionStatus(string status) =>
        string.Join(" ", status.Replace("-", "_", StringComparison.Ordinal).Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private string FormatDateTime(DateTime? value) =>
        LocalDateTime.Optional(value, empty: FinanceText["NotAvailable"]);

    private string FormatSender(MailboxScannedMessageResponse message)
    {
        if (!string.IsNullOrWhiteSpace(message.FromDisplayName) && !string.IsNullOrWhiteSpace(message.FromAddress))
        {
            return $"{message.FromDisplayName} <{message.FromAddress}>";
        }

        return !string.IsNullOrWhiteSpace(message.FromDisplayName)
            ? message.FromDisplayName!
            : string.IsNullOrWhiteSpace(message.FromAddress) ? FinanceText["UnknownSender"].Value : message.FromAddress!;
    }

    private string FormatMailboxCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return FinanceText["ReportingChartNotAvailable"].Value;
        }

        return string.Join(
            " ",
            value.Replace("-", "_", StringComparison.Ordinal)
                .Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(part)));
    }

    private string FormatRules(IReadOnlyCollection<string> rules) =>
        rules.Count == 0 ? FinanceText["ReportingChartNotAvailable"].Value : string.Join(", ", rules.Select(FormatMailboxCode));

    private string FormatAttachments(IReadOnlyCollection<MailboxScannedAttachmentResponse> attachments) =>
        attachments.Count == 0
            ? FinanceText["None"].Value
            : string.Join(", ", attachments.Select(attachment => string.IsNullOrWhiteSpace(attachment.FileName) ? FinanceText["UnnamedAttachment"].Value : attachment.FileName));

    private static bool IsCandidate(MailboxScannedMessageResponse message) =>
        string.Equals(message.CandidateDecision, "candidate", StringComparison.OrdinalIgnoreCase);

    private string FormatDecisionLabel(MailboxScannedMessageResponse message) =>
        IsCandidate(message) ? FinanceText["Candidate"].Value : FinanceText["NotABill"].Value;

    private static string GetDecisionBadgeClass(MailboxScannedMessageResponse message) =>
        IsCandidate(message) ? "badge text-bg-success" : "badge text-bg-light";
}
