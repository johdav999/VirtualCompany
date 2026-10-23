using VirtualCompany.Shared;

namespace VirtualCompany.Application.Finance;

/// <summary>Separates pending invoice review work from drafts and completed review history.</summary>
public static class FinanceInvoiceReviewQueuePolicy
{
    public static bool Includes(string? invoiceStatus, string? reviewTaskStatus)
    {
        var status = FinanceInvoiceApprovalStatuses.Normalize(invoiceStatus ?? string.Empty);
        if (status is not ("pending" or "pending_approval" or "awaiting_approval")) return false;

        var reviewStatus = FinanceInvoiceApprovalStatuses.Normalize(reviewTaskStatus ?? string.Empty);
        return reviewStatus is not ("completed" or "approved" or "rejected" or "cancelled" or "canceled");
    }
}
