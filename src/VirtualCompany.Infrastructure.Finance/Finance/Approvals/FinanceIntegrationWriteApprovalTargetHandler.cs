using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class FinanceIntegrationWriteApprovalTargetHandler : IApprovalTargetHandler
{
    private readonly VirtualCompanyDbContext _dbContext;
    private readonly IServiceProvider _serviceProvider;
    public FinanceIntegrationWriteApprovalTargetHandler(VirtualCompanyDbContext dbContext, IServiceProvider serviceProvider)
    {
        _dbContext = dbContext;
        _serviceProvider = serviceProvider;
    }

    public async Task<bool> ExistsAsync(Guid companyId, Guid targetEntityId, CancellationToken cancellationToken) => await _dbContext.FinanceIntegrationWriteCommands.AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.Id == targetEntityId, cancellationToken);
    public async Task<object?> GetReviewMaterialAsync(ApprovalRequest approval, CancellationToken ct)
    {
        object? material = null;
        var write = await _dbContext.FinanceIntegrationWriteCommands.AsNoTracking().SingleAsync(x => x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId, ct);
        material = new
        {
            write.CommandType,
            write.HttpMethod,
            write.Path,
            write.TargetCompany,
            write.ConnectionId,
            write.PayloadHash,
            write.SanitizedPayloadJson
        };
        return material;
    }

    public async Task<ApprovalTargetReviewDetails> GetReviewDetailsAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var comparisons = new List<ApprovalComparisonDto>();
        var evidence = new List<ApprovalEvidenceDto>();
        var write = await _dbContext.FinanceIntegrationWriteCommands.AsNoTracking()
            .Where(x => x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId)
            .Select(x => new { x.Status, Provider = x.Connection == null ? null : x.Connection.ProviderKey, x.SanitizedPayloadJson }).SingleAsync(ct);
        var executionStatus = write.Status.Replace('_', ' ');
        if (write.Provider == "xero")
        {
            var review = System.Text.Json.JsonSerializer.Deserialize<XeroInvoiceReview>(write.SanitizedPayloadJson)!;
            string Label(string en, string sv) => XeroConnectionException.MessageFor(en, sv);
            comparisons.Add(new(Label("Xero organisation", "Xero-organisation"), null, review.TenantId.ToString()));
            comparisons.Add(new(Label("Customer and Xero contact", "Kund och Xero-kontakt"), null,
                $"{review.CustomerName} · {review.Invoice.Contact.ContactID}"));
            comparisons.Add(new(Label("Invoice total including VAT", "Fakturabelopp inklusive moms"), null, $"GBP {review.Total:N2}"));
            comparisons.Add(new(Label("Xero sales account", "Försäljningskonto i Xero"), null, review.Invoice.LineItems[0].AccountCode));
            evidence.Add(new(Label("Source customer invoice", "Ursprunglig kundfaktura"),
                $"/finance/invoices/drafts/{review.DraftId}?companyId={approval.CompanyId}"));
        }
        return new(comparisons, evidence, executionStatus);
    }

    public async Task<ApprovalTargetStateTransition?> ApplyDecisionAsync(ApprovalRequest approval, CancellationToken cancellationToken)
    {
        if (approval.Status == ApprovalRequestStatus.Pending)
            return null;
        var command = await _dbContext.FinanceIntegrationWriteCommands.Include(x => x.Connection).SingleAsync(x => x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId, cancellationToken);
        var previousStatus = command.Status;
        var xeroExport = command.Connection?.ProviderKey == "xero";
        if (xeroExport && (command.ApprovalId != approval.Id || previousStatus != FinanceIntegrationWriteCommandRecordStatuses.AwaitingApproval))
            return null;
        var now = DateTime.UtcNow;
        if (approval.Status == ApprovalRequestStatus.Approved)
        {
            var approver = approval.Steps.FirstOrDefault(x => x.DecidedByUserId.HasValue)?.DecidedByUserId;
            command.MarkApproved(approval.Id, approver, now);
            if (xeroExport)
            {
                var message = new XeroDraftExportMessage(command.CompanyId, command.Id, approval.Id);
                _serviceProvider.GetRequiredService<ICompanyOutboxEnqueuer>().Enqueue(command.CompanyId,
                    XeroDraftExportMessage.Topic, message, command.CorrelationId,
                    idempotencyKey: $"xero.draft:{command.CompanyId:N}:{command.Id:N}:{approval.Id:N}");
            }
            _dbContext.FinanceIntegrationAuditEvents.Add(new FinanceIntegrationAuditEvent(Guid.NewGuid(), command.CompanyId, command.ConnectionId, command.Connection?.ProviderKey ?? "accounting_system", "write_approval_approved", FinanceIntegrationAuditOutcomes.Succeeded, command.CommandType, command.Id, null, approval.Id.ToString("N"), "Approved accounting-system action is ready for provider execution.", now));
            return ApprovalTargetStateTransition.ForFinanceIntegrationWrite(command.Id, previousStatus, command.Status);
        }

        if (approval.Status is ApprovalRequestStatus.Rejected or ApprovalRequestStatus.ChangesRequested or ApprovalRequestStatus.Stale or ApprovalRequestStatus.Superseded or ApprovalRequestStatus.Revoked or ApprovalRequestStatus.Cancelled)
        {
            command.MarkRejected(now);
            return ApprovalTargetStateTransition.ForFinanceIntegrationWrite(command.Id, previousStatus, command.Status);
        }

        if (approval.Status == ApprovalRequestStatus.Expired)
        {
            command.MarkExpired(now);
            return ApprovalTargetStateTransition.ForFinanceIntegrationWrite(command.Id, previousStatus, command.Status);
        }

        return null;
    }

    public async Task AfterDecisionPersistedAsync(ApprovalRequest approval, CancellationToken cancellationToken)
    {
        if (approval.Status != ApprovalRequestStatus.Approved)
            return;
        // Xero execution is already queued atomically with the decision.
        if (await _dbContext.FinanceIntegrationWriteCommands.AsNoTracking().AnyAsync(x =>
            x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId &&
            x.Connection != null && x.Connection.ProviderKey == "xero", cancellationToken))
            return;
        await _serviceProvider.GetRequiredService<IFinanceAccountingActionService>().RetryApprovedAsync(approval.CompanyId, approval.TargetEntityId, cancellationToken);
        await _serviceProvider.GetRequiredService<ISupportRefundFinanceService>().RefreshByWriteRequestAsync(approval.CompanyId, approval.TargetEntityId, cancellationToken);
    }
}
