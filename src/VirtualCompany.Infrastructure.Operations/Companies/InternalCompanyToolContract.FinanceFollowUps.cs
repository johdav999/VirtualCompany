using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Tasks;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using static VirtualCompany.Application.Finance.FinanceCashOverviewAgentToolIds;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class InternalCompanyToolContract
{
    internal const string FinanceFollowUpType = FollowUpTaskType;
    private readonly VirtualCompanyDbContext? _financeFollowUpDb;

    private async Task<InternalToolExecutionResponse> ExecuteFinanceFollowUpAsync(
        InternalToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var write = FollowUpCommands.Contains(request.ToolName);
        if (!EnsureAction(request, write ? ToolActionType.Execute : ToolActionType.Read, out var failure))
            return failure;

        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        string Text(string en, string sv) => swedish ? sv : en;
        var payload = request.Payload;
        if (write && (request.ApprovedRequestId is not Guid approvalId || approvalId == Guid.Empty))
            return Failed("finance_follow_up_approval_required", Text("Review the proposed follow-up first.",
                "Granska den föreslagna uppföljningen först."));

        if (request.ToolName is ReadFollowUp or UpdateFollowUp)
        {
            if (ReadGuid(payload, "taskId") is not Guid taskId)
                return Unavailable();
            try
            {
                var task = await _taskQueryService.GetByIdAsync(request.CompanyId, new(taskId), cancellationToken);
                if (task.Type != FinanceFollowUpType || !task.InputPayload.ContainsKey("recordId"))
                    return Unavailable();

                if (!write)
                    return TaskResult(task);

                var action = ReadString(payload, "action");
                var assignee = ReadGuid(payload, "assignedAgentId");
                var note = ReadString(payload, "completionNote");
                if (!DateTimeOffset.TryParse(ReadString(payload, "expectedUpdatedAt"), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var expectedUpdatedAt) ||
                    task.UpdatedAt != expectedUpdatedAt.UtcDateTime || task.Status == WorkTaskStatusValues.Completed)
                    return Changed();

                if (action == "assign" && assignee is Guid owner)
                    await _taskCommandService.ReassignAsync(request.CompanyId, task.Id, new(owner), cancellationToken);
                else if (action == "complete" && !string.IsNullOrWhiteSpace(note) && note.Length <= 500)
                    await _taskCommandService.UpdateStatusAsync(request.CompanyId, task.Id, new(
                        WorkTaskStatusValues.Completed, new()
                        {
                            ["approvalId"] = JsonValue.Create(request.ApprovedRequestId),
                            ["sourceHref"] = task.InputPayload.GetValueOrDefault("sourceHref")?.DeepClone()
                        }, note, null), cancellationToken);
                else
                    return Failed("finance_follow_up_action_invalid", Text(
                        "Select an agent to assign or enter the outcome to complete the follow-up.",
                        "Välj en agent för tilldelning eller ange utfallet för att slutföra uppföljningen."));

                return TaskResult(await _taskQueryService.GetByIdAsync(request.CompanyId, new(taskId), cancellationToken));
            }
            catch (Exception ex) when (ex is KeyNotFoundException or TaskValidationException or UnauthorizedAccessException)
            {
                return Unavailable();
            }
        }

        if (_operationalReports is null || _financeFollowUpDb is null ||
            ReadGuid(payload, "recordId") is not Guid recordId ||
            ReadString(payload, "recordType") is not ("invoice" or "supplier_bill"))
            return Unavailable();

        var recordType = ReadString(payload, "recordType")!;
        var requestedDate = (DateOnly?)null;
        if (payload.GetValueOrDefault("scenarioDate") is { } dateNode)
        {
            if (!TryCashDate(dateNode, out var date))
                return Failed("finance_follow_up_date_invalid", Text("Enter a valid forecast date.", "Ange ett giltigt prognosdatum."));
            requestedDate = date;
        }

        var today = DateOnly.FromDateTime(_cashOverviewTime.GetUtcNow().UtcDateTime);
        var report = await _operationalReports.GetAsync(new(request.CompanyId, today, 30), cancellationToken);
        var isInvoice = recordType == "invoice";
        var row = (isInvoice ? report.Receivables : report.Payables).SingleOrDefault(item => item.Id == recordId);
        if (row is null || row.RemainingAmount <= 0m)
            return Unavailable();

        var firstDate = today.AddDays(1);
        var originalDate = DateOnly.FromDateTime(row.DueUtc);
        if (originalDate < firstDate)
            originalDate = firstDate;
        var first = isInvoice ? row.RemainingAmount : -row.RemainingAmount;
        FinanceCashOverviewProjection.CurrencyForecast? comparison = null;
        if (requestedDate is DateOnly nextDate)
        {
            if (nextDate < firstDate || nextDate > report.ThroughDate || nextDate == originalDate ||
                originalDate > report.ThroughDate)
                return Failed("finance_follow_up_date_invalid", Text(
                    "Choose a different date within the forecast horizon for this obligation.",
                    "Välj ett annat datum inom prognosperioden för den här posten."));

            var scenario = FinanceCashOverviewProjection.Project(report with { CurrencyFilter = row.Currency }, null,
                [new(originalDate, -first, null), new(nextDate, first, null)], dailyBrief: false, swedish);
            comparison = scenario.Forecasts.SingleOrDefault(item => item.Currency == row.Currency);
        }

        var reviewHash = FinanceApprovalContinuationBinding.ComputePayloadHash(new Dictionary<string, JsonNode?>
        {
            ["companyId"] = JsonValue.Create(request.CompanyId),
            ["recordId"] = JsonValue.Create(recordId),
            ["recordType"] = JsonValue.Create(recordType),
            ["sourceUpdatedAt"] = JsonValue.Create(row.SourceUpdatedUtc),
            ["amount"] = JsonValue.Create(row.RemainingAmount),
            ["currency"] = JsonValue.Create(row.Currency),
            ["dueAt"] = JsonValue.Create(row.DueUtc),
            ["scenarioDate"] = JsonValue.Create(requestedDate),
            ["scenario"] = comparison is null ? null : Serialize(comparison)
        });
        var trigger = FinanceFollowUpTrigger(recordId, isInvoice);
        var existingId = await FindFollowUpAsync(request.CompanyId, trigger, request.ApprovedRequestId, cancellationToken);
        if (write && !string.Equals(ReadString(payload, "expectedReviewHash"), reviewHash, StringComparison.Ordinal))
            return Changed();

        if (write)
        {
            if (existingId is Guid existing)
                return TaskResult(await _taskQueryService.GetByIdAsync(request.CompanyId, new(existing), cancellationToken));

            var title = isInvoice ? Text("Review collection", "Granska indrivning") : Text("Review supplier payment date", "Granska leverantörens betalningsdatum");
            var instruction = isInvoice
                ? Text("Check the outstanding balance and agree on the next collection action.", "Kontrollera utestående belopp och kom överens om nästa indrivningsåtgärd.")
                : Text("Check the due date and liquidity before proposing a payment date.", "Kontrollera förfallodag och likviditet innan ett betalningsdatum föreslås.");
            var result = await _proactiveTaskCreationService.CreateAsync(new(new(request.CompanyId, request.AgentId,
                FinanceFollowUpType, trigger, trigger, instruction, new()
                {
                    ["recordId"] = JsonValue.Create(recordId),
                    ["recordType"] = JsonValue.Create(recordType),
                    ["sourceHref"] = JsonValue.Create(row.DeepLink),
                    ["reviewHash"] = JsonValue.Create(reviewHash),
                    ["approvalId"] = JsonValue.Create(request.ApprovedRequestId),
                    ["remainingAmount"] = JsonValue.Create(row.RemainingAmount),
                    ["currency"] = JsonValue.Create(row.Currency),
                    ["proposedDate"] = JsonValue.Create(requestedDate),
                    ["projectedCash"] = JsonValue.Create(comparison?.ProjectedCash),
                    ["scenarioEndingCash"] = JsonValue.Create(comparison?.ScenarioEndingCash)
                }, FinanceFollowUpType, $"{title} · {row.Number}", instruction,
                row.DaysOverdue > 0 ? WorkTaskPriority.High.ToStorageValue() : WorkTaskPriority.Normal.ToStorageValue(),
                null, request.AgentId)), cancellationToken);
            return TaskResult(await _taskQueryService.GetByIdAsync(request.CompanyId, new(result.TaskId), cancellationToken));
        }

        return Reply(Text("The current obligation is ready for follow-up review.", "Den aktuella posten är klar för granskning av uppföljning."),
            new JsonObject
            {
                ["recordId"] = JsonValue.Create(recordId), ["recordType"] = recordType, ["reference"] = row.Number,
                ["remainingAmount"] = row.RemainingAmount, ["currency"] = row.Currency,
                ["dueAt"] = JsonValue.Create(row.DueUtc), ["reviewHash"] = reviewHash, ["proposedDate"] = JsonValue.Create(requestedDate),
                ["comparison"] = comparison is null ? null : Serialize(comparison),
                ["taskId"] = JsonValue.Create(existingId), ["sourceHref"] = row.DeepLink,
                ["href"] = existingId is Guid found ? FollowUpHref(request.CompanyId, found) : row.DeepLink
            });

        InternalToolExecutionResponse TaskResult(TaskDetailDto task) =>
            Reply(Text("The tracked Finance follow-up was read.", "Den spårade ekonomiuppföljningen har hämtats."),
                new JsonObject
                {
                    ["taskId"] = JsonValue.Create(task.Id), ["title"] = task.Title, ["status"] = task.Status,
                    ["assignedAgentId"] = JsonValue.Create(task.AssignedAgentId), ["owner"] = task.AssignedAgent?.DisplayName,
                    ["updatedAt"] = JsonValue.Create(task.UpdatedAt), ["completedAt"] = JsonValue.Create(task.CompletedAt),
                    ["sourceHref"] = task.InputPayload.GetValueOrDefault("sourceHref")?.DeepClone(),
                    ["href"] = FollowUpHref(request.CompanyId, task.Id)
                });
        InternalToolExecutionResponse Reply(string summary, JsonObject result) =>
            InternalToolExecutionResponse.Succeeded(summary, new() { ["result"] = result }, Metadata(request, "finance_follow_up"));
        InternalToolExecutionResponse Unavailable() =>
            Failed("finance_follow_up_not_found", Text("Open an accessible open invoice, supplier bill, or Finance follow-up in this company.",
                "Öppna en tillgänglig obetald kundfaktura, leverantörsfaktura eller ekonomiuppföljning i det här företaget."));
        InternalToolExecutionResponse Changed() =>
            Failed("finance_follow_up_changed", Text("The underlying evidence changed. Review the current follow-up and try again.",
                "Underlaget har ändrats. Granska den aktuella uppföljningen och försök igen."));
    }

    private async Task<IReadOnlyList<FinanceCashOverviewProjection.RankedItem>> ResolveOverviewFollowUpsAsync(
        Guid companyId, IReadOnlyList<FinanceCashOverviewProjection.RankedItem> items, CancellationToken cancellationToken)
    {
        var enriched = new List<FinanceCashOverviewProjection.RankedItem>(items.Count);
        foreach (var item in items)
        {
            var current = item;
            if (item.RecordId is Guid id && item.Kind is "overdue_receivable" or "supplier_payment_due" &&
                await FindFollowUpAsync(companyId, FinanceFollowUpTrigger(id, item.Kind == "overdue_receivable"), null, cancellationToken) is Guid taskId)
            {
                try
                {
                    var task = await _taskQueryService.GetByIdAsync(companyId, new(taskId), cancellationToken);
                    if (task.InputPayload.ContainsKey("recordId"))
                        current = current with { Owner = task.AssignedAgent?.DisplayName, FollowUpHref = FollowUpHref(companyId, taskId) };
                }
                catch (Exception ex) when (ex is KeyNotFoundException or UnauthorizedAccessException)
                {
                    // The current actor may see the obligation without access to the follow-up.
                }
            }
            enriched.Add(current);
        }
        return enriched;
    }

    private static string FinanceFollowUpTrigger(Guid recordId, bool isInvoice) =>
        $"finance-follow-up:{(isInvoice ? "collection" : "payment_date")}:{recordId:N}";

    private async Task<Guid?> FindFollowUpAsync(Guid companyId, string trigger, Guid? approvalId,
        CancellationToken cancellationToken)
    {
        var tasks = _financeFollowUpDb!.WorkTasks.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.Type == FinanceFollowUpType && item.TriggerEventId == trigger);
        var open = await tasks.Where(item => item.Status != WorkTaskStatus.Completed)
            .OrderBy(item => item.CreatedUtc).Select(item => (Guid?)item.Id).FirstOrDefaultAsync(cancellationToken);
        if (open.HasValue || !approvalId.HasValue)
            return open;

        await foreach (var task in tasks.AsAsyncEnumerable().WithCancellation(cancellationToken))
            if (ReadGuid(task.InputPayload, "approvalId") == approvalId)
                return task.Id;
        return null;
    }

    internal static string FollowUpHref(Guid companyId, Guid taskId) =>
        $"/work?companyId={companyId:D}&tab=tasks&taskId={taskId:D}";
}
