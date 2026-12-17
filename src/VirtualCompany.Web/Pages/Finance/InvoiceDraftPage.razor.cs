using Microsoft.Extensions.Localization;
using VirtualCompany.Web.Localization.Finance;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using VirtualCompany.Shared;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages.Finance;

public partial class InvoiceDraftPage : FinancePageBase
{
    [Inject] private FinanceApiClient FinanceApiClient { get; set; } = default!;
    [Parameter] public Guid? DraftId { get; set; }
    [SupplyParameterFromQuery(Name = "approvalId")] public Guid? RequestedApprovalId { get; set; }
    [SupplyParameterFromQuery(Name = "exportApprovalId")] public Guid? ExportApprovalId { get; set; }

    private bool MatchesRequestedDraftApproval(ApprovalRequestViewModel approval) =>
        Draft is { } draft && draft.Id == DraftId &&
        FinanceApprovalDestination.Resolve(approval, draft.CompanyId) is
            { Kind: FinanceApprovalKind.CustomerInvoiceDraft, RecordId: var id } && id == draft.Id;

    private bool IsUnitedKingdom { get; set; }
    private InvoiceDraftEditor Editor { get; set; } = InvoiceDraftEditor.Create();
    private EditContext? _editorContext;
    private EditContext EditorContext => _editorContext ??= new EditContext(Editor);
    private CustomerInvoiceDraftResponse? Draft { get; set; }
    private CustomerInvoiceDraftReadinessResponse? Readiness { get; set; }
    private CustomerInvoiceDraftIssueResponse? IssueResult { get; set; }
    private IReadOnlyList<FinanceCounterpartyResponse> Customers { get; set; } = [];
    private IReadOnlyList<StatutoryDocumentSeriesResponse> Series { get; set; } = [];
    private IReadOnlyList<AccountingPeriodResponse> Periods { get; set; } = [];
    private Guid SelectedSeriesId { get; set; }
    private Guid SelectedPeriodId { get; set; }
    private string VoucherSeriesCode { get; set; } = "G";
    private string? ValidationMessage { get; set; }
    private string? WorkflowMessage { get; set; }
    private bool IsWorking { get; set; }
    private bool IsLoadingDraft { get; set; }
    private int ActiveStep { get; set; } = 1;
    private Guid? _loadedDraftId;
    private Guid? _loadedCompanyId;
    private Guid? _openedApprovalId;
    private string? _saveKey;
    private string? _submitKey;
    private string? _issueKey;

    private bool HasUnsavedChanges => EditorContext.IsModified();
    private bool HasApprovedDraft => Draft?.Approval is { IsCurrent: true, Status: "approved" };
    private bool CanEditDraft => !IsLoadingDraft && IssueResult is null && FinanceAccess.CanEdit(AccessState.MembershipRole) &&
        (Draft is { Status: not ("issued" or "discarded") } || DraftId is null);
    private bool CanSubmitForApproval => CanEditDraft && !IsWorking && !HasUnsavedChanges &&
        Draft is { Blockers.Count: 0, ResultHash.Length: > 0 } &&
        Draft.Approval is not { IsCurrent: true, Status: "pending" or "approved" };
    private bool CanIssue => CanEditDraft && !IsWorking && !HasUnsavedChanges && HasApprovedDraft &&
        Readiness?.IsAllowed == true && SelectedSeriesId != Guid.Empty && SelectedPeriodId != Guid.Empty;
    private bool IsPreviewStale => HasUnsavedChanges || Draft is { ResultHash.Length: 0 };

    private IReadOnlyList<DraftStep> Steps =>
    [
        new(1, FinanceText["Details"], Draft is not null),
        new(2, FinanceText["Lines"], Draft is not null),
        new(3, FinanceText["Review"], Readiness?.IsAllowed == true),
        new(4, FinanceText["Approval"], HasApprovedDraft),
        new(5, FinanceText["Issue"], IssueResult is not null || Draft?.Status == "issued")
    ];

