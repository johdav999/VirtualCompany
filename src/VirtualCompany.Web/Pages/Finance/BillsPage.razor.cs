using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using VirtualCompany.Shared;
using VirtualCompany.Web.Components.Finance;
using VirtualCompany.Web.Services;
using ProgressKeys = VirtualCompany.Application.Finance.SupplierBillProgressKeys;

namespace VirtualCompany.Web.Pages.Finance;

public partial class BillsPage : FinancePageBase
{
    [Inject] private FinanceApiClient FinanceApiClient { get; set; } = default!;
    [Inject] private ILogger<BillsPage> Logger { get; set; } = default!;

    [Parameter]
    public Guid? BillId { get; set; }

    [SupplyParameterFromQuery(Name = "postingApprovalId")]
    public Guid? PostingApprovalId { get; set; }

    [SupplyParameterFromQuery(Name = "approvalId")]
    public Guid? RequestedApprovalId { get; set; }

    private bool MatchesBillApproval(ApprovalRequestViewModel approval) =>
        SelectedBill is { } bill && bill.Id == BillId && AccessState.CompanyId is Guid companyId &&
        FinanceApprovalDestination.Resolve(approval, companyId) is
            { Kind: FinanceApprovalKind.SupplierBillAccounting or FinanceApprovalKind.SupplierBillPayment, RecordId: var id } &&
        id == bill.Id;

    private bool CanDecideBillApproval(ApprovalRequestViewModel approval) => approval.TargetEntityType switch
    {
        "supplier_bill_accounting" => !NativeAccountingNeedsNewApproval &&
            NativeAccountingState is { ProfileId: Guid profileId, Approval: { Status: "pending" } current } &&
            NativeAccountingState.BillId == BillId && NativeAccountingState.SourceVersion == current.SourceVersion &&
            approval.TargetEntityId == profileId && approval.Id == current.Id &&
            approval.ThresholdContext.GetValueOrDefault("sourceVersion")?.ToString() == current.SourceVersion.ToString(CultureInfo.InvariantCulture) &&
            !string.IsNullOrWhiteSpace(current.PayloadHash) &&
            string.Equals(approval.ThresholdContext.GetValueOrDefault("payloadHash")?.ToString(), current.PayloadHash, StringComparison.OrdinalIgnoreCase),
        "task" => SelectedBill?.PaymentProposal is { Status: "awaiting_approval", TaskId: Guid taskId } proposal &&
            proposal.BillId == BillId && approval.Id == proposal.ApprovalRequestId && approval.TargetEntityId == taskId &&
            FinanceApprovalDestination.ContextId(approval, "paymentProposalId") == proposal.Id,
        _ => false
    };

    private Guid? postingApprovalInReview;
    private IReadOnlyList<FinanceBillResponse> Bills { get; set; } = [];
    private FinanceBillDetailResponse? SelectedBill { get; set; }
    private bool IsListLoading { get; set; }
    private bool IsDetailLoading { get; set; }
    private bool IsPaymentProposalSubmitting { get; set; }
    private bool IsPaymentExportSubmitting { get; set; }
    private bool IsSourceDocumentAttachmentSubmitting { get; set; }
    private bool IsDraftUpdateSubmitting { get; set; }
    private bool IsDraftBookkeepingSubmitting { get; set; }
    private bool IsPaidExpensePostingSubmitting { get; set; }
    private bool IsSubscriptionContextLoading { get; set; }
    private bool IsSubscriptionMatchSubmitting { get; set; }
    private bool IsCancellationSubmitting { get; set; }
    private bool IsCreditNoteSubmitting { get; set; }
    private bool IsEnrichmentSubmitting { get; set; }
    private bool IsEnrichmentSyncSubmitting { get; set; }
    private bool IsReconciliationSubmitting { get; set; }
    private bool IsNativeAccountingLoading { get; set; }
    private bool IsNativeAccountingSubmitting { get; set; }
    private string? ListErrorMessage { get; set; }
    private string? DetailErrorMessage { get; set; }
    private string? PaymentProposalMessage { get; set; }
    private string? PaymentExportMessage { get; set; }
    private string? SourceDocumentAttachmentMessage { get; set; }
    private string? DraftActionMessage { get; set; }
    private string? CorrectionActionMessage { get; set; }
    private string? EnrichmentMessage { get; set; }
    private string? SubscriptionContextMessage { get; set; }
    private string? NativeAccountingMessage { get; set; }
    private NativeAccountingSubmissionFeedback? NativeAccountingSubmissionOutcome { get; set; }
    private const string StaleAccountingApprovalCode = "supplier_bill_accounting_approval_stale";
    private bool NativeAccountingNeedsNewApproval => NativeAccountingState?.BlockingReasonCode == StaleAccountingApprovalCode;
    private bool CanAddBillSourceDocument => FinanceAccess.CanEdit(AccessState.MembershipRole) &&
        SelectedBill?.LinkedDocument.AccessState == "missing" &&
        SelectedBill.LinkedDocument.Document is null &&
        NativeAccountingState?.Status is not ("awaiting_approval" or "ready_to_post" or "posted" or "reversed");
    private bool IsNativeSourceDocumentUnavailable =>
        SelectedBill?.LinkedDocument.AccessState is "missing" or "inaccessible" ||
        NativeAccountingSubmissionOutcome?.NeedsSourceDocument == true;
    private NativeAccountingSubmissionFeedback? VisibleNativeAccountingOutcome => NativeAccountingSubmissionOutcome ??
        (NativeAccountingNeedsNewApproval
            ? new("BillPostingNeedsNewApproval", FinanceText["BillPostingNeedsNewApprovalHelp"], IsError: true,
                NeedsSourceDocument: IsNativeSourceDocumentUnavailable)
            : NativeAccountingReferenceData is not null && NativeAccountingState is { Approval: null, CanPost: false } state &&
         state.Status != "posted" && IsNativeSourceDocumentUnavailable
            ? new("NoSourceDocumentAvailable", FinanceText["BillAccountingSourceUnavailableHelp"], IsError: true, NeedsSourceDocument: true)
            : null);
    [SupplyParameterFromQuery(Name = "filter")] public string? BillFilter { get; set; }
    private string ActiveBillFilter { get; set; } = BillLifecycleFilters.All;
    private SupplierBillSubscriptionContextResponse? BillSubscriptionContext { get; set; }
    private SupplierBillAccountingReferenceDataResponse? NativeAccountingReferenceData { get; set; }
    private SupplierBillAccountingPreviewResponse? NativeAccountingPreview { get; set; }
    private SupplierBillAccountingStateResponse? NativeAccountingState { get; set; }
    private bool UsesInternalLedger { get; set; }
    private Guid NativeAccountingPeriodId { get; set; }
    private string NativeAccountingSeriesCode { get; set; } = "G";
    private Guid NativeAccountingCostAccountId { get; set; }
    private bool HasNativeAccountingCostAccount => NativeAccountingReferenceData?.CostAccounts
        .Any(account => account.Id == NativeAccountingCostAccountId) == true;
    private string NativeAccountingTaxRuleKey { get; set; } = string.Empty;
    private decimal NativeAccountingLineAmount { get; set; }
    private decimal? NativeAccountingExchangeRate { get; set; }
    private string NativeCreditNoteNumber { get; set; } = string.Empty;
    private string NativeCreditNoteReason { get; set; } = string.Empty;

    private IReadOnlyList<FinanceBillResponse> FilteredBills =>
        Bills.Where(BillMatchesActiveFilter).ToList();
    private bool IsListEmpty => !IsListLoading && string.IsNullOrWhiteSpace(ListErrorMessage) && FilteredBills.Count == 0;
    private IReadOnlyList<BillListItemViewModel> BillItems =>
        FilteredBills.Select(bill => ToListItem(bill, BillId == bill.Id)).ToList();
    private IReadOnlyList<BillFilterViewModel> BillFilters => BuildBillFilters();
    private BillDetailViewModel? SelectedBillDisplay =>
        SelectedBill is null
            ? null
            : ToDetailViewModel(
                SelectedBill,
                Bills.FirstOrDefault(bill => bill.Id == SelectedBill.Id)?.PaymentContext);
    private string? DecisionFeedback { get; set; }
    private Guid? PendingEnrichmentApprovalId => SelectedBill?.EnrichmentAction is { Status: "awaiting_approval" } action
        ? action.ApprovalRequestId : null;

    protected override async Task OnParametersSetAsync()
    {
        await base.OnParametersSetAsync();
        ActiveBillFilter = string.IsNullOrWhiteSpace(BillFilter) ? BillLifecycleFilters.All : BillFilter;
        postingApprovalInReview = PostingApprovalId;

        Bills = [];
        SelectedBill = null;
        DecisionFeedback = null;
        PaymentProposalMessage = PaymentExportMessage = CorrectionActionMessage = EnrichmentMessage = null;
        DraftActionMessage = SourceDocumentAttachmentMessage = null;
        NativeAccountingState = null;
        NativeAccountingReferenceData = null;
        NativeAccountingSubmissionOutcome = null;
        NativeCreditNoteNumber = NativeCreditNoteReason = string.Empty;
        ListErrorMessage = null;
        DetailErrorMessage = null;

        if (!AccessState.IsAllowed || AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        await LoadBillsAsync(companyId);
        if (AccessState.CompanyId == companyId && BillId is Guid billId)
        {
            await LoadDetailAsync(companyId, billId);
        }
    }

    private async Task ReloadAsync()
    {
        if (AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        await LoadBillsAsync(companyId);
        if (AccessState.CompanyId == companyId && BillId is Guid billId)
        {
            await LoadDetailAsync(companyId, billId);
        }
    }

    private async Task RefreshLinkedBillSourceAsync(Guid companyId, Guid billId)
    {
        if (AccessState.CompanyId != companyId || BillId != billId) return;
        var approvalId = postingApprovalInReview;
        var bill = await FinanceApiClient.GetBillDetailAsync(companyId, billId, sourceFilter: OperationalSource,
            postingApprovalId: approvalId);
        if (bill is null || AccessState.CompanyId != companyId || BillId != billId || postingApprovalInReview != approvalId) return;

        SelectedBill = bill;
        NativeAccountingState = bill.Accounting;
        NativeAccountingPreview = null;
        NativeAccountingMessage = null;
        NativeAccountingSubmissionOutcome = new("BillSourceLinked", FinanceText["BillSourceLinkedHelp"], IsError: false);
    }

    private async Task LoadBillsAsync(Guid companyId)
    {
        IsListLoading = true;
        ListErrorMessage = null;

        try
        {
            var bills = await FinanceApiClient.GetBillsAsync(companyId, 200, sourceFilter: OperationalSource);
            if (AccessState.CompanyId == companyId) Bills = bills;
        }
        catch (FinanceApiException ex)
        {
            if (AccessState.CompanyId != companyId) return;
            Bills = [];
            ListErrorMessage = ex.Message;
        }
        finally
        {
            IsListLoading = false;
        }
    }

    private async Task LoadDetailAsync(Guid companyId, Guid billId)
    {
        IsDetailLoading = true;
        DetailErrorMessage = null;
        UsesInternalLedger = false;
        var approvalId = postingApprovalInReview;

        try
        {
            var bill = await FinanceApiClient.GetBillDetailAsync(companyId, billId, sourceFilter: OperationalSource,
                postingApprovalId: approvalId);
            if (AccessState.CompanyId != companyId || BillId != billId || postingApprovalInReview != approvalId) return;
            SelectedBill = bill?.Id == billId ? bill : null;
            BillSubscriptionContext = null;
            SubscriptionContextMessage = null;
            if (SelectedBill is not null)
            {
                NativeAccountingState = SelectedBill.Accounting;
                await Task.WhenAll(
                    LoadSubscriptionContextAsync(companyId, billId),
                    SelectedBill.Source == "spiris" ? Task.CompletedTask : Task.WhenAll(
                        LoadAccountingAuthorityAsync(companyId, billId), LoadNativeAccountingAsync(companyId, billId)));
            }

            if (AccessState.CompanyId == companyId && BillId == billId && postingApprovalInReview == approvalId && SelectedBill is null)
            {
                DetailErrorMessage = FinanceText["TheSelectedBillCouldNotBeFound"].Value;
            }
        }
        catch (FinanceApiException ex)
        {
            if (AccessState.CompanyId != companyId || BillId != billId || postingApprovalInReview != approvalId) return;
            SelectedBill = null;
            DetailErrorMessage = ex.Message;
        }
        finally
        {
            if (AccessState.CompanyId == companyId && BillId == billId && postingApprovalInReview == approvalId) IsDetailLoading = false;
        }
    }

    private async Task LoadAccountingAuthorityAsync(Guid companyId, Guid billId)
    {
        try
        {
            var mode = await FinanceApiClient.GetOperatingModeAsync(companyId);
            if (AccessState.CompanyId == companyId && SelectedBill?.Id == billId)
                UsesInternalLedger = mode?.AccountingAuthority == "internal_ledger";
        }
        catch (FinanceApiException ex)
        {
            Logger.LogWarning(ex, "Supplier bill accounting authority failed to load. CompanyId: {CompanyId}.", companyId);
        }
    }

    private async Task LoadSubscriptionContextAsync(Guid companyId, Guid billId)
    {
        IsSubscriptionContextLoading = true;
        SubscriptionContextMessage = null;
        try
        {
            var context = await FinanceApiClient.GetSupplierBillSubscriptionContextAsync(companyId, billId);
            if (AccessState.CompanyId == companyId && BillId == billId) BillSubscriptionContext = context;
        }
        catch (FinanceApiException ex)
        {
            if (AccessState.CompanyId != companyId || BillId != billId) return;
            BillSubscriptionContext = null;
            SubscriptionContextMessage = ex.Message;
            Logger.LogWarning(ex, "Supplier bill subscription context failed to load in UI. CompanyId: {CompanyId}. BillId: {BillId}.", companyId, billId);
        }
        finally
        {
            IsSubscriptionContextLoading = false;
        }
    }

    private async Task LoadNativeAccountingAsync(Guid companyId, Guid billId)
    {
        IsNativeAccountingLoading = true;
        NativeAccountingMessage = null;
        NativeAccountingSubmissionOutcome = null;
        NativeAccountingPreview = null;
        try
        {
            UkPurchaseAttested = false; UkPurchaseEvidence = string.Empty;
            var reference = await FinanceApiClient.GetSupplierBillAccountingReferenceDataAsync(companyId, billId);
            if (AccessState.CompanyId != companyId || BillId != billId) return;
            var state = SelectedBill?.Accounting ?? await FinanceApiClient.GetSupplierBillAccountingAsync(companyId, billId);
            if (AccessState.CompanyId != companyId || BillId != billId) return;
            NativeAccountingReferenceData = reference;
            NativeAccountingState = state;
            NativeAccountingPeriodId = NativeAccountingReferenceData.DefaultPeriodId ?? NativeAccountingReferenceData.OpenPeriods.FirstOrDefault()?.Id ?? Guid.Empty;
            NativeAccountingSeriesCode = NativeAccountingReferenceData.DefaultVoucherSeriesCode ?? NativeAccountingReferenceData.VoucherSeries.FirstOrDefault()?.Code ?? "G";
            NativeAccountingCostAccountId = NativeAccountingReferenceData.SuggestedCostAccountId ?? Guid.Empty;
            NativeAccountingTaxRuleKey = NativeAccountingReferenceData.DefaultTaxRuleKey ?? NativeAccountingReferenceData.TaxRules.FirstOrDefault()?.Key ?? string.Empty;
            NativeAccountingLineAmount = NativeAccountingReferenceData.GrossAmount;
            NativeAccountingExchangeRate = string.Equals(NativeAccountingReferenceData.DocumentCurrency, NativeAccountingReferenceData.BaseCurrency, StringComparison.OrdinalIgnoreCase)
                ? 1m
                : null;
            if (NativeAccountingState?.Status == "posted" && string.IsNullOrWhiteSpace(NativeCreditNoteNumber) && SelectedBill is not null)
                NativeCreditNoteNumber = $"CN-{SelectedBill.BillNumber}";
        }
        catch (FinanceApiException ex)
        {
            if (AccessState.CompanyId != companyId || BillId != billId) return;
            NativeAccountingReferenceData = null;
            NativeAccountingMessage = ex.Message;
        }
        finally
        {
            IsNativeAccountingLoading = false;
        }
    }

    private bool UkPurchaseAttested { get; set; }
    private string UkPurchaseEvidence { get; set; } = string.Empty;
    private bool IsUkPurchase => NativeAccountingTaxRuleKey == "gb_domestic_purchase_20_full_recovery";

    private SupplierBillAccountingApiRequest BuildNativeAccountingRequest() => new()
    {
        FiscalPeriodId = NativeAccountingPeriodId,
        VoucherSeriesCode = NativeAccountingSeriesCode,
        ExchangeRate = NativeAccountingExchangeRate,
        Lines =
        [
            new SupplierBillAccountingLineApiRequest
            {
                Description = SelectedBill is null ? FinanceText["UkVatEvidenceBill"].Value : FinanceText["SupplierBill0", SelectedBill.BillNumber].Value,
                Amount = NativeAccountingLineAmount,
                CostAccountId = NativeAccountingCostAccountId,
                TaxRuleKey = NativeAccountingTaxRuleKey,
                LineClassification = IsUkPurchase ? "expense" : null,
                CounterpartyJurisdiction = IsUkPurchase ? "GB" : null,
                CounterpartyVatStatus = IsUkPurchase ? "registered" : null,
                TaxEvidence = IsUkPurchase && UkPurchaseAttested ? [
                    new() { Classification = "gb_domestic_standard_20", SourceReference = UkPurchaseEvidence },
                    new() { Classification = "invoice_date_is_tax_point_no_advance_payment", SourceReference = UkPurchaseEvidence },
                    new() { Classification = "gb_private_limited_company_standard_accrual_vat", SourceReference = UkPurchaseEvidence },
                    new() { Classification = "business_use_full_recovery", SourceReference = UkPurchaseEvidence }, new() { Classification = "valid_supplier_vat_invoice", SourceReference = UkPurchaseEvidence }] : []
            }
        ]
    };

    private async Task PreviewNativeAccountingAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null || !HasNativeAccountingCostAccount) return;
        IsNativeAccountingSubmitting = true;
        NativeAccountingMessage = null;
        NativeAccountingSubmissionOutcome = null;
        try
        {
            NativeAccountingPreview = await FinanceApiClient.PreviewSupplierBillAccountingAsync(
                companyId, SelectedBill.Id, BuildNativeAccountingRequest());
            NativeAccountingMessage = NativeAccountingPreview.IsReady
                ? FinanceText["TheEntryIsBalancedAndReadyTo"].Value
                : NativeAccountingPreview.Issues.FirstOrDefault(x => x.IsBlocking)?.Explanation;
        }
        catch (FinanceApiException ex) { NativeAccountingMessage = ex.Message; }
        finally { IsNativeAccountingSubmitting = false; }
    }

