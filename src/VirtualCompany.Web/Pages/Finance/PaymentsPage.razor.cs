using System.Globalization;
using Microsoft.AspNetCore.Components;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages.Finance;

public partial class PaymentsPage : FinancePageBase
{
    [Inject] private FinanceApiClient FinanceApiClient { get; set; } = default!;

    [Parameter]
    public Guid? PaymentId { get; set; }

    [SupplyParameterFromQuery(Name = "type")]
    public string? Type { get; set; }

    private IReadOnlyList<FinancePaymentResponse> Payments { get; set; } = [];
    private FinancePaymentResponse? SelectedPayment { get; set; }
    private bool IsListLoading { get; set; }
    private bool IsDetailLoading { get; set; }
    private string? ListErrorMessage { get; set; }
    private string? DetailErrorMessage { get; set; }

    private bool IsListEmpty => !IsListLoading && string.IsNullOrWhiteSpace(ListErrorMessage) && Payments.Count == 0;
    private string? TypeFilterValue => NormalizeOptionalText(Type);
    private string ClearFiltersHref => BuildFinancePath(FinanceRoutes.WithCompanyContext(FinanceRoutes.Payments, AccessState.CompanyId));
    private string LauraHref => AccessState.CompanyId is Guid companyId ? $"/agents?companyId={companyId:D}&agent=Laura" : "/agents";
    private IReadOnlyList<PaymentListItemViewModel> PaymentItems =>
        Payments.Select(payment => ToListItem(payment, PaymentId == payment.Id)).ToList();
    private PaymentDetailViewModel? SelectedPaymentDisplay =>
        SelectedPayment is null ? null : ToDetailViewModel(SelectedPayment);

