using System.Globalization;
using Microsoft.AspNetCore.Components;
using VirtualCompany.Web.Services;
using VirtualCompany.Shared;

namespace VirtualCompany.Web.Pages.Finance;

public partial class TransactionsPage : FinancePageBase
{
    [Inject] private FinanceApiClient FinanceApiClient { get; set; } = default!;

    [Parameter]
    public Guid? TransactionId { get; set; }

    [SupplyParameterFromQuery(Name = "from")]
    public DateTime? From { get; set; }

    [SupplyParameterFromQuery(Name = "to")]
    public DateTime? To { get; set; }

    [SupplyParameterFromQuery(Name = "category")]
    public string? Category { get; set; }

    [SupplyParameterFromQuery(Name = "flagged")]
    public string? Flagged { get; set; }

    [SupplyParameterFromQuery(Name = "account")]
    public string? Account { get; set; }

    [SupplyParameterFromQuery(Name = "search")]
    public string? Search { get; set; }

    private IReadOnlyList<FinanceTransactionResponse> Transactions { get; set; } = [];
    private FinanceTransactionDetailResponse? SelectedTransaction { get; set; }
    private bool IsListLoading { get; set; }
    private bool IsDetailLoading { get; set; }
    private string? ListErrorMessage { get; set; }
    private string? DetailErrorMessage { get; set; }
    private string EditableCategory { get; set; } = string.Empty;
    private string? CategoryValidationMessage { get; set; }
    private string? CategorySaveMessage { get; set; }
    private bool IsSavingCategory { get; set; }

    private bool IsListEmpty => !IsListLoading && string.IsNullOrWhiteSpace(ListErrorMessage) && Transactions.Count == 0;
    private bool CanEditTransactionCategory =>
        SelectedTransaction?.Permissions.CanChangeTransactionCategory ?? FinanceAccess.CanEditTransactionCategory(AccessState.MembershipRole);
    private string FromInputValue => From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
    private string ToInputValue => To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
    private string? CategoryFilterValue => NormalizeOptionalText(Category);
    private string? AccountFilterValue => NormalizeOptionalText(Account);
    private string? SearchFilterValue => NormalizeOptionalText(Search);
    private string FlaggedFilterValue => NormalizeFlaggedState(Flagged);
    private string DashboardHref => AccessState.CompanyId is Guid companyId ? DashboardRoutes.OverviewPathFromLocation(Navigation.Uri, companyId) ?? DashboardRoutes.BuildTodayPath(companyId, "finance") : "/dashboard";
    private IReadOnlyList<FinanceTransactionResponse> DisplayedTransactions =>
        Transactions.Where(MatchesClientFilters).ToArray();
    private IReadOnlyList<TransactionRowViewModel> TransactionRows =>
        DisplayedTransactions.Select(transaction => ToRowViewModel(transaction, TransactionId == transaction.Id)).ToArray();
    private TransactionsSummaryViewModel Summary => BuildSummary(DisplayedTransactions);
    private TransactionDetailViewModel? SelectedTransactionDisplay =>
        SelectedTransaction is null ? null : ToDetailViewModel(SelectedTransaction);
    private bool IsDisplayedListEmpty => !IsListLoading && string.IsNullOrWhiteSpace(ListErrorMessage) && DisplayedTransactions.Count == 0;
    private string EmptyTitle => Transactions.Count == 0
        ? FinanceText["NoTransactionsAvailable"].Value
        : FinanceText["NoTransactionsMatchedTheActiveFilters"].Value;
    private string EmptyMessage => Transactions.Count == 0
        ? FinanceText["AccountActivityWillAppearHereWhenBank"].Value
        : FinanceText["AdjustTheDateRangeAccountOrSearch"].Value;
    private IReadOnlyList<string> CategoryOptions => Transactions
        .Select(x => x.TransactionType)
        .Append(CategoryFilterValue ?? string.Empty)
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
        .ToArray();
    private IReadOnlyList<string> EditableCategoryOptions => FinanceTransactionCategories.AllowedValues
        .Append(SelectedTransaction?.Category ?? string.Empty)
        .Append(CategoryFilterValue ?? string.Empty)
        .Concat(Transactions.Select(x => x.TransactionType))
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
        .ToArray();
    private IReadOnlyList<string> AccountOptions => Transactions
        .Select(x => x.AccountName)
        .Append(AccountFilterValue ?? string.Empty)
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
        .ToArray();
    private string ClearFiltersHref => BuildFinancePath(FinanceRoutes.WithCompanyContext(FinanceRoutes.Transactions, AccessState.CompanyId));

