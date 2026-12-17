using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Companies;

internal static partial class FinanceApprovalContinuationBinding
{
    private static async Task<JsonArray> BuildFinanceFollowUpTargetsAsync(
        VirtualCompanyDbContext db, ToolExecutionAttempt attempt, CancellationToken cancellationToken)
    {
        var companyId = attempt.CompanyId;
        if (attempt.ToolName == FinanceCashOverviewAgentToolIds.UpdateFollowUp)
        {
            var taskId = ReadGuid(attempt.RequestPayload, "taskId");
            var task = await db.WorkTasks.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.CompanyId == companyId && row.Id == taskId &&
                    row.Type == InternalCompanyToolContract.FinanceFollowUpType)
                .Select(row => new { row.Id, row.Status, row.UpdatedUtc, row.AssignedAgentId })
                .SingleOrDefaultAsync(cancellationToken);
            return new(CreateTarget("finance_follow_up", taskId, task));
        }

        var id = ReadGuid(attempt.RequestPayload, "recordId");
        if (ReadString(attempt.RequestPayload, "recordType") == "invoice")
        {
            var invoice = await db.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.CompanyId == companyId && row.Id == id)
                .Select(row => new { row.Id, row.Status, row.Amount, row.PaidAmount, row.UpdatedUtc })
                .SingleOrDefaultAsync(cancellationToken);
            return new(CreateTarget("finance_invoice", id, invoice));
        }

        var bill = await db.FinanceBills.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CompanyId == companyId && row.Id == id)
            .Select(row => new { row.Id, row.Status, row.Amount, row.PaidAmount, row.UpdatedUtc })
            .SingleOrDefaultAsync(cancellationToken);
        return new(CreateTarget("finance_bill", id, bill));
    }
}
