using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Tasks;
using VirtualCompany.Domain.Enums;
using static VirtualCompany.Application.Finance.FinanceIssueAgentToolIds;
using static VirtualCompany.Application.Finance.FinanceIssueKinds;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class InternalCompanyToolContract
{
    private async Task<InternalToolExecutionResponse> ExecuteFinanceIssueAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        var write = Commands.Contains(request.ToolName);
        if (!EnsureAction(request, write ? ToolActionType.Execute : ToolActionType.Read, out var failure))
            return failure;
        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        string Text(string en, string sv) => swedish ? sv : en;
        if (_financeFollowUpDb is null || _operationalReports is null)
            return Failed("finance_issue_source_unavailable", Text("Finance issue evidence is unavailable.", "Underlaget för ekonomifrågor är inte tillgängligt."));
        if (write && (request.ApprovedRequestId is null || request.ApprovedRequestId == Guid.Empty))
            return Failed("finance_issue_approval_required", Text("Review the proposed follow-up action first.", "Granska den föreslagna uppföljningsåtgärden först."));

        var companyId = request.CompanyId;
        var payload = request.Payload;
        var evidenceQuery = new FinanceIssueEvidenceQuery(_financeFollowUpDb, _operationalReports, _approvalRequestService, _cashOverviewTime);
        var trackedTasks = _financeFollowUpDb.WorkTasks.AsNoTracking().Where(task => task.CompanyId == companyId && task.Type == WorkType);
        var kind = ReadString(payload, "kind");
        if (kind is not null && !FinanceIssueKinds.All.Contains(kind))
            return NotFound();

        if (request.ToolName == List)
        {
            var take = payload.GetValueOrDefault("take") is JsonValue count && count.TryGetValue<int>(out var requestedTake)
                ? Math.Clamp(requestedTake, 1, 50) : 20;
            var current = new List<FinanceIssueEvidenceQuery.Source>();
            foreach (var category in kind is null ? FinanceIssueKinds.All : [kind])
                current.AddRange(await evidenceQuery.ListAsync(companyId, category, take + 1, ct));
            var selected = current.OrderBy(Priority).ThenByDescending(item => item.UpdatedUtc)
                .ThenBy(item => item.Id).Take(take).ToArray();
            var items = new JsonArray();
            foreach (var item in selected)
                items.Add(Format(item, await FindTaskAsync(item)));

            var summary = selected.Length == 0
                ? Text("No open issues were found in the covered Finance sources.", "Inga öppna frågor hittades i de ekonomiska underlag som kontrollerades.")
                : Text($"{selected.Length} open Finance issues are available for review.", $"{selected.Length} öppna ekonomifrågor finns att granska.");
            return Reply(summary, new()
            {
                ["items"] = items,
                ["truncated"] = current.Count > take,
                ["coverage"] = new JsonArray((kind is null ? FinanceIssueKinds.All : [kind]).Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                ["path"] = $"/finance/anomalies?companyId={companyId:D}"
            });
        }

        var sourceId = ReadGuid(payload, "sourceId");
        var currency = ReadString(payload, "currency")?.ToUpperInvariant();
        TaskDetailDto? task = null;
        if (ReadGuid(payload, "taskId") is Guid taskId)
        {
            task = await ReadTaskAsync(taskId);
            if (task is null)
                return NotFound();
            kind = ReadString(task.InputPayload, "issueKind");
            sourceId = ReadGuid(task.InputPayload, "sourceId");
            currency = ReadString(task.InputPayload, "currency");
        }
        if (kind is null || !FinanceIssueKinds.All.Contains(kind) || sourceId is null || (kind == CashRisk && currency is null))
            return NotFound();

        var source = await evidenceQuery.FindAsync(companyId, kind, sourceId.Value, currency, ct);
        if (source is null)
            return NotFound();
        task ??= await FindTaskAsync(source);
        var reviewHash = EvidenceHash(source);
        if (!write)
            return Reply(source.Active ? Text("The issue is still open in its source record.", "Frågan är fortfarande öppen i källan.")
                : Text("The source record no longer shows this issue.", "Källan visar inte längre den här frågan."), Format(source, task));

        if (!string.Equals(ReadString(payload, "expectedEvidenceHash"), reviewHash, StringComparison.Ordinal))
            return Changed();

        if (request.ToolName == Track)
        {
            if (!source.Active)
                return Changed();
            if (task?.Status != WorkTaskStatusValues.Completed && task is not null)
                return Reply(Text("The existing issue follow-up is ready to review.", "Den befintliga uppföljningen är klar för granskning."), Format(source, task));

            var title = IssueLabel(source);
            var instruction = IssueAction(source);
            var trigger = TaskPrefix(source) + ":" + reviewHash[..24];
            var created = await _proactiveTaskCreationService.CreateAsync(new(new(companyId, request.AgentId, WorkType,
                trigger, request.CorrelationId ?? trigger, instruction, new()
                {
                    ["issueKind"] = JsonValue.Create(source.Kind),
                    ["sourceId"] = JsonValue.Create(source.Id),
                    ["currency"] = JsonValue.Create(source.Kind == CashRisk ? source.Currency : null),
                    ["sourceHref"] = JsonValue.Create(SourcePath(source)),
                    ["evidenceHash"] = JsonValue.Create(reviewHash),
                    ["approvalId"] = JsonValue.Create(request.ApprovedRequestId)
                }, WorkType, title, instruction, Priority(source) <= 1 ? "high" : "normal", null,
                ReadGuid(payload, "assignedAgentId") ?? request.AgentId)), ct);
            return Reply(Text("Issue follow-up is tracked in Work.", "Uppföljningen finns i Arbete."),
                Format(source, await ReadTaskAsync(created.TaskId)));
        }

        if (task is null || ReadGuid(payload, "taskId") != task.Id)
            return Changed();

        var action = ReadString(payload, "action");
        var requestedOwner = ReadGuid(payload, "assignedAgentId");
        if (action == "assign" && task.Status != WorkTaskStatusValues.Completed && requestedOwner is not null &&
            task.AssignedAgentId == requestedOwner ||
            action == "complete" && task.Status == WorkTaskStatusValues.Completed &&
            ReadGuid(task.OutputPayload, "approvalId") == request.ApprovedRequestId)
            return Reply(Text("The reviewed follow-up action is already recorded.", "Den granskade uppföljningsåtgärden är redan registrerad."), Format(source, task));

        if (
            !DateTimeOffset.TryParse(ReadString(payload, "expectedUpdatedAt"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var reviewedAt) || reviewedAt.UtcDateTime != task.UpdatedAt)
            return Changed();

        if (action == "assign" && requestedOwner is Guid assignee && task.Status != WorkTaskStatusValues.Completed)
            await _taskCommandService.ReassignAsync(companyId, task.Id, new(assignee), ct);
        else if (action == "complete" && !source.Active && ReadString(payload, "decisionNote") is { Length: <= 500 } note)
        {
            if (task.Status != WorkTaskStatusValues.Completed)
                await _taskCommandService.UpdateStatusAsync(companyId, task.Id, new(WorkTaskStatusValues.Completed, new()
                {
                    ["approvalId"] = JsonValue.Create(request.ApprovedRequestId),
                    ["sourceHref"] = JsonValue.Create(SourcePath(source)),
                    ["verifiedEvidenceHash"] = JsonValue.Create(reviewHash),
                    ["sourceState"] = JsonValue.Create(source.State)
                }, note, null), ct);
        }
        else
            return Failed("finance_issue_action_blocked", Text(
                "Choose a Finance assignee or record a decision after the source confirms resolution.",
                "Välj en ansvarig ekonomiagent eller dokumentera beslutet efter att källan bekräftat lösningen."));

        return Reply(Text("The issue follow-up was updated.", "Uppföljningen har uppdaterats."),
            Format(source, await ReadTaskAsync(task.Id)));

        async Task<TaskDetailDto?> ReadTaskAsync(Guid id)
        {
            try
            {
                var existing = await _taskQueryService.GetByIdAsync(companyId, new(id), ct);
                return existing.Type == WorkType ? existing : null;
            }
            catch (Exception exception) when (exception is KeyNotFoundException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        async Task<TaskDetailDto?> FindTaskAsync(FinanceIssueEvidenceQuery.Source item)
        {
            var prefix = TaskPrefix(item) + ":";
            var latest = await trackedTasks.Where(row => row.TriggerEventId != null && row.TriggerEventId.StartsWith(prefix))
                .OrderBy(row => row.Status == WorkTaskStatus.Completed).ThenByDescending(row => row.UpdatedUtc)
                .Select(row => (Guid?)row.Id).FirstOrDefaultAsync(ct);
            return latest.HasValue ? await ReadTaskAsync(latest.Value) : null;
        }

        JsonObject Format(FinanceIssueEvidenceQuery.Source item, TaskDetailDto? tracked) => new()
        {
            ["kind"] = item.Kind, ["sourceId"] = JsonValue.Create(item.Id), ["title"] = IssueLabel(item),
            ["sourceState"] = item.State, ["isOpen"] = item.Active, ["resolutionVerified"] = !item.Active,
            ["evidenceHash"] = EvidenceHash(item), ["nextAction"] = IssueAction(item),
            ["updatedAt"] = JsonValue.Create(item.UpdatedUtc), ["sourceHref"] = SourcePath(item),
            ["amount"] = JsonValue.Create(item.Amount), ["currency"] = item.Currency,
            ["taskId"] = JsonValue.Create(tracked?.Id), ["taskUpdatedAt"] = JsonValue.Create(tracked?.UpdatedAt),
            ["taskStatus"] = tracked?.Status, ["owner"] = tracked?.AssignedAgent?.DisplayName,
            ["path"] = tracked is not null ? FollowUpHref(companyId, tracked.Id) : SourcePath(item)
        };

        string IssueLabel(FinanceIssueEvidenceQuery.Source item) => item.Kind switch
        {
            DuplicateImport => Text($"Duplicate statement row {item.RowNumber}", $"Dubblett på kontoutdragsrad {item.RowNumber}"),
            MissingDocument => Text($"Missing document for bill {item.Reference}", $"Underlag saknas för leverantörsfaktura {item.Reference}"),
            FailedDelivery => Text("Invoice delivery needs attention", "Fakturaleveransen behöver granskas"),
            StaleApproval => Text("Finance approval needs a fresh review", "Ekonomigodkännandet behöver granskas på nytt"),
            CashRisk => Text($"Projected cash shortfall in {item.Currency}", $"Prognostiserad likviditetsbrist i {item.Currency}"),
            _ => Text("Bank entry needs reconciliation", "Bankposten behöver stämmas av")
        };

        string IssueAction(FinanceIssueEvidenceQuery.Source item) => item.Kind switch
        {
            DuplicateImport => Text("Compare the imported row with the retained transaction before deciding how to handle it.",
                "Jämför den importerade raden med den sparade transaktionen innan du beslutar hur den ska hanteras."),
            MissingDocument => Text("Locate and link the original supplier bill document.", "Hitta och länka leverantörsfakturans originalunderlag."),
            FailedDelivery => Text("Check the recorded provider outcome and the invoice delivery history.",
                "Kontrollera leverantörens registrerade utfall och fakturans leveranshistorik."),
            StaleApproval => Text("Review the current source and request a new approval when the action is still needed.",
                "Granska det aktuella underlaget och begär ett nytt godkännande om åtgärden behövs."),
            CashRisk => Text("Review cash evidence, collection dates, and upcoming obligations.",
                "Granska likviditetsunderlag, förväntade inbetalningar och kommande åtaganden."),
            _ => Text("Review possible matches and any remaining balance in bank reconciliation.",
                "Granska möjliga matchningar och eventuellt återstående belopp i bankavstämningen.")
        };

        string SourcePath(FinanceIssueEvidenceQuery.Source item) => item.Kind switch
        {
            DuplicateImport => $"/finance/transactions/imports?companyId={companyId:D}&jobId={item.ParentId:D}",
            MissingDocument => $"/finance/supplier-bills/{item.Id:D}?companyId={companyId:D}",
            FailedDelivery => $"/finance/invoices/{item.ParentId:D}?companyId={companyId:D}",
            StaleApproval => $"/approvals?companyId={companyId:D}&approvalId={item.Id:D}",
            CashRisk => $"/finance/cash-forecast?companyId={companyId:D}&currency={Uri.EscapeDataString(item.Currency ?? string.Empty)}",
            _ => $"/finance/accounting/reconciliation/{item.Id:D}?companyId={companyId:D}"
        };

        InternalToolExecutionResponse Reply(string summary, JsonObject result) =>
            InternalToolExecutionResponse.Succeeded(summary, new() { ["result"] = result }, Metadata(request, "finance_issue_queue"));
        InternalToolExecutionResponse NotFound() => Failed("finance_issue_not_found",
            Text("Select an accessible Finance issue or follow-up in this company.", "Välj en tillgänglig ekonomifråga eller uppföljning i det här företaget."));
        InternalToolExecutionResponse Changed() => Failed("finance_issue_evidence_changed",
            Text("The evidence or follow-up changed. Review its current state before continuing.", "Underlaget eller uppföljningen har ändrats. Granska aktuell status innan du fortsätter."));
    }

    private static string TaskPrefix(FinanceIssueEvidenceQuery.Source item) =>
        $"finance-issue:{item.Kind}:{item.Id:N}:{(item.Kind == CashRisk ? item.Currency : string.Empty)}";

    private static string EvidenceHash(FinanceIssueEvidenceQuery.Source item) =>
        FinanceApprovalContinuationBinding.ComputeTargetSnapshotHash(new JsonArray(Serialize(item)));

    private static int Priority(FinanceIssueEvidenceQuery.Source item) => item.Kind switch
    {
        CashRisk => 0,
        StaleApproval or FailedDelivery => 1,
        MissingDocument or DuplicateImport => 2,
        _ => 3
    };
}