    protected override async Task OnParametersSetAsync()
    {
        await base.OnParametersSetAsync();

        Transactions = [];
        SelectedTransaction = null;
        ListErrorMessage = null;
        DetailErrorMessage = null;
        CategoryValidationMessage = null;
        CategorySaveMessage = null;
        EditableCategory = string.Empty;

        if (!AccessState.IsAllowed || AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        await LoadTransactionsAsync(companyId);

        if (TransactionId is Guid transactionId)
        {
            await LoadDetailAsync(companyId, transactionId);
        }
    }

    private async Task ReloadAsync()
    {
        if (AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        await LoadTransactionsAsync(companyId);
        if (TransactionId is Guid transactionId)
        {
            await LoadDetailAsync(companyId, transactionId);
        }
    }

    private async Task LoadTransactionsAsync(Guid companyId)
    {
        IsListLoading = true;
        ListErrorMessage = null;

        try
        {
            Transactions = await FinanceApiClient.GetTransactionsAsync(
                companyId,
                NormalizeStartUtc(From),
                NormalizeEndExclusiveUtc(To),
                CategoryFilterValue,
                FlaggedFilterValue == "all" ? null : FlaggedFilterValue,
                200, sourceFilter: OperationalSource);
        }
        catch (FinanceApiException ex)
        {
            Transactions = [];
            ListErrorMessage = ex.Message;
        }
        finally
        {
            IsListLoading = false;
        }
    }

    private async Task LoadDetailAsync(Guid companyId, Guid transactionId)
    {
        IsDetailLoading = true;
        DetailErrorMessage = null;

        try
        {
            SelectedTransaction = await FinanceApiClient.GetTransactionDetailAsync(companyId, transactionId, sourceFilter: OperationalSource);
            if (SelectedTransaction is null)
            {
                DetailErrorMessage = FinanceText["TheSelectedTransactionCouldNotBeFound"].Value;
                EditableCategory = string.Empty;
            }
        }
        catch (FinanceApiException ex)
        {
            SelectedTransaction = null;
            DetailErrorMessage = ex.Message;
        }
        finally
        {
            EditableCategory = SelectedTransaction?.Category ?? string.Empty;
            IsDetailLoading = false;
        }
    }

    private async Task HandleCategorySaveAsync()
    {
        CategoryValidationMessage = null;
        CategorySaveMessage = null;

        if (!CanEditTransactionCategory || AccessState.CompanyId is not Guid companyId || SelectedTransaction is null)
        {
            return;
        }

        var normalizedCategory = FinanceTransactionCategories.Normalize(EditableCategory);
        if (!FinanceTransactionCategories.IsSupported(normalizedCategory))
        {
            CategoryValidationMessage = FinanceText["UnsupportedCategory0ChooseOneOfThe", EditableCategory].Value;
            return;
        }

        IsSavingCategory = true;
        try
        {
            EditableCategory = normalizedCategory;
            await FinanceApiClient.UpdateTransactionCategoryAsync(companyId, SelectedTransaction.Id, normalizedCategory);
            await LoadTransactionsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedTransaction.Id);
            CategorySaveMessage = FinanceText["CategorySavedAs0", FormatLabel(SelectedTransaction?.Category)].Value;
        }
        catch (FinanceApiValidationException ex)
        {
            CategoryValidationMessage = ResolveValidationMessage(ex, "Category");
        }
        catch (FinanceApiException ex)
        {
            CategoryValidationMessage = ex.Message;
        }
        finally
        {
            IsSavingCategory = false;
        }
    }

    private string BuildTransactionHref(Guid transactionId)
    {
        var path = FinanceRoutes.BuildTransactionDetailPath(transactionId, null);
        var query = new List<string>
        {
            $"{FinanceRoutes.CompanyIdQueryKey}={AccessState.CompanyId}"
        };

        if (From is DateTime from)
        {
            query.Add($"from={Uri.EscapeDataString(from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))}");
        }

        if (To is DateTime to)
        {
            query.Add($"to={Uri.EscapeDataString(to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))}");
        }

        if (!string.IsNullOrWhiteSpace(CategoryFilterValue))
        {
            query.Add($"category={Uri.EscapeDataString(CategoryFilterValue)}");
        }

        if (!string.Equals(FlaggedFilterValue, "all", StringComparison.OrdinalIgnoreCase))
        {
            query.Add($"flagged={Uri.EscapeDataString(FlaggedFilterValue)}");
        }

        if (!string.IsNullOrWhiteSpace(AccountFilterValue))
        {
            query.Add($"account={Uri.EscapeDataString(AccountFilterValue)}");
        }

        if (!string.IsNullOrWhiteSpace(SearchFilterValue))
        {
            query.Add($"search={Uri.EscapeDataString(SearchFilterValue)}");
        }

        return BuildFinancePath($"{path}?{string.Join("&", query)}");
    }

    private string BuildDocumentHref(Guid documentId) =>
        $"/api/companies/{AccessState.CompanyId}/documents/{documentId}";

    private void NavigateToTransaction(Guid transactionId) =>
        Navigation.NavigateTo(BuildTransactionHref(transactionId));

    private bool MatchesClientFilters(FinanceTransactionResponse transaction)
    {
        if (!string.IsNullOrWhiteSpace(AccountFilterValue) &&
            !string.Equals(transaction.AccountName, AccountFilterValue, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(SearchFilterValue))
        {
            return true;
        }

        var searchable = string.Join(" ",
            transaction.Description,
            transaction.CounterpartyName,
            transaction.ExternalReference,
            transaction.AccountName,
            transaction.TransactionType,
            transaction.Amount.ToString(CultureInfo.InvariantCulture),
            transaction.Currency);

        return searchable.Contains(SearchFilterValue, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsCategorySelected(string option) =>
        string.Equals(CategoryFilterValue, option, StringComparison.OrdinalIgnoreCase);

    private bool IsAccountSelected(string option) =>
        string.Equals(AccountFilterValue, option, StringComparison.OrdinalIgnoreCase);

    private bool IsFlaggedSelected(string option) =>
        string.Equals(FlaggedFilterValue, option, StringComparison.OrdinalIgnoreCase);

    private string NormalizeFlaggedState(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "all";
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "flagged" => "flagged",
            "not_flagged" => "not_flagged",
            _ => "all"
        };
    }

    private string ResolveValidationMessage(FinanceApiValidationException exception, string key)
    {
        if (exception.Errors.TryGetValue(key, out var directErrors) && directErrors.Length > 0)
        {
            return directErrors[0];
        }

        var matched = exception.Errors.FirstOrDefault(entry => string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase));
        return matched.Value is { Length: > 0 } ? matched.Value[0] : exception.Message;
    }

    private string? NormalizeOptionalText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private DateTime? NormalizeStartUtc(DateTime? value) =>
        value.HasValue ? DateTime.SpecifyKind(value.Value.Date, DateTimeKind.Utc) : null;

    private DateTime? NormalizeEndExclusiveUtc(DateTime? value) =>
        value.HasValue ? DateTime.SpecifyKind(value.Value.Date.AddDays(1), DateTimeKind.Utc) : null;

    private string FormatCurrency(decimal amount, string currency) => LocalMoney.Format(amount, currency);

    private string FormatDate(DateTime value) =>
        value == default ? FinanceText["ReportingChartNotAvailable"].Value : LocalDateTime.Date(DateOnly.FromDateTime(value));

    private string FormatLabel(string? value) =>
        FinanceAnomalyPresentation.FormatLabel(value);

    private string FormatFlagReason(string? value, FinanceTransactionPaymentContextResponse? paymentContext = null)
    {
        var normalized = NormalizeOptionalText(value)?.Replace("-", "_", StringComparison.Ordinal).ToLowerInvariant();
        return normalized switch
        {
            "payment_sync_blocked" => FinanceText["FortnoxHasNotGrantedThePaymentPermission"].Value,
            "partially_paid" => BuildPartialPaymentReason(paymentContext),
            "missing_receipt" or "missing_document" => FinanceText["TheTransactionNeedsSupportingEvidenceBeforeThe"].Value,
            "category_mismatch" => FinanceText["TheCurrentCategoryDoesNotMatchThe"].Value,
            "unusually_high_amount" => FinanceText["TheAmountIsOutsideTheNormalRange"].Value,
            _ => FinanceText["ReviewTheTransactionDetailsSourceReferenceAnd"].Value
        };
    }

    private string BuildPartialPaymentReason(FinanceTransactionPaymentContextResponse? paymentContext)
    {
        if (paymentContext is null)
        {
            return FinanceText["TheLinkedInvoiceOrSupplierBillHas"].Value;
        }

        return FinanceText["0HasBeenPaidAgainst12", FormatCurrency(paymentContext.PaidAmount, paymentContext.Currency), FormatCurrency(paymentContext.TotalAmount, paymentContext.Currency), FormatCurrency(paymentContext.RemainingAmount, paymentContext.Currency)].Value;
    }

    private string FormatTableDate(DateTime value) =>
        value == default ? FinanceText["NotAvailable"] : LocalDateTime.Date(DateOnly.FromDateTime(value));

    private string FormatPlainText(string? value, string? fallback = null) =>
        string.IsNullOrWhiteSpace(value) ? fallback ?? FinanceText["NotAvailable"].Value : value.Trim();

    private bool IsUncategorized(string? category)
    {
        var normalized = NormalizeOptionalText(category)?.Replace("-", "_", StringComparison.Ordinal).ToLowerInvariant();
        return string.IsNullOrWhiteSpace(normalized) ||
            normalized is "uncategorized" or "unknown" or "unmapped" or "needs_category";
    }

    private bool IsNeedsReview(FinanceTransactionResponse transaction)
    {
        if (transaction.IsFlagged || IsUncategorized(transaction.TransactionType))
        {
            return true;
        }

        var normalized = NormalizeOptionalText(transaction.AnomalyState)?.Replace("-", "_", StringComparison.Ordinal).ToLowerInvariant();
        return !string.IsNullOrWhiteSpace(normalized) &&
            normalized is not "clear" and not "none" and not "normal" and not "resolved";
    }

    private TransactionStatusPresentation ResolveStatusPresentation(
        bool isFlagged,
        string? anomalyState,
        string? category)
    {
        if (IsUncategorized(category))
        {
            return new(FinanceText["Uncategorized"].Value, "warning");
        }

        if (isFlagged)
        {
            return new(FinanceText["Flagged"].Value, "danger");
        }

        var normalized = NormalizeOptionalText(anomalyState)?.Replace("-", "_", StringComparison.Ordinal).ToLowerInvariant();
        return normalized switch
        {
            null or "" or "clear" or "none" or "normal" or "resolved" => new(FinanceText["Normal"].Value, "success"),
            "needs_review" or "review" or "open" or "active" => new(FinanceText["NeedsReview"].Value, "warning"),
            _ => new(FormatLabel(anomalyState), "warning")
        };
    }

    private TransactionRowViewModel ToRowViewModel(FinanceTransactionResponse transaction, bool isSelected)
    {
        var status = ResolveStatusPresentation(transaction.IsFlagged, transaction.AnomalyState, transaction.TransactionType);
        return new TransactionRowViewModel(
            transaction.Id,
            FormatTableDate(transaction.TransactionUtc),
            FormatPlainText(transaction.Description, FinanceText["Transaction"].Value),
            FormatPlainText(transaction.CounterpartyName),
            FormatPlainText(transaction.AccountName),
            FormatCurrency(transaction.Amount, transaction.Currency),
            FormatLabel(transaction.TransactionType),
            FormatPlainText(transaction.ExternalReference),
            status.Label,
            status.Tone,
            transaction.Amount >= 0,
            isSelected);
    }

    private TransactionDetailViewModel ToDetailViewModel(FinanceTransactionDetailResponse transaction)
    {
        var status = ResolveStatusPresentation(transaction.IsFlagged, transaction.AnomalyState, transaction.Category);
        var flags = transaction.Flags ?? [];
        return new TransactionDetailViewModel(
            FormatCurrency(transaction.Amount, transaction.Currency),
            FormatPlainText(transaction.Description, FinanceText["Transaction"].Value),
            FormatPlainText(transaction.CounterpartyName),
            FormatDate(transaction.TransactionUtc),
            FormatPlainText(transaction.AccountName),
            FormatLabel(transaction.Category),
            FormatPlainText(transaction.ExternalReference),
            ResolveSourceLabel(transaction),
            FormatLabel(transaction.AnomalyState),
            FormatPaymentSummary(transaction.PaymentContext),
            flags,
            status.Label,
            status.Tone,
            BuildAgentInsight(transaction, status.Label),
            BuildReviewReason(transaction, status.Label));
    }

    private string ResolveSourceLabel(FinanceTransactionDetailResponse transaction)
    {
        var category = NormalizeOptionalText(transaction.Category)?.Replace("-", "_", StringComparison.Ordinal).ToLowerInvariant();
        if (category is "customer_payment" or "supplier_payment" or "payment")
        {
            return FinanceText["AdvancedPayment"].Value;
        }

        if (transaction.InvoiceId is not null)
        {
            return FinanceText["Invoice"].Value;
        }

        if (transaction.BillId is not null)
        {
            return FinanceText["UkVatEvidenceBill"].Value;
        }

        if (transaction.LinkedDocument.CanOpen)
        {
            return FinanceText["LinkedDocument"].Value;
        }

        return FinanceText["BankOrIntegrationImport"].Value;
    }

    private string BuildAgentInsight(FinanceTransactionDetailResponse transaction, string statusLabel)
    {
        if (IsUncategorized(transaction.Category))
        {
            return FinanceText["ThisTransactionNeedsACategoryBeforeReporting"].Value;
        }

        if (HasFlag(transaction, "payment_sync_blocked"))
        {
            return FinanceText["FortnoxPaymentSyncIsBlockedBecauseThe"].Value;
        }

        if (HasFlag(transaction, "partially_paid"))
        {
            return transaction.PaymentContext is null
                ? FinanceText["TheLinkedInvoiceOrSupplierBillIs"].Value
                : FinanceText["TheLinkedInvoiceOrSupplierBillIsPartiallyPaid0HasBeenCollectedWith1StillOpen", FormatCurrency(transaction.PaymentContext.PaidAmount, transaction.PaymentContext.Currency), FormatCurrency(transaction.PaymentContext.RemainingAmount, transaction.PaymentContext.Currency)].Value;
        }

        if (transaction.IsFlagged || transaction.Flags.Count > 0)
        {
            return FinanceText["ThisTransactionHasReviewFlagsUseThe"].Value;
        }

        var normalized = NormalizeOptionalText(transaction.AnomalyState)?.Replace("-", "_", StringComparison.Ordinal).ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(normalized) &&
            normalized is not "clear" and not "none" and not "normal" and not "resolved")
        {
            return FinanceText["ThisTransactionIsMarked0ReviewThe", statusLabel.ToLowerInvariant()].Value;
        }

        return FinanceText["NoObviousIssueDetected"].Value;
    }

    private string BuildReviewReason(FinanceTransactionDetailResponse transaction, string statusLabel)
    {
        if (transaction.Flags.Count > 0)
        {
            return FormatFlagReason(transaction.Flags[0], transaction.PaymentContext);
        }

        if (IsUncategorized(transaction.Category))
        {
            return FinanceText["TheTransactionCategoryIsMissingOrToo"].Value;
        }

        if (transaction.IsFlagged)
        {
            return FinanceText["ThisTransactionIsMarked0ReviewTheAccountAmountSourceReferenceAndAnyLinkedInvoiceOrBillBeforeClosingIt", statusLabel.ToLowerInvariant()].Value;
        }

        return FinanceText["NoReviewReasonIsRecordedForThis"].Value;
    }

    private bool HasFlag(FinanceTransactionDetailResponse transaction, string flag) =>
        transaction.Flags.Any(x =>
            string.Equals(
                NormalizeOptionalText(x)?.Replace("-", "_", StringComparison.Ordinal),
                flag,
                StringComparison.OrdinalIgnoreCase));

    private string? FormatPaymentSummary(FinanceTransactionPaymentContextResponse? paymentContext) =>
        paymentContext is null
            ? null
            : FinanceText["0Paid1Remaining", FormatCurrency(paymentContext.PaidAmount, paymentContext.Currency), FormatCurrency(paymentContext.RemainingAmount, paymentContext.Currency)].Value;

    private TransactionsSummaryViewModel BuildSummary(IReadOnlyList<FinanceTransactionResponse> transactions)
    {
        var currency = transactions.Select(x => x.Currency).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "USD";
        var inflow = transactions.Where(x => x.Amount > 0).Sum(x => x.Amount);
        var outflow = Math.Abs(transactions.Where(x => x.Amount < 0).Sum(x => x.Amount));
        return new TransactionsSummaryViewModel(
            FormatCurrency(inflow, currency),
            FormatCurrency(outflow, currency),
            transactions.Count(x => IsUncategorized(x.TransactionType)),
            transactions.Count(IsNeedsReview));
    }

    private sealed record TransactionStatusPresentation(string Label, string Tone);

    private sealed record TransactionsSummaryViewModel(
        string DisplayInflow,
        string DisplayOutflow,
        int UncategorizedCount,
        int NeedsReviewCount);

    private sealed record TransactionRowViewModel(
        Guid Id,
        string DisplayDate,
        string Description,
        string CounterpartyName,
        string AccountName,
        string DisplayAmount,
        string CategoryLabel,
        string ExternalReference,
        string StatusLabel,
        string StatusTone,
        bool IsPositive,
        bool IsSelected);

    private sealed record TransactionDetailViewModel(
        string DisplayAmount,
        string Description,
        string CounterpartyName,
        string DisplayDate,
        string AccountName,
        string CategoryLabel,
        string ExternalReference,
        string SourceLabel,
        string AnomalyLabel,
        string? PaymentSummary,
        IReadOnlyList<string> Flags,
        string StatusLabel,
        string StatusTone,
        string AgentInsight,
        string ReviewReason);
}