    protected override async Task OnParametersSetAsync()
    {
        await base.OnParametersSetAsync();

        Payments = [];
        SelectedPayment = null;
        ListErrorMessage = null;
        DetailErrorMessage = null;

        if (!AccessState.IsAllowed || AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        await LoadPaymentsAsync(companyId);

        if (PaymentId is Guid paymentId)
        {
            await LoadDetailAsync(companyId, paymentId);
        }
    }

    private async Task ReloadAsync()
    {
        if (AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        await LoadPaymentsAsync(companyId);
        if (PaymentId is Guid paymentId)
        {
            await LoadDetailAsync(companyId, paymentId);
        }
    }

    private async Task LoadPaymentsAsync(Guid companyId)
    {
        IsListLoading = true;
        ListErrorMessage = null;

        try
        {
            Payments = await FinanceApiClient.GetPaymentsAsync(companyId, TypeFilterValue, 200, sourceFilter: OperationalSource);
        }
        catch (FinanceApiException ex)
        {
            Payments = [];
            ListErrorMessage = ex.Message;
        }
        finally
        {
            IsListLoading = false;
        }
    }

    private async Task LoadDetailAsync(Guid companyId, Guid paymentId)
    {
        IsDetailLoading = true;
        DetailErrorMessage = null;

        try
        {
            SelectedPayment = await FinanceApiClient.GetPaymentDetailAsync(companyId, paymentId, sourceFilter: OperationalSource);
            if (SelectedPayment is null)
            {
                DetailErrorMessage = FinanceText["TheSelectedPaymentCouldNotBeFound"].Value;
            }
        }
        catch (FinanceApiException ex)
        {
            SelectedPayment = null;
            DetailErrorMessage = ex.Message;
        }
        finally
        {
            IsDetailLoading = false;
        }
    }

    private string BuildPaymentHref(Guid paymentId)
    {
        var path = FinanceRoutes.BuildPaymentDetailPath(paymentId, null);
        var query = new List<string> { $"{FinanceRoutes.CompanyIdQueryKey}={AccessState.CompanyId}" };
        if (!string.IsNullOrWhiteSpace(TypeFilterValue))
        {
            query.Add($"type={Uri.EscapeDataString(TypeFilterValue)}");
        }

        return BuildFinancePath($"{path}?{string.Join("&", query)}");
    }

    private bool IsTypeSelected(string option) =>
        string.Equals(TypeFilterValue, option, StringComparison.OrdinalIgnoreCase);

    private string? NormalizeOptionalText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Replace(' ', '_').Replace('-', '_').ToLowerInvariant();

    private string FormatCurrency(decimal amount, string currency) => LocalMoney.Format(amount, currency);

    private string FormatFriendlyDate(DateTime value) =>
        value == default ? FinanceText["ReportingChartNotAvailable"].Value : LocalDateTime.Date(DateOnly.FromDateTime(value));

    private string FormatLabel(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? FinanceText["ReportingChartNotAvailable"].Value
            : string.Join(" ", value.Trim().Replace("-", "_", StringComparison.Ordinal).Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .ToLowerInvariant() is { } normalized
                ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(normalized)
                : FinanceText["ReportingChartNotAvailable"].Value;

    private string FormatPaymentMethod(string? value)
    {
        var normalized = NormalizeOptionalText(value);
        return normalized switch
        {
            "ach" => "ACH",
            "bank_transfer" => FinanceText["BankTransfer"].Value,
            "card" => FinanceText["Card"].Value,
            "wire" or "wire_transfer" => FinanceText["WireTransfer"].Value,
            null => FinanceText["ReportingChartNotAvailable"].Value,
            _ => FormatLabel(normalized)
        };
    }

    private PaymentStatusPresentation ResolveStatusPresentation(string? status)
    {
        var normalized = NormalizeOptionalText(status) ?? string.Empty;
        return normalized switch
        {
            "completed" or "paid" or "settled" => new(FinanceText["ReportingStatus_completed"].Value, "success"),
            "pending" or "processing" or "scheduled" => new(FinanceText["Pending"].Value, "warning"),
            "failed" or "cancelled" or "rejected" => new(FinanceText["AuditPackagesUiFailed"].Value, "danger"),
            _ => new(string.IsNullOrWhiteSpace(status) ? FinanceText["Unknown"].Value : FormatLabel(status), "neutral")
        };
    }

    private PaymentTypePresentation ResolveTypePresentation(string? paymentType)
    {
        var normalized = NormalizeOptionalText(paymentType) ?? string.Empty;
        return normalized switch
        {
            "incoming" => new(FinanceText["Incoming"].Value, "success", "+"),
            "outgoing" => new(FinanceText["Outgoing"].Value, "warning", "-"),
            _ => new(string.IsNullOrWhiteSpace(paymentType) ? FinanceText["AdvancedPayment"].Value : FormatLabel(paymentType), "neutral", "?")
        };
    }

    private PaymentListItemViewModel ToListItem(FinancePaymentResponse payment, bool isSelected)
    {
        var status = ResolveStatusPresentation(payment.Status);
        var type = ResolveTypePresentation(payment.PaymentType);
        var method = FormatPaymentMethod(payment.Method);
        var reference = string.IsNullOrWhiteSpace(payment.CounterpartyReference) ? FinanceText["AdvancedPayment"].Value : payment.CounterpartyReference;

        return new PaymentListItemViewModel(
            payment.Id,
            reference,
            method,
            FormatFriendlyDate(payment.PaymentDate),
            FormatCurrency(payment.Amount, payment.Currency),
            status.Label,
            status.Tone,
            type.Label,
            type.Tone,
            type.IconText,
            isSelected);
    }

    private PaymentDetailViewModel ToDetailViewModel(FinancePaymentResponse payment)
    {
        var status = ResolveStatusPresentation(payment.Status);
        var type = ResolveTypePresentation(payment.PaymentType);
        var reference = string.IsNullOrWhiteSpace(payment.CounterpartyReference) ? FinanceText["AdvancedPayment"].Value : payment.CounterpartyReference;

        return new PaymentDetailViewModel(
            reference,
            type.Label,
            FormatCurrency(payment.Amount, payment.Currency),
            status.Label,
            status.Tone,
            FormatPaymentMethod(payment.Method),
            FormatFriendlyDate(payment.PaymentDate));
    }

    private sealed record PaymentStatusPresentation(string Label, string Tone);

    private sealed record PaymentTypePresentation(string Label, string Tone, string IconText);

    private sealed record PaymentListItemViewModel(
        Guid Id,
        string Reference,
        string MethodLabel,
        string DisplayDate,
        string DisplayAmount,
        string StatusLabel,
        string StatusTone,
        string TypeLabel,
        string IconTone,
        string IconText,
        bool IsSelected);

    private sealed record PaymentDetailViewModel(
        string Reference,
        string PaymentTypeLabel,
        string DisplayAmount,
        string StatusLabel,
        string StatusTone,
        string MethodLabel,
        string DisplayDate);
}