    private bool CanOpenStep(int step) => step switch
    {
        3 => Draft is not null,
        4 => Draft?.Approval is not null || RequestedApprovalId.HasValue,
        5 => HasApprovedDraft && Draft?.Status != "issued" || IssueResult is not null,
        _ => true
    };

    protected override async Task OnParametersSetAsync()
    {
        await base.OnParametersSetAsync();
        if (!AccessState.IsAllowed || AccessState.CompanyId is not Guid companyId)
        {
            return;
        }

        if (_loadedCompanyId == companyId && _loadedDraftId == DraftId)
        {
            if (Draft is not null && RequestedApprovalId.HasValue && RequestedApprovalId != _openedApprovalId)
                ActiveStep = 4;
            _openedApprovalId = RequestedApprovalId;
            return;
        }

        _loadedCompanyId = companyId;
        _loadedDraftId = DraftId;
        _openedApprovalId = RequestedApprovalId;
        IsLoadingDraft = true;
        ActiveStep = 1;
        Draft = null;
        Readiness = null;
        IssueResult = null;
        ValidationMessage = WorkflowMessage = null;
        _saveKey = _submitKey = _issueKey = null;
        ResetEditor(InvoiceDraftEditor.Create());
        try
        {
            if (DraftId is Guid draftId)
            {
                Draft = await FinanceApiClient.GetCustomerInvoiceDraftAsync(companyId, draftId);
                if (Draft?.CompanyId != companyId || Draft.Id != draftId)
                {
                    Draft = null;
                    ValidationMessage = FinanceText["InvoiceDraftNotFound"];
                    return;
                }

                ResetEditor(InvoiceDraftEditor.From(Draft));
                await RefreshReadinessAsync(companyId);
                ActiveStep = Draft.Approval is not null || RequestedApprovalId.HasValue ? 4 : 3;
            }
            await LoadReferenceDataAsync(companyId);
        }
        catch (FinanceApiException ex) { ValidationMessage = ex.Message; }
        finally { IsLoadingDraft = false; }
    }

    private void ResetEditor(InvoiceDraftEditor editor)
    {
        Editor = editor;
        _editorContext = new EditContext(editor);
    }

    private async Task LoadReferenceDataAsync(Guid companyId)
    {
        try
        {
            var setup = await FinanceApiClient.GetAccountingSetupStatusAsync(companyId);
            IsUnitedKingdom = setup?.Configuration?.PolicyPackKey == "uk-domestic-vat-candidate";
            if (DraftId is null && IsUnitedKingdom)
            {
                Editor.Currency = "GBP";
                foreach (var line in Editor.Lines) line.TaxRuleKey = "gb_domestic_sales_20";
            }
            var customersTask = FinanceApiClient.GetCustomersAsync(companyId);
            var seriesTask = FinanceApiClient.GetStatutoryDocumentSeriesAsync(companyId);
            var yearsTask = FinanceApiClient.GetAccountingFiscalYearsAsync(companyId);
            await Task.WhenAll(customersTask, seriesTask, yearsTask);
            Customers = await customersTask;
            Series = (await seriesTask).Where(x => x.IsActive && x.DocumentType is "customer_invoice" or "invoice").ToArray();
            Periods = (await yearsTask).SelectMany(x => x.Periods).Where(x => !x.IsClosed && !x.IsReportingLocked).OrderBy(x => x.StartDate).ToArray();
            SelectedSeriesId = Series.FirstOrDefault(x => Editor.IssueDate >= x.FiscalYearStart && Editor.IssueDate <= x.FiscalYearEnd)?.Id ?? Series.FirstOrDefault()?.Id ?? Guid.Empty;
            SelectedPeriodId = Periods.FirstOrDefault(x => Editor.IssueDate >= x.StartDate && Editor.IssueDate <= x.EndDate)?.Id ?? Periods.FirstOrDefault()?.Id ?? Guid.Empty;
        }
        catch (FinanceApiException ex)
        {
            ValidationMessage = ex.Message;
        }
    }

