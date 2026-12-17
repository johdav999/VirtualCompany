namespace VirtualCompany.Application.Finance;

public static class SupplierBillIntakeAgentTools
{
    public const string ListInbox = "list_supplier_bill_inbox";
    public const string ReadInboxItem = "read_supplier_bill_inbox_item";
    public const string ScanMailbox = "scan_supplier_bill_mailbox";
    public const string ApplyBusinessReview = "apply_supplier_bill_business_review";
    public const string RequestFortnoxRegistration = "request_supplier_bill_fortnox_registration";
    public const string ApplyFortnoxDraftAction = "apply_supplier_bill_fortnox_draft_action";
    public const string LinkSourcePdf = "link_supplier_bill_source_pdf";

    public const string Approve = "approve";
    public const string Reject = "reject";
    public const string RequestClarification = "request_clarification";
    public const string AttachSource = "attach_source";
    public const string UpdateDraft = "update_draft";
    public const string Bookkeep = "bookkeep";
    public const string OriginatingProviderApproval = "originatingAgentApprovalId";
    public const string ApprovedProviderAction = "approvedAgentAction";
    public const string SourceDocumentChecksumKey = "checksum_sha256";

    public static bool IsBusinessAction(string? action) => action is Approve or Reject or RequestClarification;
    public static bool IsDraftAction(string? action) => action is AttachSource or UpdateDraft or Bookkeep;
}

public sealed record SupplierBillInboxAgentReview(
    Guid InboxItemId,
    string BillReference,
    string? SupplierName,
    decimal? Amount,
    decimal? VatAmount,
    string? Currency,
    DateTime? BillDateUtc,
    DateTime? DueDateUtc,
    string Status,
    Guid? OperationalBillId,
    bool HasRetainedSource,
    bool HasDuplicate,
    bool CanReview,
    bool CanApprove,
    bool CanRequestFortnoxRegistration,
    string? ProviderBlocker,
    string ReviewHash,
    IReadOnlyList<string> ValidationCodes,
    FinanceBillFortnoxRegistrationDto? FortnoxRegistration,
    SupplierBillMailboxPdfEvidence? SourcePdf);

public sealed record SupplierBillMailboxPdfEvidence(Guid AttachmentSnapshotId, string Sha256, Guid? DocumentId);

public sealed record LinkSupplierBillMailboxPdfCommand(Guid CompanyId, Guid InboxItemId, Guid AttachmentSnapshotId,
    string ExpectedSourceSha256, string ExpectedReviewHash, Guid ActorUserId, Guid OriginatingApprovalId);

public sealed record SupplierBillMailboxPdfLinkReceipt(Guid InboxItemId, Guid BillId, Guid DocumentId, string Sha256);

public sealed record ApplySupplierBillInboxAgentReviewCommand(
    Guid CompanyId,
    Guid InboxItemId,
    Guid OriginatingApprovalId,
    Guid ActorUserId,
    string ActorDisplayName,
    string Action,
    string Rationale,
    string ExpectedReviewHash);

public sealed record SupplierBillInboxAgentReviewReceipt(
    Guid InboxItemId, Guid ReviewActionId, string Status, Guid? OperationalBillId);

public sealed record SupplierBillFortnoxAgentReview(
    Guid BillId, string BillNumber, string ReviewHash, string? ProviderInvoiceNumber, string? AttachmentStatus,
    string? DraftStatus, string? AttachmentBlocker, string? UpdateBlocker, string? BookingBlocker);

public sealed record ApplySupplierBillFortnoxAgentActionCommand(
    Guid CompanyId, Guid BillId, Guid OriginatingApprovalId, Guid ActorUserId, string ActorDisplayName,
    string Action, string ExpectedReviewHash);

public sealed record SupplierBillFortnoxAgentActionReceipt(
    Guid BillId, Guid ActionId, string Action, string Status, bool RequiresReconciliation);
