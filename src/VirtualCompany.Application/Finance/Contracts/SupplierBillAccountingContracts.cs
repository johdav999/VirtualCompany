namespace VirtualCompany.Application.Finance;

public static class SupplierBillAccountingAgentToolIds
{
    public const string ReadPostingState = "finance.supplier_bills.read_posting_state";
    public const string PrepareAccounting = "finance.supplier_bills.prepare_accounting";
    public const string SubmitAccounting = "finance.supplier_bills.submit_accounting";
    public const string PostApproved = "finance.supplier_bills.post_approved_accounting";
    public const string RequestPaymentProposal = "finance.supplier_bills.request_payment_proposal";
}

public static class SupplierBillAccountingPostingIdentity
{
    public static string Build(Guid billId, long version) =>
        FormattableString.Invariant($"supplier-bill-accounting-post:{billId:N}:v{version}");
}

public static class SupplierBillTaxTreatmentValues
{
    public const string Recoverable = "recoverable";
    public const string NonRecoverable = "non_recoverable";
    public const string Exempt = "exempt";
}

public static class SupplierBillAccountingReasonCodes
{
    public const string BillNotFound = "supplier_bill_not_found";
    public const string BillNotApproved = "supplier_bill_not_approved";
    public const string ConfigurationUnavailable = "supplier_bill_accounting_configuration_unavailable";
    public const string AuthorityUnavailable = "supplier_bill_accounting_authority_unavailable";
    public const string DuplicateBill = "supplier_bill_duplicate_detected";
    public const string RequiredFieldMissing = "supplier_bill_required_field_missing";
    public const string PeriodUnavailable = "supplier_bill_period_unavailable";
    public const string VoucherSeriesUnavailable = "supplier_bill_voucher_series_unavailable";
    public const string AccountRoleMissing = "supplier_bill_account_role_missing";
    public const string CostAccountMissing = "supplier_bill_cost_account_missing";
    public const string CostAccountInvalid = "supplier_bill_cost_account_invalid";
    public const string TaxRuleUnsupported = "supplier_bill_tax_rule_unsupported";
    public const string TaxTreatmentUnsupported = "supplier_bill_tax_treatment_unsupported";
    public const string AmountMismatch = "supplier_bill_amount_mismatch";
    public const string CurrencyConversionMissing = "supplier_bill_currency_conversion_missing";
    public const string EvidenceRequired = "supplier_bill_evidence_required";
    public const string ApprovalRequired = "supplier_bill_accounting_approval_required";
    public const string ApprovalPending = "supplier_bill_accounting_approval_pending";
    public const string ApprovalStale = "supplier_bill_accounting_approval_stale";
    public const string AlreadyPosted = "supplier_bill_already_posted";
    public const string VersionConflict = "supplier_bill_accounting_version_conflict";
    public const string CreditNoteInvalid = "supplier_credit_note_invalid";
}

public sealed record SupplierBillAccountingLineInput(
    string Description,
    decimal Amount,
    Guid CostAccountId,
    string TaxRuleKey,
    string? LineClassification = null,
    string? CounterpartyJurisdiction = null,
    string? CounterpartyVatStatus = null,
    IReadOnlyList<AccountingTaxEvidenceInput>? TaxEvidence = null);

public sealed record SupplierBillAccountingInput(
    Guid FiscalPeriodId,
    string VoucherSeriesCode,
    decimal? ExchangeRate,
    IReadOnlyList<SupplierBillAccountingLineInput> Lines);

public sealed record PreviewSupplierBillAccountingQuery(
    Guid CompanyId, Guid BillId, SupplierBillAccountingInput Input, Guid ActorUserId);
public sealed record SubmitSupplierBillAccountingCommand(
    Guid CompanyId, Guid BillId, SupplierBillAccountingInput Input, long? ExpectedVersion,
    string IdempotencyKey, Guid ActorUserId, string? CorrelationId = null)
{
    public string? ExpectedPreviewHash { get; init; }
    public Guid? OriginatingAgentApprovalId { get; init; }
}

public static class SupplierBillAccountingApprovalEvidence
{
    public const string OriginatingAgentApprovalId = "originatingAgentApprovalId";
}
public sealed record PostSupplierBillAccountingCommand(
    Guid CompanyId, Guid BillId, long ExpectedVersion, string IdempotencyKey,
    Guid ActorUserId, string? CorrelationId = null)
{
    public Guid? ExecutingAgentId { get; init; }
}
public sealed record GetSupplierBillAccountingQuery(Guid CompanyId, Guid BillId);
public sealed record GetSupplierBillPostingApprovalQuery(Guid CompanyId, Guid BillId, long? CurrentVersion, Guid? ApprovalId);
public sealed record CreateNativeSupplierCreditNoteCommand(
    Guid CompanyId, Guid OriginalBillId, string CreditNoteNumber, DateOnly BillDate,
    DateOnly DueDate, string Reason, SupplierBillAccountingInput Accounting,
    Guid ActorUserId, string IdempotencyKey, string? CorrelationId = null)
{
    public StatutoryDocumentInput? CreditDocument { get; init; }
    public Guid? SourceDocumentId { get; init; }
}
public sealed record GetSupplierBillPayablesReconciliationQuery(Guid CompanyId, DateOnly? ThroughDate = null);

public interface ISupplierBillAccountingPolicy
{
    Task<SupplierBillAccountingPreviewDto> PreviewAsync(
        PreviewSupplierBillAccountingQuery query, CancellationToken cancellationToken);
}

public interface ISupplierBillPostingApprovalQuery
{
    Task<SupplierBillPostingApprovalDto?> GetAsync(GetSupplierBillPostingApprovalQuery query, CancellationToken cancellationToken);
}

public interface ISupplierBillAccountingService
{
    Task<SupplierBillAccountingPreviewDto> PreviewAsync(PreviewSupplierBillAccountingQuery query, CancellationToken cancellationToken);
    Task<SupplierBillAccountingReferenceDataDto> GetReferenceDataAsync(GetSupplierBillAccountingQuery query, CancellationToken cancellationToken);
    Task<SupplierBillAccountingSubmissionResult> SubmitAsync(SubmitSupplierBillAccountingCommand command, CancellationToken cancellationToken);
    Task<SupplierBillAccountingPostingResult> PostAsync(PostSupplierBillAccountingCommand command, CancellationToken cancellationToken);
    Task<SupplierBillAccountingStateDto> GetAsync(GetSupplierBillAccountingQuery query, CancellationToken cancellationToken);
    Task<SupplierBillAccountingStateDto> CreateCreditNoteAsync(CreateNativeSupplierCreditNoteCommand command, CancellationToken cancellationToken);
    Task<SupplierBillPayablesReconciliationDto> ReconcileAsync(GetSupplierBillPayablesReconciliationQuery query, CancellationToken cancellationToken);
}

public sealed class SupplierBillAccountingException : Exception
{
    public SupplierBillAccountingException(string reasonCode, string message, bool isConflict = false) : base(message)
    {
        ReasonCode = string.IsNullOrWhiteSpace(reasonCode)
            ? throw new ArgumentException("ReasonCode is required.", nameof(reasonCode))
            : reasonCode.Trim();
        IsConflict = isConflict;
    }

    public string ReasonCode { get; }
    public bool IsConflict { get; }
}