    private void AddLine()
    {
        if (!CanEditDraft) return;
        Editor.Lines.Add(new() { TaxRuleKey = IsUnitedKingdom ? "gb_domestic_sales_20" : "se_domestic_sales_25" });
        EditorContext.NotifyFieldChanged(new(Editor, nameof(Editor.Lines)));
    }

    private void RemoveLine(InvoiceDraftLineEditor line)
    {
        if (!CanEditDraft || Editor.Lines.Count <= 1) return;
        Editor.Lines.Remove(line);
        EditorContext.NotifyFieldChanged(new(Editor, nameof(Editor.Lines)));
    }

    private async Task SaveAndPreviewAsync()
    {
        if (!CanEditDraft || IsWorking || AccessState.CompanyId is not Guid companyId) return;
        if (ActiveStep == 1) { ActiveStep = 2; return; }
        if (ActiveStep != 2) return;
        ValidationMessage = null; WorkflowMessage = null; IsWorking = true;
        try
        {
            ValidateEditor();
            _saveKey ??= $"invoice-draft-save:{companyId:N}:{Draft?.Id.ToString("N") ?? "new"}:{Guid.NewGuid():N}";
            var request = Editor.ToRequest(FinanceText, Draft?.Version ?? 0, _saveKey);
            Draft = Draft is null
                ? await FinanceApiClient.CreateCustomerInvoiceDraftAsync(companyId, request)
                : await FinanceApiClient.UpdateCustomerInvoiceDraftAsync(companyId, Draft.Id, request);
            _saveKey = null;
            ResetEditor(InvoiceDraftEditor.From(Draft));
            Readiness = null;
            var preview = await FinanceApiClient.PreviewCustomerInvoiceDraftAsync(companyId, Draft.Id, Draft.Version);
            Draft = preview.Draft;
            _submitKey = null; _issueKey = null;
            await RefreshReadinessAsync(companyId);
            ActiveStep = 3;
            WorkflowMessage = FinanceText["DraftSavedAndCalculated"];
            if (DraftId != Draft.Id)
            {
                _loadedDraftId = Draft.Id;
                Navigation.NavigateTo(BuildFinancePath(FinanceRoutes.WithCompanyContext(
                    $"/finance/invoices/drafts/{Draft.Id:D}", companyId)), replace: true);
            }
        }
        catch (Exception ex) when (ex is FinanceApiException or InvalidOperationException)
        {
            ValidationMessage = ex.Message;
        }
        finally { IsWorking = false; }
    }

    private async Task RefreshReadinessAsync(Guid companyId)
    {
        if (Draft is null) return;
        try { Readiness = await FinanceApiClient.GetCustomerInvoiceDraftReadinessAsync(companyId, Draft.Id, Draft.Version); }
        catch (FinanceApiException ex) { ValidationMessage = ex.Message; }
    }

    private async Task SubmitForApprovalAsync()
    {
        if (!CanSubmitForApproval || Draft is null || AccessState.CompanyId is not Guid companyId) return;
        ValidationMessage = null; WorkflowMessage = null; IsWorking = true;
        try
        {
            _submitKey ??= $"invoice-draft-submit:{companyId:N}:{Draft.Id:N}:{Draft.Version}:{Guid.NewGuid():N}";
            var result = await FinanceApiClient.SubmitCustomerInvoiceDraftAsync(companyId, Draft.Id, new(Draft.Version, _submitKey));
            Draft = result.Draft; Readiness = result.Readiness; _submitKey = null;
            ActiveStep = 4;
            WorkflowMessage = FinanceText["ApprovalRequested"];
        }
        catch (FinanceApiException ex) { ValidationMessage = ex.Message; }
        finally { IsWorking = false; }
    }

