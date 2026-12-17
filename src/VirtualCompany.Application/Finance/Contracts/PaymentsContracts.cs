using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Application.Agents;
using VirtualCompany.Shared;

namespace VirtualCompany.Application.Finance;

public sealed record FinanceHistoricalReceivablePaymentDto(
    Guid InvoiceId,
    string CustomerName,
    DateTime DueUtc,
    DateTime PaidUtc,
    decimal InvoiceAmount,
    string Currency,
    Guid? CustomerId = null);

public sealed record RequestSupplierInvoicePaymentProposalCommand(
    Guid CompanyId,
    Guid BillId,
    Guid? ActorUserId,
    string ActorDisplayName = "Finance user");

public sealed record ExportSupplierInvoicePaymentInstructionCommand(
    Guid CompanyId,
    Guid BillId,
    Guid? ActorUserId,
    string ActorDisplayName,
    string ExportMode = "register_payment",
    string ProviderKey = FinanceIntegrationProviderKeys.Fortnox);

public sealed record ReadSupplierBillPaymentReviewQuery(Guid CompanyId, Guid BillId);
public sealed record RequestReviewedSupplierBillPaymentProposalCommand(Guid CompanyId, Guid BillId, Guid ActorUserId, string ExpectedPaymentHash);

public sealed record SupplierBillPaymentReviewDto(Guid BillId, decimal OutstandingAmount, string Currency, DateTime DueUtc,
    string SettlementStatus, Guid? ProposalId, Guid? ProposalApprovalId, string? ProposalStatus, string? ExportStatus,
    string? ReviewHash, string? BlockingReason, IReadOnlyList<SupplierBillReconciliationEvidenceDto> Reconciliation,
    IReadOnlyList<SupplierBillAllocationEvidenceDto> Allocations);

public sealed record SupplierBillReconciliationEvidenceDto(Guid GroupId, string Status, Guid? BankTransactionId, DateTime UpdatedUtc);
public sealed record SupplierBillAllocationEvidenceDto(Guid PaymentId, decimal Amount, string Currency, string Status);

public sealed class SupplierBillPaymentReviewException(string reasonCode) : Exception(reasonCode)
{
    public string ReasonCode { get; } = reasonCode;
}

public static class SupplierBillPaymentReviewReasons
{
    public const string BillNotFound = "supplier_bill_not_found";
    public const string NotPosted = "supplier_bill_payment_requires_posting";
    public const string AuthorityUnavailable = "supplier_bill_payment_authority_unavailable";
    public const string NotPayable = "supplier_bill_payment_not_payable";
    public const string ExistingProposal = "supplier_bill_payment_existing_proposal";
    public const string ReconcileExport = "supplier_bill_payment_reconcile_export";
    public const string StaleReview = "supplier_bill_payment_review_stale";
    public const string ActorRequired = "supplier_bill_payment_actor_required";
}

public interface IFinanceSupplierPaymentProposalService
{
    Task<SupplierInvoicePaymentProposalDto> RequestPaymentProposalAsync(
        RequestSupplierInvoicePaymentProposalCommand command,
        CancellationToken cancellationToken);

    Task<SupplierInvoicePaymentProposalDto> ExportPaymentInstructionAsync(
        ExportSupplierInvoicePaymentInstructionCommand command,
        CancellationToken cancellationToken);

    Task<SupplierBillPaymentReviewDto> ReadReviewAsync(ReadSupplierBillPaymentReviewQuery query, CancellationToken cancellationToken);
    Task<SupplierInvoicePaymentProposalDto> RequestReviewedProposalAsync(
        RequestReviewedSupplierBillPaymentProposalCommand command, CancellationToken cancellationToken);
}