    private async Task SubmitNativeAccountingAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is not { } bill || !HasNativeAccountingCostAccount) return;
        IsNativeAccountingSubmitting = true;
        NativeAccountingMessage = null;
        NativeAccountingSubmissionOutcome = null;
        try
        {
            var input = BuildNativeAccountingRequest();
            var result = await FinanceApiClient.SubmitSupplierBillAccountingAsync(companyId, bill.Id, new()
            {
                FiscalPeriodId = input.FiscalPeriodId,
                VoucherSeriesCode = input.VoucherSeriesCode,
                ExchangeRate = input.ExchangeRate,
                Lines = input.Lines,
                ExpectedVersion = NativeAccountingState?.SourceVersion,
                IdempotencyKey = $"supplier-bill-accounting-submit:{bill.Id:N}:{Guid.NewGuid():N}"
            });
            if (SelectedBill != bill) return;
            NativeAccountingState = result.State;
            bill.Accounting = result.State;
            NativeAccountingSubmissionOutcome = result.IsIdempotentReplay
                ? new("BillAccountingApprovalAlreadyRequested", FinanceText["TheExistingApprovalRequestIsStillActive"], ApprovalId: result.ApprovalRequestId)
                : new("BillAccountingApprovalSubmitted", FinanceText["ApprovalWasRequestedForThisExactBill"], ApprovalId: result.ApprovalRequestId);
        }
        catch (FinanceApiException ex)
        {
            if (SelectedBill != bill) return;
            NativeAccountingSubmissionOutcome = ex.ReasonCode == "supplier_bill_evidence_required"
                ? new("BillAccountingApprovalNotSubmitted", FinanceText["BillAccountingSourceUnavailableHelp"],
                    IsError: true, NeedsSourceDocument: true)
                : new(ex.StatusCode is { } status && (int)status is >= 400 and < 500 && (int)status != 408
                    ? "BillAccountingApprovalNotSubmitted" : "BillAccountingApprovalNotConfirmed",
                    ex.Message, IsError: true);
        }
        finally { IsNativeAccountingSubmitting = false; }
    }

    private async Task PostNativeAccountingAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is not { } bill ||
            NativeAccountingState is not { CanPost: true, SourceVersion: long version } state) return;
        IsNativeAccountingSubmitting = true;
        NativeAccountingMessage = null;
        NativeAccountingSubmissionOutcome = null;
        try
        {
            var result = await FinanceApiClient.PostSupplierBillAccountingAsync(companyId, bill.Id, new()
            {
                ExpectedVersion = version,
                IdempotencyKey = $"supplier-bill-accounting-post:{bill.Id:N}:v{version}"
            });
            if (SelectedBill != bill) return;
            NativeAccountingState = result.State;
            bill.Accounting = result.State;
            NativeAccountingPreview = null;
            NativeAccountingMessage = result.IsIdempotentReplay
                ? FinanceText["ThisBillWasAlreadyPostedTheExisting"].Value
                : FinanceText["PostedInVirtualCompanyFortnoxExportRemains"].Value;
        }
        catch (FinanceApiException ex)
        {
            if (SelectedBill != bill) return;
            if (ex.ReasonCode == StaleAccountingApprovalCode)
            {
                NativeAccountingState = bill.Accounting = state with
                {
                    Status = "blocked",
                    CanPost = false,
                    CanSubmit = true,
                    BlockingReasonCode = StaleAccountingApprovalCode
                };
                NativeAccountingPreview = null;
            }
            else
            {
                NativeAccountingSubmissionOutcome = new("BillPostingNotConfirmed", ex.Message, IsError: true);
            }
        }
        finally { IsNativeAccountingSubmitting = false; }
    }

    private async Task CreateNativeCreditNoteAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null ||
            string.IsNullOrWhiteSpace(NativeCreditNoteNumber) || string.IsNullOrWhiteSpace(NativeCreditNoteReason)) return;
        IsNativeAccountingSubmitting = true;
        NativeAccountingMessage = null;
        NativeAccountingSubmissionOutcome = null;
        try
        {
            var input = BuildNativeAccountingRequest();
            var result = await FinanceApiClient.CreateNativeSupplierCreditNoteAsync(companyId, SelectedBill.Id, new()
            {
                CreditNoteNumber = NativeCreditNoteNumber,
                BillDate = DateOnly.FromDateTime(DateTime.Today),
                DueDate = DateOnly.FromDateTime(DateTime.Today),
                Reason = NativeCreditNoteReason,
                IdempotencyKey = $"supplier-credit:{SelectedBill.Id:N}:{NativeCreditNoteNumber.Trim().ToLowerInvariant()}",
                Accounting = input
            });
            NativeAccountingMessage = FinanceText["CreditNote0WasCreatedAndSent", NativeCreditNoteNumber].Value;
            NativeCreditNoteReason = string.Empty;
            await LoadBillsAsync(companyId);
        }
        catch (FinanceApiException ex) { NativeAccountingMessage = ex.Message; }
        finally { IsNativeAccountingSubmitting = false; }
    }

    private string BuildNativeJournalHref(Guid journalId) =>
        FinanceRoutes.WithCompanyContext($"{FinanceRoutes.AccountingJournal}?journalId={journalId:D}", AccessState.CompanyId);

    private sealed record NativeAccountingSubmissionFeedback(string TitleKey, string Message, bool IsError = false,
        bool NeedsSourceDocument = false, Guid? ApprovalId = null);

    private async Task DecideSubscriptionMatchAsync(Guid matchId, bool confirm)
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            return;
        }

        IsSubscriptionMatchSubmitting = true;
        SubscriptionContextMessage = null;
        try
        {
            BillSubscriptionContext = confirm
                ? await FinanceApiClient.ConfirmSupplierSubscriptionMatchAsync(companyId, matchId)
                : await FinanceApiClient.RejectSupplierSubscriptionMatchAsync(companyId, matchId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            SubscriptionContextMessage = ex.Message;
        }
        finally
        {
            IsSubscriptionMatchSubmitting = false;
        }
    }

    private string BuildSupplierSubscriptionHref(Guid subscriptionId) =>
        FinanceRoutes.WithCompanyContext(FinanceRoutes.SupplierSubscriptions, AccessState.CompanyId);
    private string BuildBillHref(Guid billId) => BuildFinancePath(FinanceRoutes.BuildBillDetailPath(billId, AccessState.CompanyId));
    private string BuildDocumentHref(Guid documentId) => $"/api/companies/{AccessState.CompanyId}/documents/{documentId}";
    private string BuildTransactionHref(Guid transactionId) =>
        BuildFinancePath(FinanceRoutes.BuildTransactionDetailPath(transactionId, AccessState.CompanyId));
    private string BuildBillReviewHref() =>
        BuildFinancePath(FinanceRoutes.WithCompanyContext(FinanceRoutes.SupplierBillsReview, AccessState.CompanyId));

    private void SetBillFilter(string filter)
    {
        ActiveBillFilter = string.IsNullOrWhiteSpace(filter) ? BillLifecycleFilters.All : filter;
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("filter", ActiveBillFilter));
    }

    private string FormatCurrency(decimal amount, string currency) => LocalMoney.Format(amount, currency);

    private string FormatFriendlyDate(DateTime value) =>
        value == default ? FinanceText["ReportingChartNotAvailable"].Value : LocalDateTime.Date(DateOnly.FromDateTime(value));

    private string FormatStatusLabel(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? FinanceText["Unknown"].Value
            : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(
                string.Join(" ", value.Trim().Replace("-", "_", StringComparison.Ordinal).Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    .ToLowerInvariant());

    private IReadOnlyList<BillFilterViewModel> BuildBillFilters() =>
        [
            BuildFilter(BillLifecycleFilters.All, FinanceText["All"].Value, Bills.Count),
            BuildFilter(BillLifecycleFilters.DueSoon, FinanceText["DueSoon"].Value, Bills.Count(IsDueSoonBill)),
            BuildFilter(BillLifecycleFilters.Overdue, FinanceText["ComplianceUiOverdue"].Value, Bills.Count(IsOverdueBill)),
            BuildFilter(BillLifecycleFilters.Unpaid, FinanceText["Unpaid"].Value, Bills.Count(IsOpenUnpaidBill)),
            BuildFilter(BillLifecycleFilters.Paid, FinanceText["OverviewPaid"].Value, Bills.Count(IsPaidBill)),
            BuildFilter(BillLifecycleFilters.Cancelled, FinanceText["ReportingStatus_cancelled"].Value, Bills.Count(IsCancelledBill))
        ];

    private BillFilterViewModel BuildFilter(string value, string label, int count) =>
        new(value, label, count, string.Equals(ActiveBillFilter, value, StringComparison.OrdinalIgnoreCase));

    private bool BillMatchesActiveFilter(FinanceBillResponse bill) =>
        NormalizeStatusToken(ActiveBillFilter) switch
        {
            BillLifecycleFilters.DueSoon => IsDueSoonBill(bill),
            BillLifecycleFilters.Overdue => IsOverdueBill(bill),
            BillLifecycleFilters.Unpaid => IsOpenUnpaidBill(bill),
            BillLifecycleFilters.Paid => IsPaidBill(bill),
            BillLifecycleFilters.Cancelled => IsCancelledBill(bill),
            _ => true
        };

    private BillListItemViewModel ToListItem(FinanceBillResponse bill, bool isSelected)
    {
        var paymentSummary = BuildPaymentSummary(bill.PaymentContext, bill.ProviderStatus, bill.Amount, bill.Currency);
        var effectiveSettlementStatus = ResolveEffectiveSettlementStatus(bill.SettlementStatus, bill.ProviderStatus, paymentSummary);
        var effectiveFallbackStatus = ResolveEffectiveFallbackStatus(bill.Status, bill.ProviderStatus, paymentSummary);
        var status = ResolveStatusPresentation(
            bill.PostingStatus,
            effectiveSettlementStatus,
            bill.DueStatus,
            bill.DocumentKind,
            effectiveFallbackStatus,
            paymentSummary?.IsPartiallyPaid == true,
            paymentSummary?.IsFullyPaid == true);
        var proposalStatus = ResolvePaymentProposalPresentation(bill.PaymentProposal);
        var correctionStatus = ResolveCorrectionListPresentation(bill.CorrectionActions);
        var enrichmentStatus = ResolveEnrichmentListPresentation(bill.EnrichmentAction);
        var secondaryStatus = enrichmentStatus ?? correctionStatus ?? proposalStatus;
        return new BillListItemViewModel(
            bill.Id,
            string.IsNullOrWhiteSpace(bill.BillNumber) ? FinanceText["Bill"].Value : bill.BillNumber,
            string.IsNullOrWhiteSpace(bill.CounterpartyName) ? FinanceText["SupplierNotAvailable"].Value : bill.CounterpartyName,
            FormatCurrency(bill.Amount, bill.Currency),
            FormatFriendlyDate(bill.ReceivedUtc),
            FormatFriendlyDate(bill.DueUtc),
            FinanceText["Received0Due1", FormatFriendlyDate(bill.ReceivedUtc), FormatFriendlyDate(bill.DueUtc)].Value,
            status.Label,
            status.Tone,
            status.Tone,
            secondaryStatus?.Label ?? (paymentSummary?.IsPartiallyPaid == true ? FinanceText["NeedsReview"].Value : null),
            secondaryStatus?.Tone ?? (paymentSummary?.IsPartiallyPaid == true ? "danger" : "neutral"),
            isSelected, bill.Source);
    }

    private BillDetailViewModel ToDetailViewModel(
        FinanceBillDetailResponse bill,
        FinanceTransactionPaymentContextResponse? listPaymentContext)
    {
        var paymentContext = SelectPaymentContext(bill.PaymentContext, listPaymentContext);
        var paymentSummary = BuildPaymentSummary(paymentContext, bill.ProviderStatus, bill.Amount, bill.Currency);
        var effectiveSettlementStatus = ResolveEffectiveSettlementStatus(bill.SettlementStatus, bill.ProviderStatus, paymentSummary);
        var effectiveFallbackStatus = ResolveEffectiveFallbackStatus(bill.Status, bill.ProviderStatus, paymentSummary);
        var status = ResolveStatusPresentation(
            bill.PostingStatus,
            effectiveSettlementStatus,
            bill.DueStatus,
            bill.DocumentKind,
            effectiveFallbackStatus,
            paymentSummary?.IsPartiallyPaid == true,
            paymentSummary?.IsFullyPaid == true);
        var needsPaymentReview = paymentSummary?.IsPartiallyPaid == true;
        var proposal = BuildPaymentProposalViewModel(bill.PaymentProposal);
        var sourceDocumentAttachment = BuildSourceDocumentAttachmentViewModel(bill.SourceDocumentAttachment, bill.LinkedDocument);
        var draftAction = BuildDraftActionViewModel(
            bill.DraftAction,
            bill.PostingStatus,
            effectiveSettlementStatus,
            bill.DocumentKind,
            effectiveFallbackStatus,
            paymentSummary?.RemainingAmount ?? bill.Amount);
        var correctionActions = BuildCorrectionActionsViewModel(
            bill.CorrectionActions,
            bill.PostingStatus,
            effectiveSettlementStatus,
            bill.DocumentKind,
            effectiveFallbackStatus);
        var enrichment = BuildEnrichmentViewModel(bill.EnrichmentAction);
        var canRequestPaymentProposal = CanRequestPaymentProposalAfter(proposal) &&
            IsPayableSupplierBill(
                bill.PostingStatus,
                effectiveSettlementStatus,
                bill.DocumentKind,
                effectiveFallbackStatus,
                paymentSummary?.RemainingAmount ?? bill.Amount);
        var paidExpensePosting = BuildPaidExpensePostingViewModel(bill.PaidExpensePostingAvailability);
        if (!string.Equals(bill.Source, "fortnox", StringComparison.OrdinalIgnoreCase))
            paidExpensePosting = paidExpensePosting with
            {
                Message = paidExpensePosting.Message.Replace("in Fortnox", "in retained booking records", StringComparison.Ordinal),
                BlockingReasons = paidExpensePosting.BlockingReasons.Select(x => x.Replace("in Fortnox", "in retained booking records", StringComparison.Ordinal)).ToArray()
            };
        return new BillDetailViewModel(
            string.IsNullOrWhiteSpace(bill.BillNumber) ? FinanceText["Bill"].Value : bill.BillNumber,
            string.IsNullOrWhiteSpace(bill.CounterpartyName) ? FinanceText["SupplierNotAvailable"].Value : bill.CounterpartyName,
            FormatCurrency(bill.Amount, bill.Currency),
            FormatFriendlyDate(bill.ReceivedUtc),
            FormatFriendlyDate(bill.DueUtc),
            status.Label,
            status.Tone,
            ResolveApprovalStatus(bill.Status),
            needsPaymentReview
                ? paymentSummary!.ReviewReason
                : bill.AgentInsights.Count == 0
                    ? FinanceText["NoWarningsAreLinkedToThisBill"].Value
                : FinanceText["BillAgentInsightsSubtitle"].Value,
            FormatDocumentKind(bill.DocumentKind),
            bill.Source == "spiris" ? [] : BuildSourceDetails(bill.ProviderStatus, bill.Currency),
            paymentSummary,
            proposal,
            sourceDocumentAttachment,
            draftAction,
            correctionActions,
            enrichment,
            canRequestPaymentProposal,
            paidExpensePosting,
            needsPaymentReview ? FinanceText["NeedsReview"].Value : null,
            needsPaymentReview ? "danger" : "neutral",
            (bill.RelatedTransactions ?? []).Select(ToRelatedTransactionViewModel).ToList());
    }

    private async Task SuggestEnrichmentAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            EnrichmentMessage = FinanceText["LauraEnrichmentCouldNotStartBecauseThe"].Value;
            return;
        }

        IsEnrichmentSubmitting = true;
        EnrichmentMessage = null;
        try
        {
            Logger.LogInformation(
                "Supplier bill enrichment suggestion request started from UI. CompanyId: {CompanyId}. BillId: {BillId}. BillNumber: {BillNumber}.",
                companyId,
                SelectedBill.Id,
                SelectedBill.BillNumber);
            var action = await FinanceApiClient.SuggestSupplierInvoiceEnrichmentAsync(companyId, SelectedBill.Id);
            SelectedBill.EnrichmentAction = action;
            EnrichmentMessage = string.IsNullOrWhiteSpace(action.ResponseSummary)
                ? FinanceText["LauraEnrichmentSuggestionsWereSentForApproval"].Value
                : action.ResponseSummary;
            await LoadBillsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            EnrichmentMessage = ex.Message;
            Logger.LogWarning(ex, "Supplier bill enrichment suggestion request failed in UI. CompanyId: {CompanyId}. BillId: {BillId}.", companyId, SelectedBill.Id);
        }
        finally
        {
            IsEnrichmentSubmitting = false;
        }
    }

    private async Task SyncEnrichmentAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            EnrichmentMessage = FinanceText["FortnoxEnrichmentSyncCouldNotStartBecause"].Value;
            return;
        }

        IsEnrichmentSyncSubmitting = true;
        EnrichmentMessage = null;
        try
        {
            Logger.LogInformation(
                "Supplier bill enrichment sync request started from UI. CompanyId: {CompanyId}. BillId: {BillId}. CurrentStatus: {Status}.",
                companyId,
                SelectedBill.Id,
                SelectedBill.EnrichmentAction?.Status);
            var action = await FinanceApiClient.SyncSupplierInvoiceEnrichmentAsync(companyId, SelectedBill.Id);
            SelectedBill.EnrichmentAction = action;
            EnrichmentMessage = string.IsNullOrWhiteSpace(action.ResponseSummary)
                ? FinanceText["FortnoxEnrichmentSyncStateWasRecorded"].Value
                : action.ResponseSummary;
            await LoadBillsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            EnrichmentMessage = ex.Message;
            Logger.LogWarning(ex, "Supplier bill enrichment sync request failed in UI. CompanyId: {CompanyId}. BillId: {BillId}.", companyId, SelectedBill.Id);
        }
        finally
        {
            IsEnrichmentSyncSubmitting = false;
        }
    }

    private async Task ReconcileSupplierInvoiceAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            EnrichmentMessage = FinanceText["ReconciliationCouldNotStartBecauseTheSelected"].Value;
            return;
        }

        IsReconciliationSubmitting = true;
        EnrichmentMessage = null;
        try
        {
            var action = await FinanceApiClient.ReconcileSupplierInvoiceAsync(companyId, SelectedBill.Id);
            SelectedBill.EnrichmentAction = action;
            EnrichmentMessage = action.ReconciliationWarnings.Count == 0
                ? FinanceText["NoReconciliationWarningsWereFound"].Value
                : FinanceText["ReconciliationWarningsWereRefreshed"].Value;
            await LoadBillsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            EnrichmentMessage = ex.Message;
            Logger.LogWarning(ex, "Supplier bill reconciliation request failed in UI. CompanyId: {CompanyId}. BillId: {BillId}.", companyId, SelectedBill.Id);
        }
        finally
        {
            IsReconciliationSubmitting = false;
        }
    }

    private async Task UpdateFortnoxDraftAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            Logger.LogWarning(
                "Supplier bill Fortnox draft update click ignored because context is missing. CompanyId: {CompanyId}. HasSelectedBill: {HasSelectedBill}.",
                AccessState.CompanyId,
                SelectedBill is not null);
            DraftActionMessage = FinanceText["FortnoxDraftUpdateCouldNotStartBecause"].Value;
            return;
        }

        Logger.LogInformation(
            "Supplier bill Fortnox draft update request started from UI. CompanyId: {CompanyId}. BillId: {BillId}. BillNumber: {BillNumber}. PostingStatus: {PostingStatus}. DraftActionStatus: {DraftActionStatus}.",
            companyId,
            SelectedBill.Id,
            SelectedBill.BillNumber,
            SelectedBill.PostingStatus,
            SelectedBill.DraftAction?.Status);

        IsDraftUpdateSubmitting = true;
        DraftActionMessage = null;
        try
        {
            var action = await FinanceApiClient.UpdateSupplierBillFortnoxDraftAsync(companyId, SelectedBill.Id);
            SelectedBill.DraftAction = action;
            DraftActionMessage = string.IsNullOrWhiteSpace(action.ResponseSummary)
                ? FinanceText["FortnoxDraftUpdateStateWasRecorded"].Value
                : action.ResponseSummary;
            Logger.LogInformation(
                "Supplier bill Fortnox draft update request completed from UI. CompanyId: {CompanyId}. BillId: {BillId}. ActionId: {ActionId}. Status: {Status}. ProviderKey: {ProviderKey}.",
                companyId,
                SelectedBill.Id,
                action.Id,
                action.Status,
                action.ProviderKey);
            await LoadBillsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            DraftActionMessage = ex.Message;
            Logger.LogWarning(
                ex,
                "Supplier bill Fortnox draft update request failed in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        catch (Exception ex)
        {
            DraftActionMessage = FinanceText["FortnoxDraftUpdateFailedBeforeTheRequest"].Value;
            Logger.LogError(
                ex,
                "Supplier bill Fortnox draft update request failed unexpectedly in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        finally
        {
            IsDraftUpdateSubmitting = false;
        }
    }

    private async Task BookkeepFortnoxDraftAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            Logger.LogWarning(
                "Supplier bill Fortnox bookkeeping click ignored because context is missing. CompanyId: {CompanyId}. HasSelectedBill: {HasSelectedBill}.",
                AccessState.CompanyId,
                SelectedBill is not null);
            DraftActionMessage = FinanceText["FortnoxBookkeepingCouldNotStartBecauseThe"].Value;
            return;
        }

        Logger.LogInformation(
            "Supplier bill Fortnox bookkeeping request started from UI. CompanyId: {CompanyId}. BillId: {BillId}. BillNumber: {BillNumber}. PostingStatus: {PostingStatus}. DraftActionStatus: {DraftActionStatus}.",
            companyId,
            SelectedBill.Id,
            SelectedBill.BillNumber,
            SelectedBill.PostingStatus,
            SelectedBill.DraftAction?.Status);

        IsDraftBookkeepingSubmitting = true;
        DraftActionMessage = null;
        try
        {
            var action = await FinanceApiClient.BookkeepSupplierBillFortnoxDraftAsync(companyId, SelectedBill.Id);
            SelectedBill.DraftAction = action;
            DraftActionMessage = string.IsNullOrWhiteSpace(action.ResponseSummary)
                ? FinanceText["FortnoxBookkeepingStateWasRecorded"].Value
                : action.ResponseSummary;
            Logger.LogInformation(
                "Supplier bill Fortnox bookkeeping request completed from UI. CompanyId: {CompanyId}. BillId: {BillId}. ActionId: {ActionId}. Status: {Status}. ProviderKey: {ProviderKey}.",
                companyId,
                SelectedBill.Id,
                action.Id,
                action.Status,
                action.ProviderKey);
            await LoadBillsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            DraftActionMessage = ex.Message;
            Logger.LogWarning(
                ex,
                "Supplier bill Fortnox bookkeeping request failed in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        catch (Exception ex)
        {
            DraftActionMessage = FinanceText["FortnoxBookkeepingFailedBeforeTheRequestCompleted"].Value;
            Logger.LogError(
                ex,
                "Supplier bill Fortnox bookkeeping request failed unexpectedly in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        finally
        {
            IsDraftBookkeepingSubmitting = false;
        }
    }

    private async Task RefreshAfterBillDecisionAsync(ApprovalRequestViewModel decision)
    {
        if (AccessState.CompanyId is not Guid companyId || companyId != decision.CompanyId ||
            SelectedBill is not { } bill || bill.Id != BillId)
        {
            return;
        }

        DecisionFeedback = decision.Status == "pending"
            ? FinanceText["ApprovalRecordedTheNextApprovalStepIs"].Value
            : FinanceText["Approval0", FormatStatusLabel(decision.Status)].Value;
        if (bill.PostingApproval?.Id == decision.Id)
            postingApprovalInReview = decision.Id;
        PaymentProposalMessage = CorrectionActionMessage = EnrichmentMessage = null;
        await Task.WhenAll(LoadBillsAsync(companyId), LoadDetailAsync(companyId, bill.Id));
    }

    private async Task PostPaidSupplierBillExpenseAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            Logger.LogWarning(
                "Paid supplier bill expense posting click ignored because context is missing. CompanyId: {CompanyId}. HasSelectedBill: {HasSelectedBill}.",
                AccessState.CompanyId,
                SelectedBill is not null);
            DraftActionMessage = FinanceText["LauraCouldNotPostThisExpenseBecause"].Value;
            return;
        }

        Logger.LogInformation(
            "Paid supplier bill expense posting request started from UI. CompanyId: {CompanyId}. BillId: {BillId}. BillNumber: {BillNumber}. PostingStatus: {PostingStatus}. DraftActionStatus: {DraftActionStatus}.",
            companyId,
            SelectedBill.Id,
            SelectedBill.BillNumber,
            SelectedBill.PostingStatus,
            SelectedBill.DraftAction?.Status);

        IsPaidExpensePostingSubmitting = true;
        DraftActionMessage = null;
        try
        {
            var posting = await FinanceApiClient.PostPaidSupplierBillExpenseAsync(companyId, SelectedBill.Id);
            SelectedBill.DraftAction = posting.DraftAction;
            DraftActionMessage = string.IsNullOrWhiteSpace(posting.Summary)
                ? FinanceText["LauraRecordedTheExpensePostingState"].Value
                : posting.Summary;
            Logger.LogInformation(
                "Paid supplier bill expense posting request completed from UI. CompanyId: {CompanyId}. BillId: {BillId}. DraftActionId: {DraftActionId}. Status: {Status}. Posted: {Posted}.",
                companyId,
                SelectedBill.Id,
                posting.DraftActionId,
                posting.Status,
                posting.Posted);
            await LoadBillsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            DraftActionMessage = ex.Message;
            Logger.LogWarning(
                ex,
                "Paid supplier bill expense posting request failed in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        catch (Exception ex)
        {
            DraftActionMessage = FinanceText["LauraCouldNotPostTheExpenseBefore"].Value;
            Logger.LogError(
                ex,
                "Paid supplier bill expense posting request failed unexpectedly in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        finally
        {
            IsPaidExpensePostingSubmitting = false;
        }
    }

    private async Task AttachSourceDocumentAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            Logger.LogWarning(
                "Supplier bill source document attachment click ignored because context is missing. CompanyId: {CompanyId}. HasSelectedBill: {HasSelectedBill}.",
                AccessState.CompanyId,
                SelectedBill is not null);
            SourceDocumentAttachmentMessage = FinanceText["SourceDocumentAttachmentCouldNotStartBecause"].Value;
            return;
        }

        Logger.LogInformation(
            "Supplier bill source document attachment request started from UI. CompanyId: {CompanyId}. BillId: {BillId}. BillNumber: {BillNumber}. CurrentStatus: {Status}. HasLinkedDocument: {HasLinkedDocument}.",
            companyId,
            SelectedBill.Id,
            SelectedBill.BillNumber,
            SelectedBill.SourceDocumentAttachment?.Status,
            SelectedBill.LinkedDocument.Document is not null);

        IsSourceDocumentAttachmentSubmitting = true;
        SourceDocumentAttachmentMessage = null;
        try
        {
            var attachment = await FinanceApiClient.AttachSupplierBillSourceDocumentAsync(companyId, SelectedBill.Id);
            SelectedBill.SourceDocumentAttachment = attachment;
            SourceDocumentAttachmentMessage = string.IsNullOrWhiteSpace(attachment.ResponseSummary)
                ? FinanceText["SourceDocumentAttachmentStateWasRecorded"].Value
                : attachment.ResponseSummary;
            Logger.LogInformation(
                "Supplier bill source document attachment request completed from UI. CompanyId: {CompanyId}. BillId: {BillId}. AttachmentId: {AttachmentId}. Status: {Status}. ProviderKey: {ProviderKey}.",
                companyId,
                SelectedBill.Id,
                attachment.Id,
                attachment.Status,
                attachment.ProviderKey);
            await LoadBillsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            SourceDocumentAttachmentMessage = ex.Message;
            Logger.LogWarning(
                ex,
                "Supplier bill source document attachment request failed in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        catch (Exception ex)
        {
            SourceDocumentAttachmentMessage = FinanceText["SourceDocumentAttachmentFailedBeforeTheRequest"].Value;
            Logger.LogError(
                ex,
                "Supplier bill source document attachment request failed unexpectedly in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        finally
        {
            IsSourceDocumentAttachmentSubmitting = false;
        }
    }

    private async Task RequestPaymentProposalAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            Logger.LogWarning(
                "Supplier bill payment proposal click ignored because context is missing. CompanyId: {CompanyId}. HasSelectedBill: {HasSelectedBill}.",
                AccessState.CompanyId,
                SelectedBill is not null);
            PaymentProposalMessage = FinanceText["PaymentApprovalCouldNotStartBecauseThe"].Value;
            return;
        }

        Logger.LogInformation(
            "Supplier bill payment proposal request started from UI. CompanyId: {CompanyId}. BillId: {BillId}. BillNumber: {BillNumber}. Amount: {Amount}. SettlementStatus: {SettlementStatus}. PaidAmount: {PaidAmount}. RemainingAmount: {RemainingAmount}.",
            companyId,
            SelectedBill.Id,
            SelectedBill.BillNumber,
            SelectedBill.Amount,
            SelectedBill.SettlementStatus,
            SelectedBill.PaymentContext?.PaidAmount,
            SelectedBill.PaymentContext?.RemainingAmount);

        IsPaymentProposalSubmitting = true;
        PaymentProposalMessage = null;
        try
        {
            var proposal = await FinanceApiClient.RequestSupplierBillPaymentProposalAsync(companyId, SelectedBill.Id);
            SelectedBill.PaymentProposal = proposal;
            PaymentProposalMessage = FinanceText["PaymentProposalSentForApprovalNoPayment"].Value;
            Logger.LogInformation(
                "Supplier bill payment proposal request completed from UI. CompanyId: {CompanyId}. BillId: {BillId}. ProposalId: {ProposalId}. Status: {Status}. Amount: {Amount}. ApprovalRequestId: {ApprovalRequestId}.",
                companyId,
                SelectedBill.Id,
                proposal.Id,
                proposal.Status,
                proposal.Amount,
                proposal.ApprovalRequestId);
            await LoadBillsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            PaymentProposalMessage = ex.Message;
            Logger.LogWarning(
                ex,
                "Supplier bill payment proposal request failed in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        catch (Exception ex)
        {
            PaymentProposalMessage = FinanceText["PaymentApprovalFailedBeforeTheRequestCompleted"].Value;
            Logger.LogError(
                ex,
                "Supplier bill payment proposal request failed unexpectedly in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        finally
        {
            IsPaymentProposalSubmitting = false;
        }
    }

    private async Task ExportPaymentInstructionAsync(string exportMode)
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            Logger.LogWarning(
                "Supplier bill payment export click ignored because context is missing. CompanyId: {CompanyId}. HasSelectedBill: {HasSelectedBill}.",
                AccessState.CompanyId,
                SelectedBill is not null);
            PaymentExportMessage = FinanceText["PaymentExportCouldNotStartBecauseThe"].Value;
            return;
        }

        Logger.LogInformation(
            "Supplier bill payment export request started from UI. CompanyId: {CompanyId}. BillId: {BillId}. BillNumber: {BillNumber}. ProposalStatus: {ProposalStatus}. ExportMode: {ExportMode}. ExportStatus: {ExportStatus}.",
            companyId,
            SelectedBill.Id,
            SelectedBill.BillNumber,
            SelectedBill.PaymentProposal?.Status,
            exportMode,
            SelectedBill.PaymentProposal?.ExportStatus);

        IsPaymentExportSubmitting = true;
        PaymentExportMessage = null;
        try
        {
            var proposal = await FinanceApiClient.ExportSupplierBillPaymentInstructionAsync(companyId, SelectedBill.Id, exportMode);
            SelectedBill.PaymentProposal = proposal;
            PaymentExportMessage = string.IsNullOrWhiteSpace(proposal.ExportResponseSummary)
                ? FinanceText["PaymentExportStateWasRecordedNoPayment"].Value
                : proposal.ExportResponseSummary;
            Logger.LogInformation(
                "Supplier bill payment export request completed from UI. CompanyId: {CompanyId}. BillId: {BillId}. ProposalId: {ProposalId}. ExportMode: {ExportMode}. ExportStatus: {ExportStatus}. ProviderKey: {ProviderKey}.",
                companyId,
                SelectedBill.Id,
                proposal.Id,
                proposal.ExportMode,
                proposal.ExportStatus,
                proposal.ExportProviderKey);
            await LoadBillsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            PaymentExportMessage = ex.Message;
            Logger.LogWarning(
                ex,
                "Supplier bill payment export request failed in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        catch (Exception ex)
        {
            PaymentExportMessage = FinanceText["PaymentExportFailedBeforeTheRequestCompleted"].Value;
            Logger.LogError(
                ex,
                "Supplier bill payment export request failed unexpectedly in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        finally
        {
            IsPaymentExportSubmitting = false;
        }
    }

    private async Task CancelSupplierInvoiceAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            Logger.LogWarning(
                "Supplier bill cancellation click ignored because context is missing. CompanyId: {CompanyId}. HasSelectedBill: {HasSelectedBill}.",
                AccessState.CompanyId,
                SelectedBill is not null);
            CorrectionActionMessage = FinanceText["CancellationCouldNotStartBecauseTheSelected"].Value;
            return;
        }

        Logger.LogInformation(
            "Supplier bill cancellation request started from UI. CompanyId: {CompanyId}. BillId: {BillId}. BillNumber: {BillNumber}. PostingStatus: {PostingStatus}. SettlementStatus: {SettlementStatus}.",
            companyId,
            SelectedBill.Id,
            SelectedBill.BillNumber,
            SelectedBill.PostingStatus,
            SelectedBill.SettlementStatus);

        IsCancellationSubmitting = true;
        CorrectionActionMessage = null;
        try
        {
            var action = await FinanceApiClient.CancelSupplierInvoiceAsync(companyId, SelectedBill.Id);
            ReplaceCorrectionAction(action);
            CorrectionActionMessage = string.IsNullOrWhiteSpace(action.ResponseSummary)
                ? FinanceText["CancellationStateWasRecorded"].Value
                : action.ResponseSummary;
            Logger.LogInformation(
                "Supplier bill cancellation request completed from UI. CompanyId: {CompanyId}. BillId: {BillId}. ActionId: {ActionId}. Status: {Status}. ProviderKey: {ProviderKey}.",
                companyId,
                SelectedBill.Id,
                action.Id,
                action.Status,
                action.ProviderKey);
            await LoadBillsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            CorrectionActionMessage = ex.Message;
            Logger.LogWarning(
                ex,
                "Supplier bill cancellation request failed in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        catch (Exception ex)
        {
            CorrectionActionMessage = FinanceText["CancellationFailedBeforeTheRequestCompletedCheck"].Value;
            Logger.LogError(
                ex,
                "Supplier bill cancellation request failed unexpectedly in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        finally
        {
            IsCancellationSubmitting = false;
        }
    }

    private async Task CreateSupplierCreditNoteAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedBill is null)
        {
            Logger.LogWarning(
                "Supplier bill credit note click ignored because context is missing. CompanyId: {CompanyId}. HasSelectedBill: {HasSelectedBill}.",
                AccessState.CompanyId,
                SelectedBill is not null);
            CorrectionActionMessage = FinanceText["CreditNoteCreationCouldNotStartBecause"].Value;
            return;
        }

        Logger.LogInformation(
            "Supplier bill credit note request started from UI. CompanyId: {CompanyId}. BillId: {BillId}. BillNumber: {BillNumber}. PostingStatus: {PostingStatus}. SettlementStatus: {SettlementStatus}.",
            companyId,
            SelectedBill.Id,
            SelectedBill.BillNumber,
            SelectedBill.PostingStatus,
            SelectedBill.SettlementStatus);

        IsCreditNoteSubmitting = true;
        CorrectionActionMessage = null;
        try
        {
            var action = await FinanceApiClient.CreateSupplierCreditNoteAsync(companyId, SelectedBill.Id);
            ReplaceCorrectionAction(action);
            CorrectionActionMessage = string.IsNullOrWhiteSpace(action.ResponseSummary)
                ? FinanceText["CreditNoteStateWasRecorded"].Value
                : action.ResponseSummary;
            Logger.LogInformation(
                "Supplier bill credit note request completed from UI. CompanyId: {CompanyId}. BillId: {BillId}. ActionId: {ActionId}. Status: {Status}. ProviderCreditNoteNumber: {ProviderCreditNoteNumber}.",
                companyId,
                SelectedBill.Id,
                action.Id,
                action.Status,
                action.ProviderCreditNoteNumber);
            await LoadBillsAsync(companyId);
            await LoadDetailAsync(companyId, SelectedBill.Id);
        }
        catch (FinanceApiException ex)
        {
            CorrectionActionMessage = ex.Message;
            Logger.LogWarning(
                ex,
                "Supplier bill credit note request failed in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        catch (Exception ex)
        {
            CorrectionActionMessage = FinanceText["CreditNoteCreationFailedBeforeTheRequest"].Value;
            Logger.LogError(
                ex,
                "Supplier bill credit note request failed unexpectedly in UI. CompanyId: {CompanyId}. BillId: {BillId}.",
                companyId,
                SelectedBill.Id);
        }
        finally
        {
            IsCreditNoteSubmitting = false;
        }
    }

    private void ReplaceCorrectionAction(SupplierInvoiceCorrectionActionResponse action)
    {
        if (SelectedBill is null)
        {
            return;
        }

        SelectedBill.CorrectionActions = [.. (SelectedBill.CorrectionActions ?? []).Where(x => !string.Equals(x.ActionType, action.ActionType, StringComparison.OrdinalIgnoreCase)), action];
    }

    private FinanceTransactionPaymentContextResponse? SelectPaymentContext(
        FinanceTransactionPaymentContextResponse? detailContext,
        FinanceTransactionPaymentContextResponse? listContext)
    {
        if (HasPaymentEvidence(detailContext))
        {
            return detailContext;
        }

        return HasPaymentEvidence(listContext) ? listContext : detailContext ?? listContext;
    }

    private bool HasPaymentEvidence(FinanceTransactionPaymentContextResponse? paymentContext) =>
        paymentContext is not null &&
        (paymentContext.IsPartiallyPaid ||
         paymentContext.PaidAmount > 0m ||
         paymentContext.RemainingAmount > 0m && paymentContext.RemainingAmount < paymentContext.TotalAmount);

    private BillRelatedTransactionViewModel ToRelatedTransactionViewModel(FinanceInvoiceRelatedTransactionResponse transaction)
    {
        var isPayment = IsPaymentTransaction(transaction.TransactionType);
        return new BillRelatedTransactionViewModel(
            transaction.Id,
            FormatFriendlyDate(transaction.TransactionUtc),
            string.IsNullOrWhiteSpace(transaction.Description) ? FormatStatusLabel(transaction.TransactionType) : transaction.Description,
            FormatStatusLabel(transaction.TransactionType),
            string.IsNullOrWhiteSpace(transaction.ExternalReference) ? FinanceText["NoReference"].Value : transaction.ExternalReference,
            FormatCurrency(transaction.Amount, transaction.Currency),
            isPayment ? FinanceText["AdvancedPayment"].Value : FinanceText["BillEntry"].Value,
            isPayment ? "success" : "info");
    }

    private BillPaymentSummaryViewModel? BuildPaymentSummary(
        FinanceTransactionPaymentContextResponse? paymentContext,
        string? providerStatus,
        decimal billAmount,
        string currency)
    {
        var contextSummary = paymentContext is null
            ? null
            : BuildPaymentSummary(
                paymentContext.PaidAmount,
                paymentContext.TotalAmount,
                paymentContext.RemainingAmount,
                paymentContext.Currency,
                paymentContext.IsPartiallyPaid);
        var providerSummary = BuildPaymentSummaryFromProviderStatus(providerStatus, billAmount, currency);

        if (providerSummary is not null && HasProviderBalanceStatus(providerStatus))
        {
            return providerSummary;
        }

        if (contextSummary?.IsPartiallyPaid == true || contextSummary?.IsFullyPaid == true || contextSummary?.PaidAmount > 0m)
        {
            return contextSummary;
        }

        return providerSummary ?? contextSummary;
    }

    private BillPaymentSummaryViewModel? BuildPaymentSummaryFromProviderStatus(
        string? providerStatus,
        decimal billAmount,
        string currency)
    {
        if (string.IsNullOrWhiteSpace(providerStatus))
        {
            return null;
        }

        var values = ParseProviderStatus(providerStatus);
        if (values.TryGetValue("balance", out var balanceValue) &&
            decimal.TryParse(balanceValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var remainingAmount))
        {
            var totalAmount = decimal.Round(Math.Abs(billAmount), 2, MidpointRounding.AwayFromZero);
            var normalizedRemaining = Math.Max(0m, decimal.Round(Math.Abs(remainingAmount), 2, MidpointRounding.AwayFromZero));
            var paidAmount = Math.Max(0m, decimal.Round(totalAmount - normalizedRemaining, 2, MidpointRounding.AwayFromZero));
            var isPartiallyPaid = paidAmount > 0m && normalizedRemaining > 0m;
            return BuildPaymentSummary(paidAmount, totalAmount, normalizedRemaining, currency, isPartiallyPaid);
        }

        if (TryGetBool(values, "fullyPaid", out var fullyPaid) && fullyPaid)
        {
            var totalAmount = decimal.Round(Math.Abs(billAmount), 2, MidpointRounding.AwayFromZero);
            return BuildPaymentSummary(totalAmount, totalAmount, 0m, currency, false);
        }

        return null;
    }

    private PaymentProposalViewModel? BuildPaymentProposalViewModel(SupplierInvoicePaymentProposalResponse? proposal)
    {
        if (proposal is null)
        {
            return null;
        }

        var status = NormalizeStatusToken(proposal.Status);
        var exportMode = NormalizeStatusToken(proposal.ExportMode);
        var exportStatus = NormalizeStatusToken(proposal.ExportStatus);
        var needsFortnoxBookkeep = NeedsFortnoxBookkeep(proposal);
        var canUpgradeManualPaymentFile =
            status == "ready_for_payment" &&
            exportStatus == "export_requested" &&
            exportMode == "prepare_payment_file";
        var (exportLabel, exportTone, canExport) = exportStatus switch
        {
            "export_requested" when exportMode == "prepare_payment_file" => (FinanceText["ManualPaymentFileRequired"].Value, "warning", false),
            "export_requested" when exportMode == "manual_export" => (FinanceText["ManualExportRequired"].Value, "warning", false),
            "export_requested" => (FinanceText["ReadyToRegisterInFortnox"].Value, "warning", status == "ready_for_payment"),
            "exported" when needsFortnoxBookkeep => (FinanceText["FinalizeInFortnox"].Value, "warning", true),
            "exported" when exportMode == "prepare_payment_file" => (FinanceText["PaymentFilePrepared"].Value, "success", false),
            "exported" => (FinanceText["PaymentBookedInFortnox"].Value, "success", false),
            "failed" when exportMode == "prepare_payment_file" => (FinanceText["PaymentFileFailed"].Value, "danger", true),
            "failed" => (FinanceText["ExportFailed"].Value, "danger", true),
            "cancelled" => (FinanceText["ExportCancelled"].Value, "neutral", false),
            _ => (FinanceText["NotExported"].Value, "neutral", status == "ready_for_payment")
        };
        var exportActionLabel = canUpgradeManualPaymentFile
            ? FinanceText["RegisterPaymentInFortnox"].Value
            : exportMode == "prepare_payment_file"
                ? FinanceText["RetryPaymentFile"].Value
            : needsFortnoxBookkeep
                ? FinanceText["FinalizePaymentInFortnox"].Value
                : FinanceText["RegisterPaymentInFortnox"].Value;
        var canPreparePaymentFile =
            status == "ready_for_payment" &&
            !needsFortnoxBookkeep &&
            exportStatus is "" or "not_exported" or "failed" &&
            (exportStatus != "failed" || exportMode == "prepare_payment_file");
        var canRegisterPayment =
            status == "ready_for_payment" &&
            (canExport || canUpgradeManualPaymentFile || exportStatus is "" or "not_exported" or "failed") &&
            (exportMode != "prepare_payment_file" || canUpgradeManualPaymentFile);
        var (label, tone, description) = status switch
        {
            "awaiting_approval" => (FinanceText["AwaitingApproval"].Value, "warning", FinanceText["PaymentProposalIsWaitingForApprovalBefore"].Value),
            "ready_for_payment" => (FinanceText["ReadyForPaymentExport"].Value, "success", FinanceText["PaymentProposalWasApprovedNoPaymentHas"].Value),
            "rejected" => (FinanceText["TreasuryRejected"].Value, "danger", FinanceText["PaymentProposalWasRejected"].Value),
            "cancelled" => (FinanceText["ReportingStatus_cancelled"].Value, "neutral", FinanceText["PaymentProposalWasCancelled"].Value),
            "exported" => (FinanceText["ComplianceUiExported"].Value, "info", FinanceText["PaymentProposalHasBeenExported"].Value),
            _ => (FinanceText["Value_draft"].Value, "neutral", FinanceText["PaymentProposalHasBeenCreatedButIs"].Value)
        };

        return new PaymentProposalViewModel(
            proposal.Id,
            proposal.Amount,
            proposal.Currency,
            proposal.DueUtc,
            status,
            label,
            tone,
            description,
            FormatCurrency(proposal.Amount, proposal.Currency),
            FormatFriendlyDate(proposal.DueUtc),
            string.IsNullOrWhiteSpace(proposal.PaymentReference) ? FinanceText["NoReference"].Value : proposal.PaymentReference,
            proposal.ApprovalRequestId,
            proposal.TaskId,
            exportMode,
            exportStatus,
            exportLabel,
            exportTone,
            canExport || canRegisterPayment,
            canPreparePaymentFile,
            canRegisterPayment,
            exportActionLabel,
            proposal.ExportProviderKey,
            proposal.ExportResponseSummary,
            proposal.ExportRequestedUtc,
            needsFortnoxBookkeep);
    }

    private SupplierBillProgressViewModel BuildSupplierBillProgress(BillDetailViewModel detail)
    {
        if (SelectedBill is null)
        {
            return new SupplierBillProgressViewModel([], null);
        }

        var billStatus = NormalizeStatusToken(SelectedBill.Status);
        var postingStatus = NormalizeStatusToken(SelectedBill.PostingStatus);
        var supplierConfirmed = SelectedBill.CounterpartyId != Guid.Empty &&
            !string.IsNullOrWhiteSpace(SelectedBill.CounterpartyName);
        var detailsChecked = SelectedBill.Amount != 0m &&
            SelectedBill.DueUtc != default &&
            !string.IsNullOrWhiteSpace(SelectedBill.BillNumber);
        var billApproved = billStatus is "approved" or "paid" or "booked" ||
            !UsesInternalLedger && (detail.PaymentProposal is not null || detail.DraftAction.StatusTone == "success");
        var sentToFortnox = string.Equals(SelectedBill.Source, "fortnox", StringComparison.OrdinalIgnoreCase) ||
            detail.DraftAction.StatusTone == "success";
        var paymentStatus = detail.PaymentProposal?.Status ?? string.Empty;
        var paymentApprovalComplete = paymentStatus is "ready_for_payment" or "exported";
        var paymentApprovalBlocked = paymentStatus is "rejected" or "cancelled";
        var paymentRegistrationComplete = detail.PaymentProposal is
        {
            ExportStatus: "exported",
            NeedsFortnoxBookkeep: false
        };
        var paymentRegistrationFailed = detail.PaymentProposal?.ExportTone == "danger";
        var settled = detail.PaymentSummary?.IsFullyPaid == true ||
            NormalizeStatusToken(SelectedBill.SettlementStatus) == "paid";
        var workflowStopped = billStatus is "cancelled" or "credited";

        ProgressDefinition[] definitions =
        [
            new ProgressDefinition(
                ProgressKeys.Received,
                FinanceText["InvoiceReceived"].Value,
                FinanceText["TheSupplierInvoiceIsAvailableInVirtual"].Value,
                true,
                FinanceText["Received0", detail.DisplayReceivedDate].Value),
            new ProgressDefinition(
                ProgressKeys.Checked,
                FinanceText["DetailsChecked"].Value,
                detailsChecked
                    ? FinanceText["TheInvoiceNumberAmountAndDueDate"].Value
                    : FinanceText["CheckTheInvoiceNumberAmountAndDue"].Value,
                detailsChecked,
                detailsChecked ? FinanceText["CoreInvoiceDetailsAvailable"].Value : FinanceText["InvoiceDetailsNeedAttention"].Value),
            new ProgressDefinition(
                ProgressKeys.Supplier,
                FinanceText["SupplierConfirmed"].Value,
                supplierConfirmed
                    ? FinanceText["0IsLinkedToThisBill", detail.DisplaySupplierName].Value
                    : FinanceText["ConfirmWhichSupplierIssuedThisInvoice"].Value,
                supplierConfirmed,
                supplierConfirmed ? detail.DisplaySupplierName : FinanceText["SupplierMissing"].Value),
            new ProgressDefinition(
                ProgressKeys.BillApproval,
                FinanceText["SupplierBillBusinessReview"].Value,
                billApproved
                    ? FinanceText["TheSupplierBillHasPassedBusinessReview"].Value
                    : FinanceText["ReviewAndApproveTheBillBeforeIt"].Value,
                billApproved,
                billApproved ? FinanceText["BusinessReviewComplete"].Value : workflowStopped ? FinanceText["BillClosed"].Value : FinanceText["ApprovalRequired"].Value,
                workflowStopped),
            .. (UsesInternalLedger ? BuildNativeAccountingProgress() : [new ProgressDefinition(
                ProgressKeys.Fortnox,
                FinanceText["SentToFortnox"].Value,
                sentToFortnox
                    ? FinanceText["TheSupplierInvoiceHasBeenCreatedOr"].Value
                    : FinanceText["CreateOrUpdateTheSupplierInvoiceIn"].Value,
                sentToFortnox,
                detail.DraftAction.StatusLabel,
                Failed: detail.DraftAction.StatusTone == "danger")]),
            new ProgressDefinition(
                ProgressKeys.PaymentApproval,
                FinanceText["PaymentApproved"].Value,
                paymentApprovalComplete
                    ? FinanceText["ThePaymentProposalHasBeenApproved"].Value
                    : paymentApprovalBlocked
                        ? FinanceText["ThePaymentProposalWasNotApprovedReview"].Value
                        : detail.PaymentProposal is null
                            ? FinanceText["CreateAPaymentProposalAndSendIt"].Value
                            : FinanceText["ADecisionIsNeededBeforeThePayment"].Value,
                paymentApprovalComplete,
                paymentApprovalComplete ? FinanceText["TreasuryApproved"].Value : paymentApprovalBlocked ? FinanceText["NotApproved"].Value : detail.PaymentProposal?.StatusLabel ?? FinanceText["NotStarted"].Value,
                paymentApprovalBlocked),
            new ProgressDefinition(
                ProgressKeys.PaymentRegistration,
                FinanceText["PaymentRegistered"].Value,
                paymentRegistrationComplete
                    ? FinanceText["TheApprovedPaymentHasBeenRegisteredAnd"].Value
                    : FinanceText[UsesInternalLedger ? "SupplierBillRegisterApprovedPayment" : "RegisterTheApprovedPaymentInFortnoxOr"].Value,
                paymentRegistrationComplete,
                paymentRegistrationComplete ? FinanceText["Registered"].Value : detail.PaymentProposal?.ExportLabel ?? FinanceText["NotStarted"].Value,
                Failed: paymentRegistrationFailed),
            new ProgressDefinition(
                ProgressKeys.Settled,
                FinanceText["PaidAndReconciled"].Value,
                settled
                    ? FinanceText["TheBillIsPaidAndNoBalance"].Value
                    : FinanceText["MatchTheBankTransactionWhenPaymentIs"].Value,
                settled,
                settled ? FinanceText["Complete"].Value : FinanceText["WaitingForPayment"].Value)
        ];

        var currentIndex = Array.FindIndex(definitions, definition => !definition.Completed);
        var currentKey = currentIndex >= 0 ? definitions[currentIndex].Key : null;
        var steps = definitions.Select((definition, index) =>
        {
            var state = definition.Completed
                ? SupplierBillProgressStates.Completed
                : index == currentIndex
                    ? definition.Blocked
                        ? SupplierBillProgressStates.Blocked
                        : definition.Failed
                            ? SupplierBillProgressStates.Failed
                            : SupplierBillProgressStates.Current
                    : SupplierBillProgressStates.Upcoming;
            var statusLabel = state switch
            {
                SupplierBillProgressStates.Completed => FinanceText["Complete"].Value,
                SupplierBillProgressStates.Blocked => FinanceText["Stopped"].Value,
                SupplierBillProgressStates.Failed => FinanceText["RetryNeeded"].Value,
                SupplierBillProgressStates.Current => FinanceText["ActionNeeded"].Value,
                _ => FinanceText["Upcoming"].Value
            };

            return new SupplierBillProgressStep(
                definition.Key,
                definition.Title,
                definition.Description,
                state,
                statusLabel,
                definition.SupportingText,
                definition.Completed ? SelectedBill.CompletionActors?.GetValueOrDefault(definition.Key) : null);
        }).ToList();

        return new SupplierBillProgressViewModel(steps, currentKey);
    }

    private ProgressDefinition[] BuildNativeAccountingProgress()
    {
        var status = NativeAccountingState?.Status;
        var approvalStatus = NativeAccountingState?.Approval?.Status;
        var posted = status == "posted";
        var reversed = status == "reversed";
        var approved = NativeAccountingState?.CanPost == true || posted || reversed;
        var awaitingApproval = status == "awaiting_approval" && approvalStatus == "pending";
        var prepared = approved || awaitingApproval;

        return
        [
            new(ProgressKeys.AccountingPreparation,
                FinanceText["SupplierBillPrepareAccounting"].Value,
                FinanceText["SupplierBillPrepareAccountingHelp"].Value,
                prepared, prepared ? FinanceText["PostingPreview"].Value : FinanceText["NotStarted"].Value),
            new(ProgressKeys.AccountingApproval,
                FinanceText["SupplierBillAccountingApproval"].Value,
                FinanceText["SupplierBillAccountingApprovalHelp"].Value,
                approved, NativeAccountingNeedsNewApproval ? FinanceText["BillPostingNewApprovalRequired"].Value :
                    awaitingApproval ? FinanceText["WaitingForApproval"].Value :
                    approved ? FinanceText["TreasuryApproved"].Value : FinanceText["NotRequested"].Value),
            new(ProgressKeys.LedgerPosting,
                FinanceText["PostToLedger"].Value,
                FinanceText["SupplierBillLedgerPostingHelp"].Value,
                posted, posted ? NativeAccountingState?.VoucherNumber ?? FinanceText["Complete"].Value :
                    reversed ? FormatStatusLabel(status) : approved ? FinanceText["ReadyToPost"].Value : FinanceText["NotStarted"].Value,
                Blocked: reversed || NativeAccountingNeedsNewApproval)
        ];
    }

    private SourceDocumentAttachmentViewModel BuildSourceDocumentAttachmentViewModel(
        SupplierInvoiceSourceDocumentAttachmentResponse? attachment,
        FinanceLinkedDocumentAccessResponse linkedDocument)
    {
        var hasSourceDocument = linkedDocument.Document is not null;
        var status = NormalizeStatusToken(attachment?.Status);
        if (!hasSourceDocument && string.IsNullOrWhiteSpace(status))
        {
            return new SourceDocumentAttachmentViewModel(
                FinanceText["NoSourceDocumentAvailable"].Value,
                "neutral",
                FinanceText["NoSourceDocumentIsLinkedToThis"].Value,
                false,
                null,
                null,
                null);
        }

        var (label, tone, description, canAttach) = status switch
        {
            "attached" => (FinanceText["Attached"].Value, "success", attachment?.ResponseSummary ?? FinanceText["SourceDocumentHasBeenAttachedInFortnox"].Value, false),
            "attachment_requested" => (FinanceText["AttachmentRequested"].Value, "warning", attachment?.ResponseSummary ?? FinanceText["SourceDocumentAttachmentHasBeenRequested"].Value, false),
            "failed" => (FinanceText["AttachmentFailed"].Value, "danger", attachment?.ResponseSummary ?? FinanceText["SourceDocumentAttachmentFailedYouCanRetry"].Value, hasSourceDocument),
            "not_available" => (FinanceText["NoSourceDocumentAvailable"].Value, "neutral", attachment?.ResponseSummary ?? FinanceText["NoSourceDocumentIsLinkedToThis"].Value, false),
            _ => (FinanceText["NotAttached"].Value, "neutral", hasSourceDocument ? FinanceText["AttachTheLinkedSourceDocumentToThis"].Value : FinanceText["NoSourceDocumentIsLinkedToThis"].Value, hasSourceDocument)
        };

        return new SourceDocumentAttachmentViewModel(
            label,
            tone,
            description,
            canAttach,
            attachment?.ProviderKey,
            attachment?.RequestedUtc,
            attachment?.AttachedUtc);
    }

    private SupplierInvoiceDraftActionViewModel BuildDraftActionViewModel(
        SupplierInvoiceDraftActionResponse? action,
        string? postingStatus,
        string? settlementStatus,
        string? documentKind,
        string? fallbackStatus,
        decimal remainingAmount)
    {
        var status = NormalizeStatusToken(action?.Status);
        var isEditableDraft = CanManageFortnoxDraft(postingStatus, settlementStatus, documentKind, fallbackStatus, remainingAmount);
        var (label, tone, description) = status switch
        {
            "update_pending" => (FinanceText["UpdatePending"].Value, "warning", action?.ResponseSummary ?? FinanceText["FortnoxDraftUpdateHasBeenRequested"].Value),
            "updated" => (FinanceText["Updated"].Value, "success", action?.ResponseSummary ?? FinanceText["FortnoxDraftWasUpdated"].Value),
            "bookkeeping_requested" => (FinanceText["BookkeepingRequested"].Value, "warning", action?.ResponseSummary ?? FinanceText["BookkeepingHasBeenRequestedInFortnox"].Value),
            "booked" => (FinanceText["OverviewBooked"].Value, "success", action?.ResponseSummary ?? FinanceText["SupplierInvoiceWasBookedInFortnox"].Value),
            "failed" => (FinanceText["AuditPackagesUiFailed"].Value, "danger", action?.ResponseSummary ?? FinanceText["TheFortnoxDraftActionFailedYouCan"].Value),
            _ => (FinanceText["Value_draft"].Value, "neutral", isEditableDraft
                ? FinanceText["UpdateCorrectedFieldsInFortnoxOrBookkeep"].Value
                : FinanceText["FortnoxDraftActionsAreAvailableOnlyWhile"].Value)
        };

        var canUpdate = isEditableDraft && status is "" or "draft" or "failed";
        var canBookkeep = isEditableDraft && status is "" or "draft" or "updated" or "failed";
        return new SupplierInvoiceDraftActionViewModel(
            label,
            tone,
            description,
            canUpdate,
            canBookkeep,
            action?.ProviderKey,
            action?.RequestedUtc,
            action?.UpdatedInProviderUtc,
            action?.BookedUtc);
    }

    private SupplierInvoiceCorrectionActionsViewModel BuildCorrectionActionsViewModel(
        IReadOnlyList<SupplierInvoiceCorrectionActionResponse>? actions,
        string? postingStatus,
        string? settlementStatus,
        string? documentKind,
        string? fallbackStatus)
    {
        var cancellation = actions?
            .OrderByDescending(x => x.UpdatedUtc)
            .FirstOrDefault(x => NormalizeStatusToken(x.ActionType) == "cancellation");
        var creditNote = actions?
            .OrderByDescending(x => x.UpdatedUtc)
            .FirstOrDefault(x => NormalizeStatusToken(x.ActionType) == "credit_note");

        var cancellationStatus = NormalizeStatusToken(cancellation?.Status);
        var creditNoteStatus = NormalizeStatusToken(creditNote?.Status);
        var isCancellationApproved = cancellation?.ApprovedUtc is not null;
        var isCreditNoteApproved = creditNote?.ApprovedUtc is not null;
        var canCancelBase = CanRequestCancellation(postingStatus, settlementStatus, documentKind, fallbackStatus);
        var canCreditNoteBase = CanRequestCreditNote(postingStatus, settlementStatus, documentKind, fallbackStatus);

        var cancellationPresentation = cancellationStatus switch
        {
            "cancellation_requested" when isCancellationApproved => (FinanceText["CancellationApproved"].Value, "warning", FinanceText["CancellationIsApprovedRunTheActionTo"].Value, canCancelBase),
            "cancellation_requested" => (FinanceText["FinanceScreenApprovalRequested"].Value, "warning", cancellation?.ResponseSummary ?? FinanceText["CancellationApprovalIsPendingFortnoxHasNot"].Value, false),
            "cancelled" => (FinanceText["ReportingStatus_cancelled"].Value, "success", cancellation?.ResponseSummary ?? FinanceText["SupplierInvoiceWasCancelledInFortnox"].Value, false),
            "cancellation_failed" => (FinanceText["CancellationFailed"].Value, "danger", cancellation?.ResponseSummary ?? FinanceText["CancellationFailedYouCanRetryWhileThe"].Value, canCancelBase),
            _ => (FinanceText["NotCancelled"].Value, "neutral", canCancelBase
                ? FinanceText["CancelThisSupplierInvoiceInFortnoxWhen"].Value
                : FinanceText["CancellationIsAvailableOnlyForUnpaidUncredited"].Value, canCancelBase)
        };

        var creditNotePresentation = creditNoteStatus switch
        {
            "credit_note_requested" when isCreditNoteApproved => (FinanceText["CreditNoteApproved"].Value, "warning", FinanceText["CreditNoteCreationIsApprovedRunThe"].Value, canCreditNoteBase),
            "credit_note_requested" => (FinanceText["FinanceScreenApprovalRequested"].Value, "warning", creditNote?.ResponseSummary ?? FinanceText["CreditNoteApprovalIsPendingFortnoxHas"].Value, false),
            "credit_note_created" => (FinanceText["CreditNoteCreated"].Value, "success", creditNote?.ResponseSummary ?? FinanceText["SupplierCreditNoteWasCreatedInFortnox"].Value, false),
            "credit_note_failed" => (FinanceText["CreditNoteFailed"].Value, "danger", creditNote?.ResponseSummary ?? FinanceText["CreditNoteCreationFailedYouCanRetry"].Value, canCreditNoteBase),
            _ => (FinanceText["NoCreditNote"].Value, "neutral", canCreditNoteBase
                ? FinanceText["CreateALinkedSupplierCreditNoteFor"].Value
                : FinanceText["CreditNoteCreationIsAvailableOnlyFor"].Value, canCreditNoteBase)
        };

        return new SupplierInvoiceCorrectionActionsViewModel(
            cancellationPresentation.Item1,
            cancellationPresentation.Item2,
            cancellationPresentation.Item3,
            cancellationPresentation.Item4,
            cancellation?.ProviderKey,
            cancellation?.RequestedUtc,
            cancellation?.ApprovedUtc,
            cancellation?.CompletedUtc,
            creditNotePresentation.Item1,
            creditNotePresentation.Item2,
            creditNotePresentation.Item3,
            creditNotePresentation.Item4,
            creditNote?.ProviderKey,
            creditNote?.RequestedUtc,
            creditNote?.ApprovedUtc,
            creditNote?.CompletedUtc,
            creditNote?.CreditNoteBillId,
            creditNote?.ProviderCreditNoteNumber,
            cancellationStatus == "cancellation_requested" && !isCancellationApproved ? cancellation?.ApprovalRequestId : null,
            creditNoteStatus == "credit_note_requested" && !isCreditNoteApproved ? creditNote?.ApprovalRequestId : null);
    }

    private SupplierInvoiceEnrichmentViewModel BuildEnrichmentViewModel(SupplierInvoiceEnrichmentActionResponse? action)
    {
        if (action is null)
        {
            return new SupplierInvoiceEnrichmentViewModel(
                FinanceText["NotSuggested"].Value,
                "neutral",
                FinanceText["LauraCanSuggestCodingSupplierDataComments"].Value,
                FinanceText["NoSuggestionYet"].Value,
                [],
                [],
                true,
                false,
                true,
                null,
                null,
                null,
                null);
        }

        var status = NormalizeStatusToken(action.Status);
        var presentation = status switch
        {
            "awaiting_approval" => (FinanceText["AwaitingApproval"].Value, "warning", FinanceText["LauraSEnrichmentSuggestionsAreWaitingFor"].Value),
            "approved" => (FinanceText["TreasuryApproved"].Value, "success", FinanceText["LauraSEnrichmentSuggestionsAreApprovedAnd"].Value),
            "sync_requested" => (FinanceText["SyncRequested"].Value, "warning", FinanceText["FortnoxEnrichmentSyncIsInProgressOr"].Value),
            "synced" => (FinanceText["Synced"].Value, "success", action.ResponseSummary ?? FinanceText["SupportedEnrichmentChangesWereSyncedToFortnox"].Value),
            "failed" => (FinanceText["SyncFailed"].Value, "danger", action.ResponseSummary ?? FinanceText["FortnoxEnrichmentSyncFailedYouCanRetry"].Value),
            "reconciliation_warning" => (FinanceText["NeedsReview"].Value, "danger", FinanceText["ReconciliationFoundWarningsThatShouldBeReviewed"].Value),
            _ => (FinanceText["NotSuggested"].Value, "neutral", FinanceText["LauraCanSuggestCodingSupplierDataComments"].Value)
        };

        return new SupplierInvoiceEnrichmentViewModel(
            presentation.Item1,
            presentation.Item2,
            presentation.Item3,
            BuildEnrichmentSuggestionSummary(action.SuggestionPayload),
            BuildEnrichmentWarningItems(action.ReconciliationWarnings),
            BuildEnrichmentSuggestionItems(action.SuggestionPayload),
            status is "not_suggested" or "failed" or "synced" or "reconciliation_warning",
            status is "approved" or "failed",
            true,
            action.ProviderKey,
            action.RequestedUtc,
            action.ApprovedUtc,
            action.SyncedUtc);
    }

    private string BuildEnrichmentSuggestionSummary(JsonObject? suggestion)
    {
        var account = ReadJsonString(suggestion?["coding"] as JsonObject, "ledgerAccount");
        var comment = ReadJsonString(suggestion, "comment");
        if (!string.IsNullOrWhiteSpace(account))
        {
            return FinanceText["LauraSuggestsAccount01", account, comment].Value;
        }

        return string.IsNullOrWhiteSpace(comment)
            ? FinanceText["NoEnrichmentSuggestionHasBeenGeneratedYet"].Value
            : comment;
    }

    private IReadOnlyList<string> BuildEnrichmentSuggestionItems(JsonObject? suggestion)
    {
        var items = new List<string>();
        var coding = suggestion?["coding"] as JsonObject;
        var supplier = suggestion?["supplier"] as JsonObject;
        AddIfPresent(items, FinanceText["LedgerAccount"].Value, ReadJsonString(coding, "ledgerAccount"));
        AddIfPresent(items, FinanceText["PlanningUiCostCenter"].Value, ReadJsonString(coding, "costCenter"));
        AddIfPresent(items, FinanceText["Project"].Value, ReadJsonString(coding, "project"));
        AddIfPresent(items, FinanceText["SupplierNumber"].Value, ReadJsonString(supplier, "supplierNumber"));
        AddIfPresent(items, FinanceText["SupplierVATOrgNumber"].Value, ReadJsonString(supplier, "vatOrTaxId"));
        AddIfPresent(items, FinanceText["SupplierEmail"].Value, ReadJsonString(supplier, "email"));
        return items;
    }

    private IReadOnlyList<string> BuildEnrichmentWarningItems(JsonArray? warnings) =>
        warnings is null
            ? []
            : warnings
                .OfType<JsonObject>()
                .Select(warning => ReadJsonString(warning, "message"))
                .Where(message => !string.IsNullOrWhiteSpace(message))
                .Select(message => message!)
                .ToArray();

    private void AddIfPresent(List<string> items, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            items.Add($"{label}: {value}");
        }
    }

    private string? ReadJsonString(JsonObject? obj, string propertyName) =>
        obj is not null && obj.TryGetPropertyValue(propertyName, out var node) && node is not null && !string.IsNullOrWhiteSpace(node.ToString())
            ? node.ToString()
            : null;

    private bool CanRequestCancellation(
        string? postingStatus,
        string? settlementStatus,
        string? documentKind,
        string? fallbackStatus)
    {
        var posting = NormalizeStatusToken(postingStatus);
        var settlement = NormalizeStatusToken(settlementStatus);
        var kind = NormalizeStatusToken(documentKind);
        var fallback = NormalizeStatusToken(fallbackStatus);

        return kind == "supplier_invoice" &&
            posting != "cancelled" &&
            settlement is not ("paid" or "credited") &&
            fallback is not ("paid" or "cancelled" or "canceled" or "void");
    }

    private bool CanRequestCreditNote(
        string? postingStatus,
        string? settlementStatus,
        string? documentKind,
        string? fallbackStatus)
    {
        var posting = NormalizeStatusToken(postingStatus);
        var settlement = NormalizeStatusToken(settlementStatus);
        var kind = NormalizeStatusToken(documentKind);
        var fallback = NormalizeStatusToken(fallbackStatus);

        return kind == "supplier_invoice" &&
            posting != "cancelled" &&
            settlement != "credited" &&
            fallback is not ("cancelled" or "canceled" or "void");
    }

    private BillStatusPresentation? ResolvePaymentProposalPresentation(SupplierInvoicePaymentProposalResponse? proposal)
    {
        if (proposal is null)
        {
            return null;
        }

        var exportMode = NormalizeStatusToken(proposal.ExportMode);
        var exportStatus = NormalizeStatusToken(proposal.ExportStatus);

        return NormalizeStatusToken(proposal.Status) switch
        {
            "awaiting_approval" => new(FinanceText["PaymentApproval"].Value, "warning"),
            "ready_for_payment" when exportStatus == "export_requested" && exportMode == "prepare_payment_file" => new(FinanceText["ManualPaymentFile"].Value, "warning"),
            "ready_for_payment" when exportStatus == "export_requested" => new(FinanceText["RegisterInFortnox"].Value, "warning"),
            "exported" when NeedsFortnoxBookkeep(proposal) => new(FinanceText["FinalizePayment"].Value, "warning"),
            "ready_for_payment" when exportStatus == "exported" && exportMode == "prepare_payment_file" => new(FinanceText["PaymentFileReady"].Value, "success"),
            "ready_for_payment" when exportStatus == "exported" => new(FinanceText["PaymentRegistered"].Value, "success"),
            "ready_for_payment" => new(FinanceText["ReadyToPay"].Value, "success"),
            "rejected" => new(FinanceText["PaymentRejected"].Value, "danger"),
            "cancelled" => new(FinanceText["PaymentCancelled"].Value, "neutral"),
            "exported" => new(FinanceText["PaymentRegistered"].Value, "info"),
            _ => new(FinanceText["PaymentDraft"].Value, "neutral")
        };
    }

    private BillStatusPresentation? ResolveCorrectionListPresentation(IReadOnlyList<SupplierInvoiceCorrectionActionResponse>? actions)
    {
        if (actions is null || actions.Count == 0)
        {
            return null;
        }

        var latest = actions.OrderByDescending(x => x.UpdatedUtc).FirstOrDefault();
        return NormalizeStatusToken(latest?.Status) switch
        {
            "cancellation_requested" when latest?.ApprovedUtc is not null => new(FinanceText["CancellationApproved"].Value, "warning"),
            "cancellation_requested" => new(FinanceText["FinanceScreenApprovalRequested"].Value, "warning"),
            "cancelled" => new(FinanceText["CancelledInFortnox"].Value, "success"),
            "cancellation_failed" => new(FinanceText["CancellationFailed"].Value, "danger"),
            "credit_note_requested" when latest?.ApprovedUtc is not null => new(FinanceText["CreditNoteApproved"].Value, "warning"),
            "credit_note_requested" => new(FinanceText["FinanceScreenApprovalRequested"].Value, "warning"),
            "credit_note_created" => new(FinanceText["CreditNoteCreated"].Value, "success"),
            "credit_note_failed" => new(FinanceText["CreditNoteFailed"].Value, "danger"),
            _ => null
        };
    }

    private BillStatusPresentation? ResolveEnrichmentListPresentation(SupplierInvoiceEnrichmentActionResponse? action)
    {
        if (action is null)
        {
            return null;
        }

        return NormalizeStatusToken(action.Status) switch
        {
            "awaiting_approval" => new(FinanceText["EnrichmentApproval"].Value, "warning"),
            "approved" => new(FinanceText["ReadyToSync"].Value, "success"),
            "sync_requested" => new(FinanceText["SyncRequested"].Value, "warning"),
            "synced" => new(FinanceText["Enriched"].Value, "success"),
            "failed" => new(FinanceText["EnrichmentFailed"].Value, "danger"),
            "reconciliation_warning" => new(FinanceText["ReconcileWarning"].Value, "danger"),
            _ => null
        };
    }

    private bool CanRequestPaymentProposalAfter(PaymentProposalViewModel? proposal) =>
        proposal is null ||
        NormalizeStatusToken(proposal.Status) is "exported" or "rejected" or "cancelled";

    private bool NeedsFortnoxBookkeep(SupplierInvoicePaymentProposalResponse proposal)
    {
        var summary = proposal.ExportResponseSummary;
        return NormalizeStatusToken(proposal.ExportStatus) == "exported" &&
               !string.IsNullOrWhiteSpace(summary) &&
               summary.Contains("registered supplier invoice payment", StringComparison.OrdinalIgnoreCase) &&
               !summary.Contains("booked", StringComparison.OrdinalIgnoreCase);
    }

    private BillPaymentSummaryViewModel BuildPaymentSummary(
        decimal paidAmount,
        decimal totalAmount,
        decimal remainingAmount,
        string currency,
        bool isPartiallyPaid)
    {
        var normalizedCurrency = string.IsNullOrWhiteSpace(currency) ? "SEK" : currency;
        var normalizedPaid = decimal.Round(Math.Abs(paidAmount), 2, MidpointRounding.AwayFromZero);
        var normalizedTotal = decimal.Round(Math.Abs(totalAmount), 2, MidpointRounding.AwayFromZero);
        var normalizedRemaining = Math.Max(0m, decimal.Round(Math.Abs(remainingAmount), 2, MidpointRounding.AwayFromZero));
        var summary = FinanceText["0Paid1Remaining", FormatCurrency(normalizedPaid, normalizedCurrency), FormatCurrency(normalizedRemaining, normalizedCurrency)].Value;
        var reason = isPartiallyPaid
            ? FinanceText["ThisSupplierBillIsPartiallyPaid0", FormatCurrency(normalizedPaid, normalizedCurrency), FormatCurrency(normalizedRemaining, normalizedCurrency)].Value
            : summary;

        return new BillPaymentSummaryViewModel(
            isPartiallyPaid,
            normalizedTotal > 0m && normalizedPaid >= normalizedTotal && normalizedRemaining == 0m,
            normalizedPaid,
            normalizedTotal,
            normalizedRemaining,
            normalizedCurrency,
            summary,
            reason);
    }

    private IReadOnlyList<BillSourceDetailViewModel> BuildSourceDetails(string? providerStatus, string currency)
    {
        if (string.IsNullOrWhiteSpace(providerStatus))
        {
            return [];
        }

        var values = ParseProviderStatus(providerStatus);
        if (values.Count == 0)
        {
            return [new BillSourceDetailViewModel(FinanceText["ProviderStatus"].Value, FormatStatusLabel(providerStatus))];
        }

        var details = new List<BillSourceDetailViewModel>();
        if (TryGetBool(values, "booked", out var booked))
        {
            details.Add(new BillSourceDetailViewModel(FinanceText["FortnoxPosting"].Value, booked ? FinanceText["OverviewBooked"].Value : FinanceText["NotBooked"].Value));
        }

        if (TryGetBool(values, "cancelled", out var cancelled) && cancelled)
        {
            details.Add(new BillSourceDetailViewModel(FinanceText["FortnoxState"].Value, FinanceText["ReportingStatus_cancelled"].Value));
        }

        if (TryGetBool(values, "credit", out var credit) && credit)
        {
            details.Add(new BillSourceDetailViewModel(FinanceText["FortnoxType"].Value, FinanceText["CreditBill"].Value));
        }

        if (TryGetBool(values, "fullyPaid", out var fullyPaid))
        {
            details.Add(new BillSourceDetailViewModel(FinanceText["PaymentInFortnox"].Value, fullyPaid ? FinanceText["FullyPaid"].Value : FinanceText["NotFullyPaid"].Value));
        }

        if (values.TryGetValue("balance", out var balanceValue) &&
            decimal.TryParse(balanceValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var balance))
        {
            details.Add(new BillSourceDetailViewModel(FinanceText["BalanceInFortnox"].Value, FormatCurrency(balance, currency)));
        }

        if (TryGetBool(values, "sent", out var sent))
        {
            details.Add(new BillSourceDetailViewModel(FinanceText["SentStatus"].Value, sent ? FinanceText["Sent"].Value : FinanceText["NotSent"].Value));
        }

        return details;
    }

    private Dictionary<string, string> ParseProviderStatus(string providerStatus)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in providerStatus.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separatorIndex = segment.IndexOf('=', StringComparison.Ordinal);
            if (separatorIndex <= 0 || separatorIndex >= segment.Length - 1)
            {
                continue;
            }

            values[segment[..separatorIndex].Trim()] = segment[(separatorIndex + 1)..].Trim();
        }

        return values;
    }

    private bool TryGetBool(IReadOnlyDictionary<string, string> values, string key, out bool result)
    {
        result = false;
        return values.TryGetValue(key, out var value) &&
            bool.TryParse(value, out result);
    }

    private bool HasProviderBalanceStatus(string? providerStatus) =>
        !string.IsNullOrWhiteSpace(providerStatus) &&
        ParseProviderStatus(providerStatus).ContainsKey("balance");

    private string? ResolveEffectiveSettlementStatus(
        string? settlementStatus,
        string? providerStatus,
        BillPaymentSummaryViewModel? paymentSummary)
    {
        if (!HasProviderBalanceStatus(providerStatus) || paymentSummary is null)
        {
            return settlementStatus;
        }

        if (paymentSummary.IsFullyPaid)
        {
            return "paid";
        }

        return paymentSummary.IsPartiallyPaid ? "partially_paid" : "unpaid";
    }

    private string? ResolveEffectiveFallbackStatus(
        string? fallbackStatus,
        string? providerStatus,
        BillPaymentSummaryViewModel? paymentSummary)
    {
        if (!HasProviderBalanceStatus(providerStatus) || paymentSummary is null)
        {
            return fallbackStatus;
        }

        return paymentSummary.IsFullyPaid ? "paid" : "open";
    }

    private bool IsPaymentTransaction(string? transactionType)
    {
        var normalized = NormalizeStatusToken(transactionType);
        return normalized is "customer_payment" or "supplier_payment" or "payment";
    }

    private bool IsDueSoonBill(FinanceBillResponse bill) =>
        NormalizeStatusToken(bill.DueStatus) == "due_soon" && IsOpenUnpaidBill(bill);

    private bool IsOverdueBill(FinanceBillResponse bill) =>
        NormalizeStatusToken(bill.DueStatus) == "overdue" && IsOpenUnpaidBill(bill);

    private bool IsPaidBill(FinanceBillResponse bill) =>
        NormalizeStatusToken(bill.SettlementStatus) == "paid" ||
        NormalizeStatusToken(bill.Status) == "paid";

    private bool IsCancelledBill(FinanceBillResponse bill) =>
        NormalizeStatusToken(bill.PostingStatus) == "cancelled" ||
        NormalizeStatusToken(bill.Status) is "cancelled" or "canceled" or "void";

    private bool IsOpenUnpaidBill(FinanceBillResponse bill)
    {
        var settlement = NormalizeStatusToken(bill.SettlementStatus);
        var kind = NormalizeStatusToken(bill.DocumentKind);
        return !IsPaidBill(bill) &&
               !IsCancelledBill(bill) &&
               settlement != "credited" &&
               kind != "supplier_credit_note";
    }

    private bool IsPayableSupplierBill(
        string? postingStatus,
        string? settlementStatus,
        string? documentKind,
        string? fallbackStatus,
        decimal amount)
    {
        var posting = NormalizeStatusToken(postingStatus);
        var settlement = NormalizeStatusToken(settlementStatus);
        var kind = NormalizeStatusToken(documentKind);
        var fallback = NormalizeStatusToken(fallbackStatus);

        return amount != 0m &&
            kind == "supplier_invoice" &&
            posting != "cancelled" &&
            settlement is not ("paid" or "credited") &&
            fallback is not ("paid" or "cancelled" or "canceled" or "void");
    }

    private bool CanManageFortnoxDraft(
        string? postingStatus,
        string? settlementStatus,
        string? documentKind,
        string? fallbackStatus,
        decimal remainingAmount)
    {
        var posting = NormalizeStatusToken(postingStatus);
        var settlement = NormalizeStatusToken(settlementStatus);
        var kind = NormalizeStatusToken(documentKind);
        var fallback = NormalizeStatusToken(fallbackStatus);

        return remainingAmount != 0m &&
            kind == "supplier_invoice" &&
            posting == "draft" &&
            settlement is not ("paid" or "credited") &&
            fallback is not ("paid" or "cancelled" or "canceled" or "void" or "booked");
    }

    private PaidExpensePostingViewModel BuildPaidExpensePostingViewModel(
        PaidSupplierBillExpenseAvailabilityResponse? availability)
    {
        if (availability is not null)
        {
            return new PaidExpensePostingViewModel(
                availability.CanPost,
                string.IsNullOrWhiteSpace(availability.StatusLabel)
                    ? availability.CanPost ? FinanceText["ReadyToPost"].Value : FinanceText["NotReady"].Value
                    : availability.StatusLabel,
                string.IsNullOrWhiteSpace(availability.StatusTone)
                    ? availability.CanPost ? "success" : "warning"
                    : availability.StatusTone,
                string.IsNullOrWhiteSpace(availability.Message)
                    ? availability.CanPost
                        ? FinanceText["LauraCanPostThisPaidSupplierBill"].Value
                        : FinanceText["ResolveTheListedItemsBeforeLauraPosts"].Value
                    : availability.Message,
                availability.AccountCode,
                availability.BlockingReasons ?? []);
        }

        return new PaidExpensePostingViewModel(
            false,
            FinanceText["NotReady"].Value,
            "warning",
            FinanceText["ExpensePostingEligibilityIsUnavailableRefreshThe"].Value,
            null,
            []);
    }

    private BillStatusPresentation ResolveStatusPresentation(
        string? postingStatus,
        string? settlementStatus,
        string? dueStatus,
        string? documentKind,
        string? fallbackStatus,
        bool forcePartiallyPaid = false,
        bool forcePaid = false)
    {
        var kind = NormalizeStatusToken(documentKind);
        var posting = NormalizeStatusToken(postingStatus);
        var settlement = NormalizeStatusToken(settlementStatus);
        var due = NormalizeStatusToken(dueStatus);
        var fallback = NormalizeStatusToken(fallbackStatus);

        if (kind == "supplier_credit_note")
        {
            return new(FinanceText["OverviewCreditNote"].Value, "info");
        }

        if (posting == "cancelled" || fallback is "void" or "cancelled" or "canceled")
        {
            return new(FinanceText["ReportingStatus_cancelled"].Value, "neutral");
        }

        if (forcePartiallyPaid)
        {
            return new(FinanceText["OverviewPartiallyPaid"].Value, "warning");
        }

        if (forcePaid)
        {
            return new(FinanceText["OverviewPaid"].Value, "success");
        }

        if (settlement == "paid" || fallback == "paid")
        {
            return new(FinanceText["OverviewPaid"].Value, "success");
        }

        if (settlement == "partially_paid")
        {
            return new(FinanceText["OverviewPartiallyPaid"].Value, "warning");
        }

        if (settlement == "credited")
        {
            return new(FinanceText["OverviewCredited"].Value, "info");
        }

        if (due == "overdue" || fallback == "overdue")
        {
            return new(FinanceText["ComplianceUiOverdue"].Value, "danger");
        }

        if (posting == "draft" || fallback is "draft" or "open")
        {
            return new(FinanceText["Value_draft"].Value, "neutral");
        }

        if (posting == "booked" || fallback == "approved")
        {
            return new(FinanceText["OverviewBooked"].Value, "success");
        }

        return fallback switch
        {
            "pending_approval" or "pending" or "approval_pending" => new(FinanceText["PendingApproval"].Value, "info"),
            "problem" or "failed" => new(FinanceText["ComplianceUiOverdue"].Value, "danger"),
            _ => new(string.IsNullOrWhiteSpace(fallbackStatus) ? FinanceText["Unknown"].Value : FormatStatusLabel(fallbackStatus), "neutral")
        };
    }

    private string NormalizeStatusToken(string? value) =>
        value?.Trim().ToLowerInvariant().Replace("-", "_", StringComparison.Ordinal) ?? string.Empty;

    private string FormatDocumentKind(string? value) =>
        NormalizeStatusToken(value) switch
        {
            "supplier_credit_note" => FinanceText["OverviewCreditNote"].Value,
            "supplier_invoice" => FinanceText["SupplierInvoice"].Value,
            _ => FormatStatusLabel(value)
        };

    private string ResolveApprovalStatus(string? status)
    {
        var normalized = status?.Trim().ToLowerInvariant().Replace("-", "_", StringComparison.Ordinal) ?? string.Empty;
        return normalized switch
        {
            "pending_approval" or "approval_pending" => FinanceText["PendingApproval"].Value,
            "approved" or "paid" or "booked" => FinanceText["TreasuryApproved"].Value,
            _ => FinanceText["NotRequired"].Value
        };
    }

    private sealed record BillStatusPresentation(string Label, string Tone);

    private class BillLifecycleFilters
    {
        public const string All = "all";
        public const string DueSoon = "due_soon";
        public const string Overdue = "overdue";
        public const string Unpaid = "unpaid";
        public const string Paid = "paid";
        public const string Cancelled = "cancelled";
    }

    private sealed record BillFilterViewModel(string Value, string Label, int Count, bool IsActive);

    private sealed record BillListItemViewModel(
        Guid Id,
        string DisplayBillNumber,
        string DisplaySupplierName,
        string DisplayAmount,
        string DisplayReceivedDate,
        string DisplayDueDate,
        string DateSummary,
        string FriendlyStatusLabel,
        string StatusTone,
        string IconTone,
        string? ReviewBadgeLabel,
        string ReviewBadgeTone,
        bool IsSelected,
        string Source);

    private sealed record BillDetailViewModel(
        string DisplayBillNumber,
        string DisplaySupplierName,
        string DisplayAmount,
        string DisplayReceivedDate,
        string DisplayDueDate,
        string FriendlyStatusLabel,
        string StatusTone,
        string ApprovalStatus,
        string WarningSummary,
        string DocumentKindLabel,
        IReadOnlyList<BillSourceDetailViewModel> SourceDetails,
        BillPaymentSummaryViewModel? PaymentSummary,
        PaymentProposalViewModel? PaymentProposal,
        SourceDocumentAttachmentViewModel SourceDocumentAttachment,
        SupplierInvoiceDraftActionViewModel DraftAction,
        SupplierInvoiceCorrectionActionsViewModel Corrections,
        SupplierInvoiceEnrichmentViewModel Enrichment,
        bool CanRequestPaymentProposal,
        PaidExpensePostingViewModel PaidExpensePosting,
        string? ReviewBadgeLabel,
        string ReviewBadgeTone,
        IReadOnlyList<BillRelatedTransactionViewModel> RelatedTransactions);

    private sealed record BillSourceDetailViewModel(string Label, string Value);

    private sealed record BillPaymentSummaryViewModel(
        bool IsPartiallyPaid,
        bool IsFullyPaid,
        decimal PaidAmount,
        decimal TotalAmount,
        decimal RemainingAmount,
        string Currency,
        string Summary,
        string ReviewReason);

    private sealed record PaymentProposalViewModel(
        Guid Id,
        decimal Amount,
        string Currency,
        DateTime DueUtc,
        string Status,
        string StatusLabel,
        string StatusTone,
        string Description,
        string DisplayAmount,
        string DisplayDueDate,
        string PaymentReference,
        Guid? ApprovalRequestId,
        Guid? TaskId,
        string ExportMode,
        string ExportStatus,
        string ExportLabel,
        string ExportTone,
        bool CanExport,
        bool CanPreparePaymentFile,
        bool CanRegisterPayment,
        string ExportActionLabel,
        string? ExportProviderKey,
        string? ExportResponseSummary,
        DateTime? ExportRequestedUtc,
        bool NeedsFortnoxBookkeep);

    private sealed record ProgressDefinition(
        string Key,
        string Title,
        string Description,
        bool Completed,
        string SupportingText,
        bool Blocked = false,
        bool Failed = false);

    private sealed record SourceDocumentAttachmentViewModel(
        string StatusLabel,
        string StatusTone,
        string Description,
        bool CanAttach,
        string? ProviderKey,
        DateTime? RequestedUtc,
        DateTime? AttachedUtc);

    private sealed record SupplierInvoiceDraftActionViewModel(
        string StatusLabel,
        string StatusTone,
        string Description,
        bool CanUpdate,
        bool CanBookkeep,
        string? ProviderKey,
        DateTime? RequestedUtc,
        DateTime? UpdatedInProviderUtc,
        DateTime? BookedUtc);

    private sealed record PaidExpensePostingViewModel(
        bool CanPost,
        string StatusLabel,
        string StatusTone,
        string Message,
        string? AccountCode,
        IReadOnlyList<string> BlockingReasons);

    private sealed record SupplierInvoiceCorrectionActionsViewModel(
        string CancellationStatusLabel,
        string CancellationStatusTone,
        string CancellationDescription,
        bool CanCancel,
        string? CancellationProviderKey,
        DateTime? CancellationRequestedUtc,
        DateTime? CancellationApprovedUtc,
        DateTime? CancellationCompletedUtc,
        string CreditNoteStatusLabel,
        string CreditNoteStatusTone,
        string CreditNoteDescription,
        bool CanCreateCreditNote,
        string? CreditNoteProviderKey,
        DateTime? CreditNoteRequestedUtc,
        DateTime? CreditNoteApprovedUtc,
        DateTime? CreditNoteCompletedUtc,
        Guid? CreditNoteBillId,
        string? ProviderCreditNoteNumber,
        Guid? CancellationApprovalId,
        Guid? CreditNoteApprovalId);

    private sealed record SupplierInvoiceEnrichmentViewModel(
        string StatusLabel,
        string StatusTone,
        string Description,
        string SuggestionSummary,
        IReadOnlyList<string> WarningItems,
        IReadOnlyList<string> SuggestionItems,
        bool CanSuggest,
        bool CanSync,
        bool CanReconcile,
        string? ProviderKey,
        DateTime? RequestedUtc,
        DateTime? ApprovedUtc,
        DateTime? SyncedUtc);

    private sealed record BillRelatedTransactionViewModel(
        Guid Id,
        string DisplayDate,
        string Description,
        string CategoryLabel,
        string ExternalReference,
        string DisplayAmount,
        string TypeLabel,
        string TypeTone);
}

