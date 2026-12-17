using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using VirtualCompany.Web.Localization.Shared;
using VirtualCompany.Web.Services;
using VirtualCompany.Shared;

namespace VirtualCompany.Web.Pages.Finance;

public partial class InvoicesPage : FinancePageBase
{
    private const int MaximumInvoicePdfBytes = 10 * 1024 * 1024;
    private const string OriginalInvoiceEvidenceRequired = "customer_invoice_original_evidence_required";
    [Inject] private IServiceProvider Services { get; set; } = default!;
    private bool IsLinkingInvoiceSource { get; set; }
    private bool UploadSourceAsTestCopy { get; set; }
    private string? InvoiceSourceError { get; set; }
    private bool CanUploadTestCopy => SelectedInvoice?.LinkedDocument.AccessState == "missing" &&
        Services.GetService(typeof(IWebHostEnvironment)) is IWebHostEnvironment host && host.IsDevelopment();
    private bool CanLinkInvoiceSource => FinanceAccess.CanEdit(AccessState.MembershipRole) &&
        SelectedInvoice is { IsHistoricalTestSample: false, LinkedDocument.AccessState: "missing" or "test_copy" };
    private string InvoiceSourceHref => new Uri(Navigation.Uri).PathAndQuery + "#invoice-linked-document";
    private string? InvoiceSourceDocumentOpenHref => SelectedInvoice?.LinkedDocument.Document is { } document
        ? document.ContentType == "application/pdf" && AccessState.CompanyId is Guid companyId
            ? CustomerInvoiceSourcePdfEndpoint.Path(companyId, SelectedInvoice.Id)
            : BuildDocumentHref(document.Id)
        : null;
    private string InvoiceSourceDocumentMessage => SelectedInvoice?.LinkedDocument.AccessState switch
    {
        "missing" => FinanceText["InvoiceSourceMissing"].Value,
        "test_copy" => FinanceText["InvoiceSourceTestCopyMessage"].Value,
        _ => SelectedInvoice?.LinkedDocument.Message ?? string.Empty
    };
    [Inject] private FinanceApiClient FinanceApiClient { get; set; } = default!;

    [Parameter]
    public Guid? InvoiceId { get; set; }

    [SupplyParameterFromQuery(Name = "approvalId")]
    public Guid? RequestedApprovalId { get; set; }

    private IReadOnlyList<FinanceInvoiceResponse> Invoices { get; set; } = [];
    private FinanceInvoiceDetailResponse? SelectedInvoice { get; set; }
    private bool IsListLoading { get; set; }
    private bool IsDetailLoading { get; set; }
    private string? ListErrorMessage { get; set; }
    private string? DetailErrorMessage { get; set; }
    private string EditableStatus { get; set; } = string.Empty;
    private string? StatusValidationMessage { get; set; }
    private string? StatusSaveMessage { get; set; }
    private bool IsSavingStatus { get; set; }
    private CustomerInvoiceAccountingReferenceDataResponse? AccountingReferenceData { get; set; }
    private CustomerInvoiceAccountingPreviewResponse? AccountingPreview { get; set; }
    private List<AccountingLineModel> AccountingLines { get; set; } = [];
    private Guid AccountingPeriodId { get; set; }
    private string AccountingVoucherSeriesCode { get; set; } = "G";
    private decimal? AccountingExchangeRate { get; set; }
    private bool IsAccountingBusy { get; set; }
    private string? AccountingMessage { get; set; }
    private (string? Code, string Message)? AccountingFailure { get; set; }
    private bool HasInvoiceTestCopy => SelectedInvoice?.LinkedDocument.AccessState == "test_copy" &&
        SelectedInvoice.Accounting?.LedgerEntryId is null;
    private bool IsAccountingTestCopyFailure => AccountingFailure?.Code == OriginalInvoiceEvidenceRequired ||
        (HasInvoiceTestCopy && AccountingFailure?.Code == "customer_invoice_evidence_required");
    private bool AccountingNeedsOriginal => HasInvoiceTestCopy || IsAccountingTestCopyFailure;
    private string? AccountingError => IsAccountingTestCopyFailure ? null : AccountingFailure?.Message;
    private bool ShowCreditNoteForm { get; set; }
    private string CreditNoteNumber { get; set; } = string.Empty;
    private string CreditNoteReason { get; set; } = string.Empty;
    private DateTime CreditNoteIssueDate { get; set; } = DateTime.Today;
    private DateTime CreditNoteDueDate { get; set; } = DateTime.Today;