    private bool MatchesDraftApproval(ApprovalRequestViewModel request) =>
        Draft is { Approval: { } approval } draft && request.TargetEntityId == draft.Id &&
        request.TargetEntityType == "customer_invoice_draft" && request.ApprovalType == "customer_invoice_issue" &&
        request.Id == approval.Id &&
        request.ThresholdContext.GetValueOrDefault("sourceVersion")?.ToString() == approval.DraftVersion.ToString(CultureInfo.InvariantCulture) &&
        request.ThresholdContext.GetValueOrDefault("resultHash")?.ToString() == approval.ResultHash;

    private async Task RefreshAfterApprovalAsync(ApprovalRequestViewModel decision)
    {
        if (!MatchesDraftApproval(decision) || Draft is not { } draft || AccessState.CompanyId is not Guid companyId) return;

        try
        {
            var updated = await FinanceApiClient.GetCustomerInvoiceDraftAsync(companyId, draft.Id);
            if (Draft != draft || AccessState.CompanyId != companyId) return;
            if (updated?.CompanyId != companyId || updated.Id != draft.Id)
            {
                ValidationMessage = FinanceText["InvoiceDraftNotFound"];
                return;
            }
            Draft = updated;
            if (updated.Version != draft.Version && !HasUnsavedChanges)
                ResetEditor(InvoiceDraftEditor.From(updated));
            await RefreshReadinessAsync(companyId);
        }
        catch (FinanceApiException ex) { ValidationMessage = ex.Message; }
    }

    private async Task IssueAsync()
    {
        if (!CanIssue || Draft is null || AccessState.CompanyId is not Guid companyId) return;
        ValidationMessage = null; WorkflowMessage = null; IsWorking = true;
        try
        {
            _issueKey ??= $"invoice-draft-issue:{companyId:N}:{Draft.Id:N}:{Draft.Version}:{Guid.NewGuid():N}";
            IssueResult = await FinanceApiClient.IssueCustomerInvoiceDraftAsync(companyId, Draft.Id,
                new(Draft.Version, _issueKey, Draft.ResultHash, SelectedSeriesId, SelectedPeriodId, Editor.IssueDate, VoucherSeriesCode));
            _issueKey = null;
            WorkflowMessage = FinanceText["InvoiceIssuedMessage", IssueResult.DocumentNumber];
        }
        catch (FinanceApiException ex) { ValidationMessage = ex.Message; }
        finally { IsWorking = false; }
    }

    private void ValidateEditor()
    {
        if (Editor.CustomerId == Guid.Empty) throw new InvalidOperationException(FinanceText["SelectCustomerBeforeSaving"]);
        if (Editor.DueDate < Editor.IssueDate) throw new InvalidOperationException(FinanceText["DueDateAfterIssueDate"]);
        if (Editor.Lines.Count == 0 || Editor.Lines.Any(x => string.IsNullOrWhiteSpace(x.Description) || x.Quantity <= 0 || x.UnitPrice < 0 || x.DiscountPercent is < 0 or > 100))
            throw new InvalidOperationException(FinanceText["CompleteInvoiceLines"]);
    }

    private string Money(decimal amount, string currency) => $"{currency} {amount:N2}";
    private string FormatStatus(string status) => status.ToLowerInvariant() switch
    {
        "awaiting_approval" => FinanceText["AwaitingApproval"],
        "discarded" => FinanceText["Discarded"],
        "issued" => FinanceText["InvoiceStatusIssued"],
        "expired" => FinanceText["AccountantStatus_expired"],
        "" => CommonText["StatusUnknown"],
        _ => FinanceStatusPresenter.Present(status, FinanceText, CommonText)
    };
    private static string StatusTone(string status) => status.ToLowerInvariant() switch { "approved" => "status-pill--success", "rejected" or "expired" => "status-pill--danger", _ => "status-pill--warning" };
    private sealed record DraftStep(int Number, string Label, bool IsComplete);

