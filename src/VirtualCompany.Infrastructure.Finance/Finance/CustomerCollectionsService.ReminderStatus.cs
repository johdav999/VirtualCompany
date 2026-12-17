using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class CustomerCollectionsService
{
    public async Task<IReadOnlyList<CustomerReminderStatusDto>> GetReminderStatusAsync(
        Guid companyId, Guid invoiceId, Guid? reminderDraftId, CancellationToken cancellationToken)
    {
        await RequireInvoiceAsync(companyId, invoiceId, cancellationToken);
        var drafts = await db.CustomerReminderDrafts.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.InvoiceId == invoiceId &&
                (!reminderDraftId.HasValue || item.Id == reminderDraftId.Value))
            .OrderByDescending(item => item.CreatedUtc).ThenBy(item => item.Id)
            .Take(10).ToArrayAsync(cancellationToken);
        var draftIds = drafts.Select(item => item.Id).ToArray();
        var approvalIds = drafts.Where(item => item.ApprovalRequestId.HasValue)
            .Select(item => item.ApprovalRequestId!.Value).ToArray();
        var deliveries = await db.CustomerReminderDeliveries.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && draftIds.Contains(item.ReminderDraftId))
            .OrderByDescending(item => item.CreatedUtc).ThenBy(item => item.Id)
            .ToArrayAsync(cancellationToken);
        var approvals = await db.ApprovalRequests.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && approvalIds.Contains(item.Id) && draftIds.Contains(item.TargetEntityId))
            .ToDictionaryAsync(item => item.Id, cancellationToken);

        return drafts.Select(draft =>
        {
            var delivery = deliveries.FirstOrDefault(item => item.ReminderDraftId == draft.Id);
            var approvalStatus = draft.ApprovalRequestId is Guid id &&
                approvals.TryGetValue(id, out var approval) && approval.TargetEntityId == draft.Id
                    ? approval.Status.ToStorageValue() : null;
            return new CustomerReminderStatusDto(draft.Id, draft.InvoiceId, draft.Stage, draft.Status,
                draft.Version, draft.SourceHash, draft.ApprovalRequestId, approvalStatus, draft.PreparedOpenAmount,
                draft.Currency, draft.CreatedUtc, delivery is null ? null : MapDelivery(delivery));
        }).ToArray();
    }
}