    private bool IsListEmpty => !IsListLoading && string.IsNullOrWhiteSpace(ListErrorMessage) && Invoices.Count == 0;
    private string Search { get; set; } = string.Empty;
    private string StatusFilter { get; set; } = string.Empty;
    private IReadOnlyList<InvoiceListItemViewModel> ListRows { get; set; } = [];
    private IEnumerable<string> StatusOptions => ListRows.Select(row => row.FriendlyStatusLabel).Distinct().Order();
    private IReadOnlyList<InvoiceListItemViewModel> InvoiceItems => ListRows
        .Where(row => StatusFilter.Length == 0 || row.FriendlyStatusLabel == StatusFilter)
        .Where(row => row.DisplayInvoiceNumber.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase)
            || row.DisplayCustomerName.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase))
        .ToList();
    private InvoiceDetailViewModel? SelectedInvoiceDisplay =>
        SelectedInvoice is null
            ? null
            : ToDetailViewModel(
                SelectedInvoice,
                Invoices.FirstOrDefault(invoice => invoice.Id == SelectedInvoice.Id)?.PaymentContext);
    private bool IsTestCompany => CurrentUserContext?.Memberships.Any(x => x.CompanyId == AccessState.CompanyId && x.IsTestCompany) == true;
    private string CreateTestInvoiceHref => FinanceRoutes.WithCompanyContext("/settings/test-company", AccessState.CompanyId) + "#test-customer-invoices";
    private bool CanChangeInvoiceApprovalStatus =>
        SelectedInvoice?.Permissions.CanChangeInvoiceApprovalStatus ?? FinanceAccess.CanApproveInvoices(AccessState.MembershipRole);
    private IReadOnlyList<string> EditableStatusOptions =>
        FinanceInvoiceApprovalStatuses.GetEditableValues(SelectedInvoice?.Status);

    private int selectionVersion;
    private (Guid Company, string? Source)? listScope;

    private bool IsCurrent(Guid companyId, Guid invoiceId, int version) =>
        selectionVersion == version && AccessState.CompanyId == companyId && InvoiceId == invoiceId;

    private bool MatchesInvoice(ApprovalRequestViewModel approval) =>
        SelectedInvoice is { } invoice && invoice.Id == InvoiceId && AccessState.CompanyId == approval.CompanyId &&
        Guid.TryParse(approval.ThresholdContext.GetValueOrDefault("invoiceId")?.ToString(), out var id) && id == invoice.Id;

    private bool VerifyInvoiceReview(ApprovalRequestViewModel approval) =>
        MatchesInvoice(approval) && approval is { TargetEntityType: "task", ApprovalType: "invoice_review" } &&
        SelectedInvoice?.WorkflowContext is { CanNavigateToApproval: true } context &&
        context.ApprovalRequestId == approval.Id && context.TaskId != Guid.Empty && context.TaskId == approval.TargetEntityId;

    private bool VerifyJournalReview(ApprovalRequestViewModel approval) =>
        MatchesInvoice(approval) && approval is { TargetEntityType: "customer_invoice_accounting", ApprovalType: "customer_invoice_accounting_posting" } &&
        SelectedInvoice?.Accounting is { Approval: { } journal, ProfileId: Guid profile, SourceVersion: long version } accounting &&
        accounting.InvoiceId == InvoiceId && profile != Guid.Empty && approval.TargetEntityId == profile && journal.Id == approval.Id &&
        journal.SourceVersion == version && approval.ThresholdContext.GetValueOrDefault("sourceVersion")?.ToString() == version.ToString(CultureInfo.InvariantCulture) &&
        !string.IsNullOrWhiteSpace(journal.PayloadHash) && string.Equals(approval.ThresholdContext.GetValueOrDefault("payloadHash")?.ToString(), journal.PayloadHash, StringComparison.OrdinalIgnoreCase);

    private bool MatchesRequestedInvoiceApproval(ApprovalRequestViewModel approval) =>
        MatchesInvoice(approval) && AccessState.CompanyId is Guid companyId &&
        FinanceApprovalDestination.Resolve(approval, companyId) is
            { Kind: FinanceApprovalKind.CustomerInvoiceReview or FinanceApprovalKind.CustomerInvoiceAccounting };

    private bool CanDecideRequestedInvoiceApproval(ApprovalRequestViewModel approval) =>
        CanChangeInvoiceApprovalStatus && SelectedInvoice is { IsHistoricalTestSample: false } invoice &&
        ((invoice.Source != "spiris" && invoice.WorkflowContext?.ApprovalStatus == "pending" && VerifyInvoiceReview(approval)) ||
         (!AccountingNeedsOriginal && invoice.Accounting?.Approval?.Status == "pending" && VerifyJournalReview(approval)));

    private async Task RefreshAfterDecisionAsync(ApprovalRequestViewModel approval)
    {
        if (InvoiceId is not Guid invoiceId || !(VerifyInvoiceReview(approval) || VerifyJournalReview(approval))) return;

        var version = selectionVersion;
        await ReloadAsync();
        if (IsCurrent(approval.CompanyId, invoiceId, version) && SelectedInvoice?.Id == invoiceId)
            StatusSaveMessage = FinanceText["ApprovalDecisionComplete"].Value;
    }

    protected override async Task OnParametersSetAsync()
    {
        var version = ++selectionVersion;
        await base.OnParametersSetAsync();
        if (version != selectionVersion) return;

        ListRows = [];
        Invoices = [];
        IsSavingStatus = IsLinkingInvoiceSource = IsAccountingBusy = IsDetailLoading = false;
        SelectedInvoice = null;
        ListErrorMessage = null;
        DetailErrorMessage = null;
        EditableStatus = string.Empty;
        StatusValidationMessage = null;
        StatusSaveMessage = null;
        InvoiceSourceError = null;
        UploadSourceAsTestCopy = false;
        ResetAccountingEditor();

        if (!AccessState.IsAllowed || AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        if (listScope != (companyId, OperationalSource))
        {
            Search = StatusFilter = string.Empty;
            listScope = (companyId, OperationalSource);
        }
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        if (AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        var list = LoadInvoicesAsync(companyId);
        var detail = InvoiceId is Guid invoiceId ? LoadDetailAsync(companyId, invoiceId) : Task.CompletedTask;
        await Task.WhenAll(list, detail);
    }

    private async Task LoadInvoicesAsync(Guid companyId)
    {
        var version = selectionVersion;
        IsListLoading = true;
        ListErrorMessage = null;

        try
        {
            var invoices = await FinanceApiClient.GetInvoicesAsync(companyId, limit: 200, sourceFilter: OperationalSource);
            if (version != selectionVersion) return;
            Invoices = invoices;
            ListRows = invoices.Select(invoice => ToListItem(invoice, InvoiceId == invoice.Id)).ToList();
            if (!StatusOptions.Contains(StatusFilter)) StatusFilter = string.Empty;
        }
        catch (FinanceApiException ex)
        {
            if (version != selectionVersion) return;
            Invoices = [];
            ListRows = [];
            ListErrorMessage = ex.Message;
        }
        finally
        {
            if (version == selectionVersion) IsListLoading = false;
        }
    }

    private async Task LoadDetailAsync(Guid companyId, Guid invoiceId)
    {
        var version = selectionVersion;
        IsDetailLoading = true;
        DetailErrorMessage = null;

        try
        {
            var detail = await FinanceApiClient.GetInvoiceDetailAsync(companyId, invoiceId, sourceFilter: OperationalSource);
            if (!IsCurrent(companyId, invoiceId, version)) return;
            SelectedInvoice = detail?.Id == invoiceId ? detail : null;
            if (SelectedInvoice is null)
            {
                DetailErrorMessage = FinanceText["TheSelectedInvoiceCouldNotBeFound"].Value;
                EditableStatus = string.Empty;
            }
            else
            {
                ResetAccountingEditor();
                if (!SelectedInvoice.IsHistoricalTestSample && SelectedInvoice.Source != "spiris" &&
                    SelectedInvoice.Accounting is not { CanPost: true } and not { Approval.Status: "pending" })
                    await LoadAccountingReferenceDataAsync(companyId, SelectedInvoice);
            }
        }
        catch (FinanceApiException ex)
        {
            if (!IsCurrent(companyId, invoiceId, version)) return;
            SelectedInvoice = null;
            DetailErrorMessage = ex.Message;
        }
        finally
        {
            if (IsCurrent(companyId, invoiceId, version))
            {
                EditableStatus = SelectedInvoice is { Status: "pending_approval", WorkflowContext.ApprovalStatus: "approved" or "rejected" }
                    ? SelectedInvoice.WorkflowContext.ApprovalStatus
                    : SelectedInvoice?.Status ?? string.Empty;
                IsDetailLoading = false;
            }
        }
    }

    private async Task LoadAccountingReferenceDataAsync(Guid companyId, FinanceInvoiceDetailResponse invoice)
    {
        try
        {
            var data = await FinanceApiClient.GetCustomerInvoiceAccountingReferenceDataAsync(companyId, invoice.Id);
            if (!ReferenceEquals(invoice, SelectedInvoice) || AccessState.CompanyId != companyId) return;
            AccountingReferenceData = data;
            AccountingPeriodId = AccountingReferenceData.DefaultPeriodId ?? AccountingReferenceData.OpenPeriods.FirstOrDefault()?.Id ?? Guid.Empty;
            AccountingVoucherSeriesCode = AccountingReferenceData.DefaultVoucherSeriesCode ?? AccountingReferenceData.VoucherSeries.FirstOrDefault()?.Code ?? "G";
            AccountingExchangeRate = string.Equals(AccountingReferenceData.DocumentCurrency, AccountingReferenceData.BaseCurrency, StringComparison.OrdinalIgnoreCase) ? 1m : null;
            AccountingLines = [new AccountingLineModel
            {
                Description = FinanceText["Invoice0", invoice.InvoiceNumber].Value,
                Amount = Math.Abs(invoice.Accounting?.NetAmount ?? AccountingReferenceData.GrossAmount),
                TaxRuleKey = AccountingReferenceData.DefaultTaxRuleKey ?? AccountingReferenceData.TaxRules.FirstOrDefault()?.Key ?? string.Empty
            }];
            CreditNoteNumber = $"CN-{invoice.InvoiceNumber}";
            CreditNoteReason = string.Empty;
            CreditNoteIssueDate = DateTime.Today;
            CreditNoteDueDate = DateTime.Today;
        }
        catch (FinanceApiException ex)
        {
            if (ReferenceEquals(invoice, SelectedInvoice) && AccessState.CompanyId == companyId)
                AccountingFailure = (ex.ReasonCode, ex.Message);
        }
    }

    private void ResetAccountingEditor()
    {
        AccountingReferenceData = null;
        AccountingPreview = null;
        AccountingLines = [];
        AccountingPeriodId = Guid.Empty;
        AccountingVoucherSeriesCode = "G";
        AccountingExchangeRate = null;
        AccountingMessage = null;
        AccountingFailure = null;
        ShowCreditNoteForm = false;
    }

    private CustomerInvoiceAccountingApiRequest BuildAccountingRequest() => new()
    {
        FiscalPeriodId = AccountingPeriodId,
        VoucherSeriesCode = AccountingVoucherSeriesCode,
        ExchangeRate = AccountingExchangeRate,
        Lines = AccountingLines.Select(line => new CustomerInvoiceAccountingLineApiRequest
        {
            Description = line.Description,
            Amount = line.Amount,
            TaxRuleKey = line.TaxRuleKey
        }).ToList()
    };

    private async Task PreviewAccountingAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedInvoice is null) return;
        var versionAtStart = selectionVersion;
        IsAccountingBusy = true; AccountingFailure = null; AccountingMessage = null;
        try
        {
            var preview = await FinanceApiClient.PreviewCustomerInvoiceAccountingAsync(companyId, SelectedInvoice.Id, BuildAccountingRequest());
            if (versionAtStart != selectionVersion || preview.InvoiceId != SelectedInvoice.Id) return;
            AccountingPreview = preview;
            if (!AccountingPreview.IsReady)
            {
                var issue = AccountingPreview.Issues.FirstOrDefault(issue => issue.IsBlocking);
                AccountingFailure = (issue?.ReasonCode,
                    issue?.Explanation ?? FinanceText["ResolveTheAccountingIssuesBeforeContinuing"].Value);
            }
        }
        catch (FinanceApiException ex) { if (versionAtStart == selectionVersion) AccountingFailure = (ex.ReasonCode, ex.Message); }
        finally { if (versionAtStart == selectionVersion) IsAccountingBusy = false; }
    }

    private Task ImportInvoiceSourceAsync() => LinkInvoiceSourceAsync(
        (companyId, invoiceId) => FinanceApiClient.ImportCustomerInvoicePdfAsync(companyId, invoiceId));

    private async Task UploadInvoiceSourceAsync(InputFileChangeEventArgs selection)
    {
        if (selection.File.Size > MaximumInvoicePdfBytes)
        {
            InvoiceSourceError = FinanceText["InvoiceSourceTooLarge"].Value;
            return;
        }

        var testCopy = CanUploadTestCopy && UploadSourceAsTestCopy;
        await using var content = selection.File.OpenReadStream(MaximumInvoicePdfBytes);
        await LinkInvoiceSourceAsync((companyId, invoiceId) =>
            FinanceApiClient.UploadCustomerInvoicePdfAsync(companyId, invoiceId, content, testCopy));
    }

    private async Task LinkInvoiceSourceAsync(Func<Guid, Guid, Task> link)
    {
        if (!CanLinkInvoiceSource || IsLinkingInvoiceSource || AccessState.CompanyId is not Guid companyId || SelectedInvoice is null)
            return;

        var invoiceId = SelectedInvoice.Id;
        var version = selectionVersion;
        IsLinkingInvoiceSource = true;
        InvoiceSourceError = null;
        try
        {
            await link(companyId, invoiceId);
            var detail = await FinanceApiClient.GetInvoiceDetailAsync(companyId, invoiceId, sourceFilter: OperationalSource);
            if (detail?.Id == invoiceId && IsCurrent(companyId, invoiceId, version))
            {
                SelectedInvoice = detail;
                AccountingPreview = null;
                AccountingFailure = null;
                UploadSourceAsTestCopy = false;
            }
        }
        catch (FinanceApiException ex)
        {
            if (IsCurrent(companyId, invoiceId, version))
                InvoiceSourceError = FinanceText[ex.ReasonCode switch
                {
                    "customer_invoice_pdf_no_reference" => "InvoiceSourceNoReference",
                    "customer_invoice_pdf_provider_access" => "InvoiceSourceProviderAccess",
                    "customer_invoice_pdf_too_large" => "InvoiceSourceTooLarge",
                    "customer_invoice_pdf_invalid" => "InvoiceSourceInvalid",
                    "customer_invoice_pdf_is_test_copy" => "InvoiceSourceTestCopyMessage",
                    "customer_invoice_pdf_busy" => "InvoiceSourceBusy",
                    _ => "InvoiceSourceFailed"
                }].Value;
        }
        finally
        {
            if (version == selectionVersion) IsLinkingInvoiceSource = false;
        }
    }

    private async Task SubmitAccountingAsync()
    {
        if (AccountingNeedsOriginal || AccessState.CompanyId is not Guid companyId || SelectedInvoice is null) return;
        var versionAtStart = selectionVersion;
        IsAccountingBusy = true; AccountingFailure = null; AccountingMessage = null;
        try
        {
            var input = BuildAccountingRequest();
            var result = await FinanceApiClient.SubmitCustomerInvoiceAccountingAsync(companyId, SelectedInvoice.Id, new()
            {
                FiscalPeriodId = input.FiscalPeriodId, VoucherSeriesCode = input.VoucherSeriesCode,
                ExchangeRate = input.ExchangeRate, Lines = input.Lines,
                ExpectedVersion = SelectedInvoice.Accounting?.SourceVersion,
                IdempotencyKey = $"customer-invoice-submit:{SelectedInvoice.Id:N}:{Guid.NewGuid():N}"
            });
            if (versionAtStart != selectionVersion || result.State.InvoiceId != SelectedInvoice.Id) return;
            SelectedInvoice.Accounting = result.State;
            AccountingPreview = null;
            AccountingMessage = result.IsIdempotentReplay
                ? FinanceText["ThisExactAccountingVersionIsAlreadyWaiting"].Value
                : FinanceText["AccountingEntrySubmittedForApproval"].Value;
            await LoadInvoicesAsync(companyId);
        }
        catch (FinanceApiException ex) { if (versionAtStart == selectionVersion) AccountingFailure = (ex.ReasonCode, ex.Message); }
        finally { if (versionAtStart == selectionVersion) IsAccountingBusy = false; }
    }

    private async Task PostAccountingAsync()
    {
        if (AccountingNeedsOriginal || AccessState.CompanyId is not Guid companyId || SelectedInvoice?.Accounting?.SourceVersion is not long version) return;
        var versionAtStart = selectionVersion;
        IsAccountingBusy = true; AccountingFailure = null; AccountingMessage = null;
        try
        {
            var result = await FinanceApiClient.PostCustomerInvoiceAccountingAsync(companyId, SelectedInvoice.Id, new()
            {
                ExpectedVersion = version,
                IdempotencyKey = $"customer-invoice-post:{SelectedInvoice.Id:N}:v{version}"
            });
            if (versionAtStart != selectionVersion || result.State.InvoiceId != SelectedInvoice.Id) return;
            SelectedInvoice.Accounting = result.State;
            if (result.State.CanCreateCreditNote && AccountingReferenceData is null)
            {
                await LoadAccountingReferenceDataAsync(companyId, SelectedInvoice);
                if (versionAtStart != selectionVersion) return;
            }
            AccountingMessage = result.IsIdempotentReplay ? FinanceText["ThisInvoiceWasAlreadyPosted"].Value : FinanceText["PostedAs0", result.Journal.EntryNumber].Value;
            await LoadInvoicesAsync(companyId);
        }
        catch (FinanceApiException ex) { if (versionAtStart == selectionVersion) AccountingFailure = (ex.ReasonCode, ex.Message); }
        finally { if (versionAtStart == selectionVersion) IsAccountingBusy = false; }
    }

    private async Task CreateCreditNoteAsync()
    {
        if (AccessState.CompanyId is not Guid companyId || SelectedInvoice is null) return;
        if (string.IsNullOrWhiteSpace(CreditNoteNumber) || string.IsNullOrWhiteSpace(CreditNoteReason))
        {
            AccountingFailure = (null, FinanceText["EnterACreditNoteNumberAndCorrection"].Value);
            return;
        }
        var versionAtStart = selectionVersion;
        IsAccountingBusy = true; AccountingFailure = null; AccountingMessage = null;
        try
        {
            var state = await FinanceApiClient.CreateCustomerCreditNoteAsync(companyId, SelectedInvoice.Id, new()
            {
                CreditNoteNumber = CreditNoteNumber,
                IssueDate = DateOnly.FromDateTime(CreditNoteIssueDate), DueDate = DateOnly.FromDateTime(CreditNoteDueDate),
                Reason = CreditNoteReason,
                IdempotencyKey = $"customer-credit:{SelectedInvoice.Id:N}:{CreditNoteNumber.Trim().ToLowerInvariant()}",
                Accounting = BuildAccountingRequest()
            });
            if (versionAtStart != selectionVersion) return;
            AccountingMessage = FinanceText["CreditNoteCreatedAndSubmittedForApproval"].Value;
            ShowCreditNoteForm = false;
            await LoadInvoicesAsync(companyId);
            if (versionAtStart == selectionVersion) Navigation.NavigateTo(BuildInvoiceHref(state.InvoiceId));
        }
        catch (FinanceApiException ex) { if (versionAtStart == selectionVersion) AccountingFailure = (ex.ReasonCode, ex.Message); }
        finally { if (versionAtStart == selectionVersion) IsAccountingBusy = false; }
    }

    private void AddAccountingLine() => AccountingLines.Add(new AccountingLineModel
    {
        Description = FinanceText["InvoiceLine"].Value,
        TaxRuleKey = AccountingReferenceData?.DefaultTaxRuleKey ?? AccountingReferenceData?.TaxRules.FirstOrDefault()?.Key ?? string.Empty
    });

    private void RemoveAccountingLine(AccountingLineModel line)
    {
        if (AccountingLines.Count > 1) AccountingLines.Remove(line);
    }

    private string AccountingStatusTone(string? status) => NormalizeStatusToken(status) switch
    {
        "posted" => "success",
        "ready_to_post" => "info",
        "awaiting_approval" => "warning",
        "blocked" or "reversed" => "danger",
        _ => "neutral"
    };

    private string AccountingStatusLabel(string? status, string? fallback) => NormalizeStatusToken(status) switch
    {
        "posted" => FinanceText["Posted"].Value,
        "awaiting_approval" => FinanceText["AwaitingApproval"].Value,
        "ready_to_post" => FinanceText["ReadyToPost"].Value,
        "blocked" => FinanceText["Blocked"].Value,
        "reversed" => FinanceText["Reversed"].Value,
        "not_ready" or "" => FinanceText["NotReady"].Value,
        _ => fallback ?? FinanceText["Unavailable"].Value
    };

    private string BuildJournalHref() => SelectedInvoice?.Accounting?.LedgerEntryId is Guid journalId
        ? FinanceRoutes.WithCompanyContext($"{FinanceRoutes.AccountingJournal}?journalId={journalId:D}", AccessState.CompanyId)
        : FinanceRoutes.WithCompanyContext(FinanceRoutes.AccountingJournal, AccessState.CompanyId);

    private async Task HandleStatusSaveAsync()
    {
        StatusValidationMessage = null;
        StatusSaveMessage = null;

        if (!CanChangeInvoiceApprovalStatus || AccessState.CompanyId is not Guid companyId || SelectedInvoice is null)
        {
            return;
        }

        var normalizedStatus = FinanceInvoiceApprovalStatuses.Normalize(EditableStatus);
        if (!FinanceInvoiceApprovalStatuses.IsSupported(normalizedStatus))
        {
            StatusValidationMessage = FinanceText["ChooseASupportedInvoiceStatus"].Value;
            return;
        }

        var version = selectionVersion;
        IsSavingStatus = true;
        try
        {
            EditableStatus = normalizedStatus;
            await FinanceApiClient.UpdateInvoiceApprovalStatusAsync(companyId, SelectedInvoice.Id, normalizedStatus);
            if (version != selectionVersion) return;
            await ReloadAsync();
            if (version != selectionVersion || SelectedInvoice is null) return;
            StatusSaveMessage = FinanceText["InvoiceStatusSavedAs0", FormatInvoiceStatusLabel(SelectedInvoice?.Status)].Value;
        }
        catch (FinanceApiValidationException ex)
        {
            if (version == selectionVersion) StatusValidationMessage = ResolveValidationMessage(ex, "Status");
        }
        catch (FinanceApiException ex)
        {
            if (version == selectionVersion) StatusValidationMessage = ex.Message;
        }
        finally
        {
            if (version == selectionVersion) IsSavingStatus = false;
        }
    }

    private string BuildInvoiceHref(Guid invoiceId) =>
        BuildFinancePath(FinanceRoutes.BuildInvoiceDetailPath(invoiceId, AccessState.CompanyId));

    private string ResolveValidationMessage(FinanceApiValidationException exception, string key)
    {
        if (exception.Errors.TryGetValue(key, out var directErrors) && directErrors.Length > 0)
        {
            return directErrors[0];
        }

        var matched = exception.Errors.FirstOrDefault(entry => string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase));
        return matched.Value is { Length: > 0 } ? matched.Value[0] : exception.Message;
    }

    private string BuildDocumentHref(Guid documentId) =>
        $"/api/companies/{AccessState.CompanyId}/documents/{documentId}";

    private string BuildWorkflowHref(Guid workflowInstanceId) =>
        $"/workflows?companyId={AccessState.CompanyId}&workflowInstanceId={workflowInstanceId:D}";

    private string? BuildApprovalHref(Guid approvalRequestId, FinanceApprovalKind kind) =>
        InvoiceId is Guid invoiceId && AccessState.CompanyId is Guid companyId
            ? BuildFinancePath(new FinanceApprovalDestination(kind, invoiceId).BuildHref(companyId, approvalRequestId))
            : null;

    private string? BuildAuditHref(Guid? auditEventId) =>
        auditEventId is Guid resolvedAuditEventId
            ? $"/audit/{resolvedAuditEventId:D}?companyId={AccessState.CompanyId}"
            : null;

    private InvoiceListItemViewModel ToListItem(FinanceInvoiceResponse invoice, bool isSelected)
    {
        var paymentSummary = BuildPaymentSummary(invoice.PaymentContext, invoice.ProviderStatus, invoice.Amount, invoice.Currency);
        var status = ResolveStatusPresentation(
            invoice.PostingStatus,
            invoice.SettlementStatus,
            invoice.DueStatus,
            invoice.DocumentKind,
            invoice.Status,
            paymentSummary?.IsPartiallyPaid == true,
            paymentSummary?.IsFullyPaid == true);
        return new InvoiceListItemViewModel(
            invoice.Id,
            string.IsNullOrWhiteSpace(invoice.InvoiceNumber) ? FinanceText["Invoice"].Value : invoice.InvoiceNumber,
            string.IsNullOrWhiteSpace(invoice.CounterpartyName) ? FinanceText["CustomerNotAvailable"].Value : invoice.CounterpartyName,
            FormatCurrency(invoice.Amount, invoice.Currency),
            FormatFriendlyDate(invoice.DueUtc),
            status.Label,
            status.Tone,
            AccountingStatusLabel(invoice.AccountingStatus, invoice.AccountingStatusLabel),
            AccountingStatusTone(invoice.AccountingStatus),
            paymentSummary?.IsPartiallyPaid == true ? FinanceText["NeedsReview"].Value : null,
            paymentSummary?.IsPartiallyPaid == true ? "danger" : "neutral",
            isSelected, invoice.IsHistoricalTestSample, invoice.Source);
    }

    private InvoiceDetailViewModel ToDetailViewModel(
        FinanceInvoiceDetailResponse invoice,
        FinanceTransactionPaymentContextResponse? listPaymentContext)
    {
        var paymentContext = invoice.PaymentContext ?? listPaymentContext;
        var paymentSummary = BuildPaymentSummary(paymentContext, invoice.ProviderStatus, invoice.Amount, invoice.Currency);
        var status = ResolveStatusPresentation(
            invoice.PostingStatus,
            invoice.SettlementStatus,
            invoice.DueStatus,
            invoice.DocumentKind,
            invoice.Status,
            paymentSummary?.IsPartiallyPaid == true,
            paymentSummary?.IsFullyPaid == true);
        var approvalStatus = string.IsNullOrWhiteSpace(invoice.WorkflowContext?.ApprovalStatus)
            ? FinanceText["NotRequired"].Value
            : FormatInvoiceStatusLabel(invoice.WorkflowContext.ApprovalStatus);
        var needsPaymentReview = paymentSummary?.IsPartiallyPaid == true;

        return new InvoiceDetailViewModel(
            string.IsNullOrWhiteSpace(invoice.InvoiceNumber) ? FinanceText["Invoice"].Value : invoice.InvoiceNumber,
            string.IsNullOrWhiteSpace(invoice.CounterpartyName) ? FinanceText["CustomerNotAvailable"].Value : invoice.CounterpartyName,
            FormatCurrency(invoice.Amount, invoice.Currency),
            FormatFriendlyDate(invoice.IssuedUtc),
            FormatFriendlyDate(invoice.DueUtc),
            status.Label,
            status.Tone,
            approvalStatus,
            invoice.WorkflowContext?.CanNavigateToApproval == true,
            invoice.WorkflowContext?.ApprovalRequestId,
            invoice.WorkflowContext?.CanNavigateToWorkflow == true,
            invoice.WorkflowContext?.WorkflowInstanceId,
            string.IsNullOrWhiteSpace(invoice.WorkflowContext?.Rationale)
                ? FinanceText["NoReviewNotesAreAvailableYet"].Value
                : invoice.WorkflowContext.Rationale,
            FormatDocumentKind(invoice.DocumentKind),
            invoice.Source == "spiris" ? [] : BuildSourceDetails(invoice.ProviderStatus, invoice.Currency),
            paymentSummary,
            needsPaymentReview ? FinanceText["NeedsReview"].Value : null,
            needsPaymentReview ? "danger" : "neutral",
            []);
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

    private string BuildTransactionHref(Guid transactionId) =>
        BuildFinancePath(FinanceRoutes.BuildTransactionDetailPath(transactionId, AccessState.CompanyId));

    private InvoiceRelatedTransactionViewModel ToRelatedTransactionViewModel(FinanceInvoiceRelatedTransactionResponse transaction)
    {
        var isPayment = IsPaymentTransaction(transaction.TransactionType);
        return new InvoiceRelatedTransactionViewModel(
            transaction.Id,
            FormatFriendlyDate(transaction.TransactionUtc),
            string.IsNullOrWhiteSpace(transaction.Description) ? FormatStatusLabel(transaction.TransactionType) : transaction.Description,
            FormatStatusLabel(transaction.TransactionType),
            string.IsNullOrWhiteSpace(transaction.ExternalReference) ? FinanceText["NoReference"].Value : transaction.ExternalReference,
            FormatCurrency(transaction.Amount, transaction.Currency),
            isPayment ? FinanceText["AdvancedPayment"].Value : FinanceText["InvoiceEntry"].Value,
            isPayment ? "success" : "info");
    }

    private InvoicePaymentSummaryViewModel? BuildPaymentSummary(
        FinanceTransactionPaymentContextResponse? paymentContext,
        string? providerStatus,
        decimal invoiceAmount,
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
        var providerSummary = BuildPaymentSummaryFromProviderStatus(providerStatus, invoiceAmount, currency);

        if (contextSummary?.IsPartiallyPaid == true || contextSummary?.IsFullyPaid == true || contextSummary?.PaidAmount > 0m)
        {
            return contextSummary;
        }

        return providerSummary ?? contextSummary;
    }

    private InvoicePaymentSummaryViewModel? BuildPaymentSummaryFromProviderStatus(
        string? providerStatus,
        decimal invoiceAmount,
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
            var totalAmount = decimal.Round(Math.Abs(invoiceAmount), 2, MidpointRounding.AwayFromZero);
            var normalizedRemaining = Math.Max(0m, decimal.Round(Math.Abs(remainingAmount), 2, MidpointRounding.AwayFromZero));
            var paidAmount = Math.Max(0m, decimal.Round(totalAmount - normalizedRemaining, 2, MidpointRounding.AwayFromZero));
            var isPartiallyPaid = paidAmount > 0m && normalizedRemaining > 0m;
            return BuildPaymentSummary(paidAmount, totalAmount, normalizedRemaining, currency, isPartiallyPaid);
        }

        if (TryGetBool(values, "fullyPaid", out var fullyPaid) && fullyPaid)
        {
            var totalAmount = decimal.Round(Math.Abs(invoiceAmount), 2, MidpointRounding.AwayFromZero);
            return BuildPaymentSummary(totalAmount, totalAmount, 0m, currency, false);
        }

        return null;
    }

    private InvoicePaymentSummaryViewModel BuildPaymentSummary(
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
            ? FinanceText["ThisInvoiceIsPartiallyPaid0Has", FormatCurrency(normalizedPaid, normalizedCurrency), FormatCurrency(normalizedRemaining, normalizedCurrency)].Value
            : summary;

        return new InvoicePaymentSummaryViewModel(
            isPartiallyPaid,
            normalizedTotal > 0m && normalizedPaid >= normalizedTotal && normalizedRemaining == 0m,
            normalizedPaid,
            normalizedTotal,
            normalizedRemaining,
            normalizedCurrency,
            summary,
            reason);
    }

    private IReadOnlyList<SourceDetailViewModel> BuildSourceDetails(string? providerStatus, string currency)
    {
        if (string.IsNullOrWhiteSpace(providerStatus))
        {
            return [];
        }

        var values = ParseProviderStatus(providerStatus);
        if (values.Count == 0)
        {
            return [new SourceDetailViewModel(FinanceText["ProviderStatus"].Value, FormatStatusLabel(providerStatus))];
        }

        var details = new List<SourceDetailViewModel>();
        if (TryGetBool(values, "booked", out var booked))
        {
            details.Add(new SourceDetailViewModel(FinanceText["FortnoxPosting"].Value, booked ? FinanceText["OverviewBooked"].Value : FinanceText["NotBooked"].Value));
        }

        if (TryGetBool(values, "cancelled", out var cancelled) && cancelled)
        {
            details.Add(new SourceDetailViewModel(FinanceText["FortnoxState"].Value, FinanceText["ReportingStatus_cancelled"].Value));
        }

        if (TryGetBool(values, "credit", out var credit) && credit)
        {
            details.Add(new SourceDetailViewModel(FinanceText["FortnoxType"].Value, FinanceText["CreditInvoice"].Value));
        }

        if (TryGetBool(values, "fullyPaid", out var fullyPaid))
        {
            details.Add(new SourceDetailViewModel(FinanceText["PaymentInFortnox"].Value, fullyPaid ? FinanceText["FullyPaid"].Value : FinanceText["NotFullyPaid"].Value));
        }

        if (values.TryGetValue("balance", out var balanceValue) &&
            decimal.TryParse(balanceValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var balance))
        {
            details.Add(new SourceDetailViewModel(FinanceText["BalanceInFortnox"].Value, FormatCurrency(balance, currency)));
        }

        if (TryGetBool(values, "sent", out var sent))
        {
            details.Add(new SourceDetailViewModel(FinanceText["SentStatus"].Value, sent ? FinanceText["SentToCustomer"].Value : FinanceText["NotSentToCustomer"].Value));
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

    private bool IsPaymentTransaction(string? transactionType)
    {
        var normalized = NormalizeStatusToken(transactionType);
        return normalized is "customer_payment" or "supplier_payment" or "payment";
    }

    private string FormatCurrency(decimal amount, string currency) => LocalMoney.Format(amount, currency);

    private string FormatDate(DateTime value) => LocalDateTime.Date(DateOnly.FromDateTime(value));

    private string FormatFriendlyDate(DateTime value) =>
        value == default ? FinanceText["ReportingChartNotAvailable"].Value : LocalDateTime.Date(DateOnly.FromDateTime(value));

    private string FormatDateTime(DateTime value) =>
        value == default
            ? FinanceText["UnknownTime"].Value
            : LocalDateTime.DateTime(value);

    private string FormatConfidence(decimal confidence)
    {
        var clamped = Math.Clamp(confidence, 0m, 1m);
        return $"{clamped:P0}";
    }

    private string FormatActorOrSource(string? value) =>
        string.IsNullOrWhiteSpace(value) ? FinanceText["SystemActor"].Value : value.Trim();

    private string FormatStatusLabel(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? FinanceText["Unknown"].Value
            : string.Join(" ", value.Trim().Replace("-", "_", StringComparison.Ordinal).Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .ToLowerInvariant() is { } normalized
                ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(normalized)
                : FinanceText["Unknown"].Value;

    private string FormatInvoiceStatusLabel(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant().Replace("-", "_", StringComparison.Ordinal) ?? string.Empty;
        if (normalized == "pending_approval") return FinanceText["PendingApproval"].Value;
        return SharedStatusPresenter.Resolve(normalized).IsKnown
            ? SharedStatusPresenter.Format(normalized, CommonText)
            : FormatStatusLabel(value);
    }

    private InvoiceStatusPresentation ResolveStatusPresentation(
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

        if (kind == "credit_note")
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
            "pending_approval" or "pending" or "review" or "needs_review" => new(FinanceText["PendingApproval"].Value, "warning"),
            "problem" or "rejected" => new(FinanceText["ComplianceUiOverdue"].Value, "danger"),
            _ => new(string.IsNullOrWhiteSpace(fallbackStatus) ? FinanceText["Unknown"].Value : FormatStatusLabel(fallbackStatus), "neutral")
        };
    }

    private string NormalizeStatusToken(string? value) =>
        value?.Trim().ToLowerInvariant().Replace("-", "_", StringComparison.Ordinal) ?? string.Empty;

    private string FormatDocumentKind(string? value) =>
        NormalizeStatusToken(value) switch
        {
            "credit_note" => FinanceText["OverviewCreditNote"].Value,
            "invoice" => FinanceText["Invoice"].Value,
            _ => FormatStatusLabel(value)
        };

    private sealed record InvoiceStatusPresentation(string Label, string Tone);

    private sealed record InvoiceListItemViewModel(
        Guid Id,
        string DisplayInvoiceNumber,
        string DisplayCustomerName,
        string DisplayAmount,
        string DisplayDueDate,
        string FriendlyStatusLabel,
        string StatusTone,
        string AccountingStatusLabel,
        string AccountingStatusTone,
        string? ReviewBadgeLabel,
        string ReviewBadgeTone,
        bool IsSelected, bool IsHistoricalTestSample, string Source);

    private sealed record InvoiceDetailViewModel(
        string DisplayInvoiceNumber,
        string DisplayCustomerName,
        string DisplayAmount,
        string DisplayIssuedDate,
        string DisplayDueDate,
        string FriendlyStatusLabel,
        string StatusTone,
        string ApprovalStatus,
        bool CanOpenApproval,
        Guid? ApprovalRequestId,
        bool CanOpenReview,
        Guid? WorkflowInstanceId,
        string ReviewSummary,
        string DocumentKindLabel,
        IReadOnlyList<SourceDetailViewModel> SourceDetails,
        InvoicePaymentSummaryViewModel? PaymentSummary,
        string? ReviewBadgeLabel,
        string ReviewBadgeTone,
        IReadOnlyList<InvoiceRelatedTransactionViewModel> RelatedTransactions);

    private sealed record SourceDetailViewModel(string Label, string Value);

    private sealed record InvoicePaymentSummaryViewModel(
        bool IsPartiallyPaid,
        bool IsFullyPaid,
        decimal PaidAmount,
        decimal TotalAmount,
        decimal RemainingAmount,
        string Currency,
        string Summary,
        string ReviewReason);

    private sealed record InvoiceRelatedTransactionViewModel(
        Guid Id,
        string DisplayDate,
        string Description,
        string CategoryLabel,
        string ExternalReference,
        string DisplayAmount,
        string TypeLabel,
        string TypeTone);

    private sealed class AccountingLineModel
    {
        public string Description { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public string TaxRuleKey { get; set; } = string.Empty;
    }
}