    private sealed class InvoiceDraftEditor
    {
        public Guid CustomerId { get; set; }
        public DateOnly IssueDate { get; set; }
        public DateOnly DueDate { get; set; }
        public int PaymentTermDays { get; set; }
        public string Currency { get; set; } = "SEK";
        public string? BuyerReference { get; set; }
        public string? Notes { get; set; }
        public string EvidenceDocumentIds { get; set; } = string.Empty;
        public List<InvoiceDraftLineEditor> Lines { get; set; } = [];

        public static InvoiceDraftEditor Create()
        {
            var issueDate = DateOnly.FromDateTime(DateTime.Today);
            return new() { IssueDate = issueDate, DueDate = issueDate.AddDays(30), PaymentTermDays = 30, Lines = [InvoiceDraftLineEditor.Create()] };
        }

        public static InvoiceDraftEditor From(CustomerInvoiceDraftResponse draft) => new()
        {
            CustomerId = draft.CustomerId, IssueDate = draft.IssueDate, DueDate = draft.DueDate,
            PaymentTermDays = draft.PaymentTermDays, Currency = draft.Currency, BuyerReference = draft.BuyerReference,
            Notes = draft.Notes, EvidenceDocumentIds = string.Join(", ", draft.Evidence.Select(x => x.DocumentId)),
            Lines = draft.Lines.OrderBy(x => x.Sequence).Select(InvoiceDraftLineEditor.From).ToList()
        };

        public SaveCustomerInvoiceDraftApiRequest ToRequest(IStringLocalizer<FinanceResources> text, long expectedVersion, string idempotencyKey) => new(
            expectedVersion, idempotencyKey, CustomerId, "customer_invoice", IssueDate, IssueDate, DueDate,
            Currency.Trim().ToUpperInvariant(), "fixed_days", PaymentTermDays, BuyerReference, null, Notes, "email", "user", null,
            Lines.Select((line, index) => line.ToRequest(index + 1)).ToArray(), ParseEvidenceIds(text));

        private IReadOnlyList<Guid> ParseEvidenceIds(IStringLocalizer<FinanceResources> text) => EvidenceDocumentIds.Split([',', ';', ' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => Guid.TryParse(value, out var id) ? id : throw new InvalidOperationException(text["InvalidEvidenceDocumentId", value].Value))
            .Distinct().ToArray();
    }

    private sealed class InvoiceDraftLineEditor
    {
        public Guid Key { get; } = Guid.NewGuid();
        public string Description { get; set; } = string.Empty;
        public decimal Quantity { get; set; } = 1m;
        public decimal UnitPrice { get; set; }
        public decimal DiscountPercent { get; set; }
        public string TaxRuleKey { get; set; } = "se_domestic_sales_25";
        public string? DimensionCode { get; set; }
        public bool UkVatAttested { get; set; }
        public static InvoiceDraftLineEditor Create() => new();
        public static InvoiceDraftLineEditor From(CustomerInvoiceDraftLineResponse line) => new() { Description = line.Description, Quantity = line.Quantity, UnitPrice = line.UnitPrice, DiscountPercent = line.DiscountPercent, TaxRuleKey = line.TaxRuleKey, UkVatAttested = line.TaxEvidence.Any(x => x.Classification == "invoice_date_is_tax_point_no_advance_payment"), DimensionCode = line.DimensionFacts.GetValueOrDefault("cost_center") };
        public CustomerInvoiceDraftLineApiRequest ToRequest(int sequence) => new(sequence, Description.Trim(), Quantity, "each", UnitPrice, DiscountPercent, TaxRuleKey, "standard_goods_or_services", TaxRuleKey == "gb_domestic_sales_20" ? (UkVatAttested ? [new("gb_domestic_standard_20", "invoice_editor:user_attested"), new("invoice_date_is_tax_point_no_advance_payment", "invoice_editor:user_attested"), new("gb_private_limited_company_standard_accrual_vat", "invoice_editor:user_attested")] : []) : [new("operator_classified_domestic_standard_25", "invoice_editor")], string.IsNullOrWhiteSpace(DimensionCode) ? null : new Dictionary<string, string> { ["cost_center"] = DimensionCode.Trim() }, "revenue");
    }
}
