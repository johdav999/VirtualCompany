using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class FinanceConversationRunProcessor
{
    private async Task<bool> ObserveToolResultAsync(FinanceConversationRun run, FinanceConversationRunStep step,
        Guid executionId, IReadOnlyDictionary<string, JsonNode?>? payload, string policyJson, bool requiresReconciliation,
        DateTime now, CancellationToken ct)
    {
        var outcome = await ReadWorkflowOutcomeAsync(run, step, executionId, payload, requiresReconciliation, ct);
        var result = payload?.ToDictionary(item => item.Key, item => item.Value) ?? [];
        if (outcome.RecordId is Guid recordId)
        {
            result["workflowOutcome"] = new JsonObject
            {
                ["recordType"] = outcome.RecordType, ["recordId"] = recordId,
                ["status"] = outcome.Status, ["path"] = outcome.Path, ["failureCode"] = outcome.Code
            };
        }
        var resultJson = SafeResult(result);
        if (outcome.StepState == FinanceConversationRunStepStatuses.Completed)
        {
            step.Complete(executionId, resultJson, policyJson, now);
            return true;
        }

        if (step.Status != outcome.StepState || step.ResultSummaryJson != resultJson || step.ToolExecutionAttemptId != executionId)
        {
            step.MarkQueued(executionId, resultJson, policyJson, now);
            switch (outcome.StepState)
            {
                case FinanceConversationRunStepStatuses.Reconciling:
                    step.MarkReconciling(now);
                    break;
                case FinanceConversationRunStepStatuses.Blocked:
                    step.Block(outcome.Code ?? "finance_run_workflow_blocked", outcome.Message!, now);
                    return true;
                case FinanceConversationRunStepStatuses.Failed:
                    step.Fail(outcome.Code ?? "finance_run_workflow_failed", outcome.Message!, now);
                    return true;
            }
        }
        return false;
    }

    private async Task<WorkflowResult> ReadWorkflowOutcomeAsync(FinanceConversationRun run, FinanceConversationRunStep step,
        Guid executionId, IReadOnlyDictionary<string, JsonNode?>? payload, bool requiresReconciliation, CancellationToken ct)
    {
        if (!requiresReconciliation && SharedAgentChatTools.IsAdditionalFinanceWorkflow(step.ToolName) &&
            ReadAreaWorkflowOutcome(run.CompanyId, step.ToolName, payload) is { } areaOutcome)
            return areaOutcome;

        if (step.ActionType != "execute")
            return new(requiresReconciliation ? FinanceConversationRunStepStatuses.Reconciling : FinanceConversationRunStepStatuses.Completed);

        var data = payload?.GetValueOrDefault("data") as JsonObject ??
            (payload?.GetValueOrDefault("payload") as JsonObject)?["data"] as JsonObject;
        var result = data?["result"] as JsonObject;
        var arguments = FinanceConversationRunSerialization.ParseArguments(step.NormalizedArgumentsJson);
        switch (step.ToolName)
        {
            case ReportAgentToolIds.Generate:
                return await ReadReportGenerationAsync(run, executionId, arguments, payload, data, ct);
            case CustomerInvoiceWorkflowAgentTools.PrepareDocument:
                return await ReadInvoiceDocumentAsync(run, arguments, result, ct);
            case CustomerInvoiceWorkflowAgentTools.RequestDelivery:
                return await ReadInvoiceDeliveryAsync(run, arguments, result, ct);
            case CustomerInvoiceWorkflowAgentTools.SendReminder:
                return await ReadReminderDeliveryAsync(run, arguments, result, ct);
            case SupplierBillIntakeAgentTools.ScanMailbox:
                return await ReadMailboxScanAsync(run.CompanyId, result, ct);
            case SupplierBillIntakeAgentTools.RequestFortnoxRegistration:
                return await ReadSupplierRegistrationAsync(run.CompanyId, arguments, result, ct);
            case SupplierBillIntakeAgentTools.ApplyFortnoxDraftAction:
                return await ReadSupplierProviderActionAsync(run.CompanyId, step.ApprovalRequestId, arguments, result, ct);
            default:
                return new(requiresReconciliation ? FinanceConversationRunStepStatuses.Reconciling : FinanceConversationRunStepStatuses.Completed);
        }
    }

    private static WorkflowResult? ReadAreaWorkflowOutcome(Guid companyId, string tool, IReadOnlyDictionary<string, JsonNode?>? payload)
    {
        var stored = payload?.GetValueOrDefault("payload") as JsonObject;
        var data = payload?.GetValueOrDefault("data") as JsonObject ?? stored?["data"] as JsonObject;
        var result = data?["result"] as JsonObject ?? data?["transactions"] as JsonObject;
        var metadata = payload?.GetValueOrDefault("metadata") as JsonObject ?? stored?["metadata"] as JsonObject;
        var path = WorkflowValue(result?["path"] ?? result?["href"] ?? metadata?["url"]);
        if (path is null || !FinanceCashOverviewChatReply.IsCompanyLink(path, companyId))
            return null;

        var (type, id, status) = tool switch
        {
            _ when FinancePaymentsAgentTools.Contains(tool) =>
                (FinancePlanningReferenceTypes.PaymentBatch, WorkflowId(result?["batchId"]), WorkflowValue(result?["status"])),
            _ when FinanceIssueAgentToolIds.Contains(tool) =>
                (FinancePlanningReferenceTypes.FinanceIssueFollowUp, WorkflowId(result?["taskId"]), WorkflowValue(result?["taskStatus"])),
            _ when FinanceTransactionsAgentToolIds.Contains(tool) && result?["group"] is JsonObject group =>
                (FinancePlanningReferenceTypes.ReconciliationGroup, WorkflowId(group["id"]), WorkflowValue(group["status"])),
            _ when FinanceTransactionsAgentToolIds.Contains(tool) && result?["job"] is JsonObject job =>
                (FinancePlanningReferenceTypes.StatementImport, WorkflowId(job["id"]), WorkflowValue(job["status"])),
            FinanceAccountingDraftAgentToolIds.ReadPostingEvidence =>
                (FinancePlanningReferenceTypes.ManualJournalDraft, WorkflowId(metadata?["recordId"]), WorkflowValue(metadata?["state"])),
            FinanceCloseComplianceAgentToolIds.AssembleEvidence =>
                (FinancePlanningReferenceTypes.CloseInstance, WorkflowId(metadata?["recordId"]), WorkflowValue(metadata?["freshness"])),
            _ => (null, null, null)
        };
        return type is not null && id is Guid targetId
            ? new(FinanceConversationRunStepStatuses.Completed, type, targetId, status ?? "recorded", path)
            : null;
    }

    private async Task<WorkflowResult> ReadReportGenerationAsync(FinanceConversationRun run, Guid executionId,
        IReadOnlyDictionary<string, JsonNode?> arguments, IReadOnlyDictionary<string, JsonNode?>? payload,
        JsonObject? data, CancellationToken ct)
    {
        var suppliedId = WorkflowId(WorkflowField(WorkflowField(data?["report"], "run"), "id")) ??
            WorkflowId((payload?.GetValueOrDefault("metadata") as JsonObject)?["runId"]);
        var key = WorkflowValue(arguments.GetValueOrDefault("reportKey"));
        var idempotencyKey = $"finance-agent-report:{executionId:N}";
        var row = await _db.ReportRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == run.CompanyId && item.ActorUserId == run.InitiatingUserId &&
                item.Module == "finance" && item.ReportKey == key && item.IdempotencyKey == idempotencyKey &&
                (suppliedId == null || item.Id == suppliedId))
            .Select(item => new { item.Id, item.Status, item.FailureCode }).SingleOrDefaultAsync(ct);
        if (row is null) return new(FinanceConversationRunStepStatuses.Reconciling);
        var state = row.Status switch
        {
            "completed" => FinanceConversationRunStepStatuses.Completed,
            "blocked" => FinanceConversationRunStepStatuses.Blocked,
            "failed" => FinanceConversationRunStepStatuses.Failed,
            "queued" or "running" => FinanceConversationRunStepStatuses.Queued,
            _ => FinanceConversationRunStepStatuses.Reconciling
        };
        return new(state, "report_run", row.Id, row.Status, $"/finance/reports?companyId={run.CompanyId:D}&runId={row.Id:D}",
            row.FailureCode ?? (row.Status == "blocked" ? "report_generation_blocked" : null),
            WorkflowText("Open the saved report to see why generation stopped.", "Öppna den sparade rapporten för att se varför körningen stoppades."));
    }

    private async Task<WorkflowResult> ReadInvoiceDocumentAsync(FinanceConversationRun run,
        IReadOnlyDictionary<string, JsonNode?> arguments, JsonObject? result, CancellationToken ct)
    {
        if (WorkflowId(arguments.GetValueOrDefault("invoiceId")) is not Guid invoiceId ||
            WorkflowId(WorkflowField(result?["artifact"], "id")) is not Guid artifactId)
            return new(FinanceConversationRunStepStatuses.Reconciling);
        var row = await _db.CustomerInvoiceRenderedArtifacts.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == run.CompanyId && item.InvoiceId == invoiceId && item.Id == artifactId)
            .Select(item => new { item.Status, item.FailureCode }).SingleOrDefaultAsync(ct);
        if (row is null) return new(FinanceConversationRunStepStatuses.Reconciling);
        var state = row.Status switch
        {
            CustomerInvoiceRenderStatuses.Rendered => FinanceConversationRunStepStatuses.Completed,
            CustomerInvoiceRenderStatuses.Failed => FinanceConversationRunStepStatuses.Failed,
            CustomerInvoiceRenderStatuses.Pending or CustomerInvoiceRenderStatuses.Rendering => FinanceConversationRunStepStatuses.Queued,
            _ => FinanceConversationRunStepStatuses.Reconciling
        };
        return new(state, "customer_invoice_artifact", artifactId, row.Status, WorkflowInvoicePath(run.CompanyId, invoiceId),
            row.FailureCode, WorkflowText("Open the invoice to see why the document could not be prepared.",
                "Öppna fakturan för att se varför dokumentet inte kunde förberedas."));
    }

    private async Task<WorkflowResult> ReadInvoiceDeliveryAsync(FinanceConversationRun run,
        IReadOnlyDictionary<string, JsonNode?> arguments, JsonObject? result, CancellationToken ct)
    {
        if (WorkflowId(arguments.GetValueOrDefault("invoiceId")) is not Guid invoiceId ||
            WorkflowId(arguments.GetValueOrDefault("artifactId")) is not Guid artifactId ||
            WorkflowId(WorkflowField(result?["delivery"], "id")) is not Guid deliveryId)
            return new(FinanceConversationRunStepStatuses.Reconciling);

        var channel = WorkflowValue(arguments.GetValueOrDefault("channel"));
        var company = run.CompanyId;
        var actor = run.InitiatingUserId;
        var key = FinanceApprovalContinuationBinding.BuildCustomerInvoiceWorkflowKey(arguments);
        var row = channel switch
        {
            CustomerInvoiceDeliveryChannels.Email => await _db.CustomerInvoiceEmailDeliveries.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == company && item.RequestedByUserId == actor && item.InvoiceId == invoiceId &&
                    item.ArtifactId == artifactId && item.Id == deliveryId && item.IdempotencyKey == key)
                .Select(item => new DeliveryState(item.Status, item.FailureCode)).SingleOrDefaultAsync(ct),
            CustomerInvoiceDeliveryChannels.Peppol => await _db.CustomerInvoiceElectronicDeliveries.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == company && item.RequestedByUserId == actor && item.InvoiceId == invoiceId &&
                    item.ArtifactId == artifactId && item.Id == deliveryId && item.IdempotencyKey == key)
                .Select(item => new DeliveryState(item.Status, item.FailureCode)).SingleOrDefaultAsync(ct),
            _ => null
        };
        return DescribeDelivery(row, "customer_invoice_delivery", deliveryId, company, invoiceId);
    }

    private async Task<WorkflowResult> ReadReminderDeliveryAsync(FinanceConversationRun run,
        IReadOnlyDictionary<string, JsonNode?> arguments, JsonObject? result, CancellationToken ct)
    {
        if (WorkflowId(arguments.GetValueOrDefault("invoiceId")) is not Guid invoiceId ||
            WorkflowId(arguments.GetValueOrDefault("reminderDraftId")) is not Guid reminderId ||
            WorkflowId(WorkflowField(result?["delivery"], "id")) is not Guid deliveryId)
            return new(FinanceConversationRunStepStatuses.Reconciling);
        var company = run.CompanyId;
        var key = FinanceApprovalContinuationBinding.BuildCustomerInvoiceWorkflowKey(arguments);
        var row = await _db.CustomerReminderDeliveries.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == company && item.RequestedByUserId == run.InitiatingUserId &&
                item.ReminderDraftId == reminderId && item.Id == deliveryId && item.IdempotencyKey == key &&
                _db.CustomerReminderDrafts.IgnoreQueryFilters().Any(draft =>
                    draft.CompanyId == company && draft.Id == reminderId && draft.InvoiceId == invoiceId))
            .Select(item => new DeliveryState(item.Status, item.FailureCode)).SingleOrDefaultAsync(ct);
        return DescribeDelivery(row, "customer_reminder_delivery", deliveryId, company, invoiceId);
    }

    private static WorkflowResult DescribeDelivery(DeliveryState? row, string recordType, Guid id, Guid company, Guid invoice)
    {
        if (row is null) return new(FinanceConversationRunStepStatuses.Reconciling);
        var state = row.Status switch
        {
            "accepted" or "delivered" => FinanceConversationRunStepStatuses.Completed,
            "pending" or "sending" or "accepted_for_processing" or
                "verifying_participant" or "validating_document" or "submitting" => FinanceConversationRunStepStatuses.Queued,
            "failed" or "rejected" => FinanceConversationRunStepStatuses.Failed,
            "blocked" => FinanceConversationRunStepStatuses.Blocked,
            _ => FinanceConversationRunStepStatuses.Reconciling
        };
        return new(state, recordType, id, row.Status, WorkflowInvoicePath(company, invoice), row.FailureCode,
            WorkflowText("Open the invoice to review the delivery outcome.", "Öppna fakturan för att granska leveransutfallet."));
    }

    private static string WorkflowInvoicePath(Guid company, Guid invoice) => $"/finance/invoices/{invoice:D}?companyId={company:D}";
    private static JsonNode? WorkflowField(JsonNode? node, string key) => (node as JsonObject)?[key];
    private static string? WorkflowValue(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static Guid? WorkflowId(JsonNode? node) =>
        node is JsonValue value && (value.TryGetValue<Guid>(out var id) || Guid.TryParse(WorkflowValue(value), out id)) &&
        id != Guid.Empty ? id : null;
    private static string WorkflowText(string en, string sv) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? sv : en;

    private sealed record DeliveryState(string Status, string? FailureCode);
    private sealed record WorkflowResult(string StepState, string? RecordType = null, Guid? RecordId = null, string? Status = null,
        string? Path = null, string? Code = null, string? Message = null);
}
