using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed partial class SharedAgentChatTools
{
    private static readonly Regex FinanceWorkflowReplyPattern = new(
        @"\A\s*(?<action>what is its status|check (?:its|the) status|did it run|did it finish|did it post|did it send|did it work|did it settle|is it resolved|submit it for review|pause it|resume it|track it|create the follow-up|export it as (?<format>csv|xlsx|excel|pdf|json)|approve it|reject it|register it in Fortnox|link the (?:source )?PDF|scan (?:it|the inbox|the mailbox)|vad är status|kontrollera status|kördes den|bokfördes den|skickades den|är den löst|skicka den för granskning|pausa den|återuppta den|följ upp den|exportera den som (?<format>csv|xlsx|excel|pdf|json)|godkänn den|avvisa den|registrera den i Fortnox|länka PDF-underlaget|skanna inkorgen)(?:\s+(?:because|därför att)\s+(?<reason>[^\r\n]+))?\s*[?!.]?\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static SharedAgentChatRecordSet? PreviousFinanceWorkflow(string message, IReadOnlyList<SharedAgentChatRecordSet> sets) =>
        FinanceWorkflowReplyPattern.IsMatch(message) &&
        sets.Where(set => set.IsFromPreviousQuestion && set.Scope == "finance" && set.FinanceWorkflow is not null).ToArray() is
            [{ RecordIds.Length: 1 } record] ? record : null;

    internal static (string RecordType, Guid Id, JsonObject Facts)? ReadFinanceWorkflowRecord(ToolExecutionAttempt attempt)
    {
        if (attempt.Scope != "finance" || attempt.Status != ToolExecutionStatus.Executed)
            return null;
        var metadata = attempt.ResultPayload.GetValueOrDefault("metadata") as JsonObject;
        var data = (attempt.ResultPayload.GetValueOrDefault("payload") as JsonObject)?["data"] as JsonObject;
        var result = data?["result"] as JsonObject;
        var report = data?["report"] as JsonObject;
        if (FinancePaymentsAgentTools.Contains(attempt.ToolName) &&
            Guid.TryParse(result?["batchId"]?.ToString(), out var batchId))
            return (FinancePlanningReferenceTypes.PaymentBatch, batchId, new()
            {
                ["submission"] = result?["submission"]?.DeepClone()
            });
        if (FinanceTransactionsAgentToolIds.Contains(attempt.ToolName))
        {
            var transactions = data?["transactions"] as JsonObject;
            if (Guid.TryParse(transactions?["job"]?["id"]?.ToString(), out var jobId))
                return (FinancePlanningReferenceTypes.StatementImport, jobId, new());
            if (Guid.TryParse(transactions?["group"]?["id"]?.ToString(), out var groupId))
                return (FinancePlanningReferenceTypes.ReconciliationGroup, groupId, new());
        }
        if (SupplierSubscriptionAgentToolIds.Contains(attempt.ToolName))
        {
            if (Guid.TryParse((result?["agreement"]?["id"] ?? result?["subscriptionId"])?.ToString(), out var subscriptionId))
                return (FinancePlanningReferenceTypes.SupplierSubscription, subscriptionId, new());
            if (Guid.TryParse(result?["proposal"]?["id"]?.ToString(), out var proposalId))
                return (FinancePlanningReferenceTypes.SupplierSubscriptionProposal, proposalId, new());
        }
        if (FinanceIssueAgentToolIds.Contains(attempt.ToolName) &&
            Guid.TryParse(result?["sourceId"]?.ToString(), out var issueSource))
        {
            if (Guid.TryParse(result?["taskId"]?.ToString(), out var issueTask))
                return (FinancePlanningReferenceTypes.FinanceIssueFollowUp, issueTask, new());
            return ("finance_issue_source", issueSource, new()
            {
                ["kind"] = result?["kind"]?.DeepClone(), ["currency"] = result?["currency"]?.DeepClone(),
                ["expectedEvidenceHash"] = result?["evidenceHash"]?.DeepClone()
            });
        }
        if (FinanceAccountingDraftAgentToolIds.Contains(attempt.ToolName))
        {
            var draftId = data?["journalPostingEvidence"]?["draftId"] ??
                data?["accountingDraftSubmission"]?["submission"]?["draft"]?["id"] ??
                data?["accountingDraft"]?["draft"]?["id"];
            if (Guid.TryParse(draftId?.ToString(), out var journalDraft))
                return (FinancePlanningReferenceTypes.ManualJournalDraft, journalDraft, new());
        }
        if (attempt.ToolName == FinanceCloseComplianceAgentToolIds.AssembleEvidence &&
            Guid.TryParse(data?["closeEvidence"]?["closeInstanceId"]?.ToString(), out var closeInstance))
            return (FinancePlanningReferenceTypes.CloseInstance, closeInstance, new());
        if (Guid.TryParse(metadata?["runId"]?.ToString(), out var runId) && runId != Guid.Empty)
            return (FinancePlanningReferenceTypes.ReportRun, runId, new());

        var schedule = report?["schedule"] as JsonObject ?? report?["change"] as JsonObject;
        if (Guid.TryParse((schedule?["id"] ?? schedule?["scheduleId"] ?? metadata?["scheduleId"])?.ToString(), out var scheduleId))
            return (FinancePlanningReferenceTypes.ReportSchedule, scheduleId, new()
            {
                ["version"] = (schedule?["version"] ?? metadata?["scheduleVersion"])?.DeepClone()
            });

        if (attempt.ToolName == SupplierBillIntakeAgentTools.ListInbox &&
            Guid.TryParse(result?["mailbox"]?["connectionId"]?.ToString(), out var connectionId))
            return (FinancePlanningReferenceTypes.FinanceMailboxConnection, connectionId, new());

        if (attempt.ToolName is SupplierBillIntakeAgentTools.ReadInboxItem or SupplierBillIntakeAgentTools.ApplyBusinessReview or
                SupplierBillIntakeAgentTools.RequestFortnoxRegistration or SupplierBillIntakeAgentTools.LinkSourcePdf &&
            Guid.TryParse(result?["inboxItemId"]?.ToString(), out var inboxItem))
            return (FinancePlanningReferenceTypes.SupplierBillInbox, inboxItem, new()
            {
                ["expectedReviewHash"] = result?["reviewHash"]?.DeepClone(),
                ["approvalId"] = result?["fortnoxRegistration"]?["approvalId"]?.DeepClone(),
                ["attachmentSnapshotId"] = result?["sourcePdf"]?["attachmentSnapshotId"]?.DeepClone(),
                ["expectedSourceSha256"] = result?["sourcePdf"]?["sha256"]?.DeepClone()
            });

        if ((attempt.ToolName is FinanceCashOverviewAgentToolIds.ReadFollowUp or FinanceCashOverviewAgentToolIds.CreateFollowUp or
                FinanceCashOverviewAgentToolIds.UpdateFollowUp) &&
            Guid.TryParse(result?["taskId"]?.ToString(), out var task))
            return (FinancePlanningReferenceTypes.FinanceFollowUp, task, new());

        if (attempt.ToolName == FinanceCashOverviewAgentToolIds.ReviewFollowUp &&
            Guid.TryParse(result?["recordId"]?.ToString(), out var obligation))
            return ("finance_obligation_review", obligation, new()
            {
                ["recordType"] = result?["recordType"]?.DeepClone(),
                ["expectedReviewHash"] = result?["reviewHash"]?.DeepClone(),
                ["scenarioDate"] = result?["proposedDate"]?.DeepClone(),
                ["taskId"] = result?["taskId"]?.DeepClone()
            });

        if (attempt.ToolName == SupplierBillAccountingAgentToolIds.RequestPaymentProposal &&
            Guid.TryParse(attempt.RequestPayload.GetValueOrDefault("billId")?.ToString(), out var billId))
            return ("supplier_payment_review", billId, new());

        if (attempt.ToolName == SupplierBillIntakeAgentTools.ApplyFortnoxDraftAction &&
            Guid.TryParse(attempt.RequestPayload.GetValueOrDefault("billId")?.ToString(), out var providerBillId))
            return ("supplier_provider_action", providerBillId, new());

        return null;
    }

    private async Task<Reply?> RunFinanceWorkflowFollowUpAsync(Message question, Agent agent, AgentEffectiveAuthorityDto effective,
        SharedAgentChatTurn turn, SharedAgentChatRecordSet record, bool readOnly, CancellationToken ct)
    {
        var match = FinanceWorkflowReplyPattern.Match(question.Body);
        var action = match.Groups["action"].Value.ToLowerInvariant();
        var format = match.Groups["format"].Value.ToLowerInvariant();
        var id = record.RecordIds[0].ToString("D");
        var facts = record.FinanceWorkflow;
        var arguments = new JsonObject();
        var tracking = action is "track it" or "create the follow-up" or "följ upp den";
        var pause = action is "pause it" or "pausa den";
        var resume = action is "resume it" or "återuppta den";
        var businessReview = action is "approve it" or "reject it" or "godkänn den" or "avvisa den";
        var register = action is "register it in fortnox" or "registrera den i fortnox";
        var submitReview = action is "submit it for review" or "skicka den för granskning";
        var link = action is "link the pdf" or "link the source pdf" or "länka pdf-underlaget";
        var scan = action.StartsWith("scan ", StringComparison.Ordinal) || action == "skanna inkorgen";
        if (scan && record.RecordType != FinancePlanningReferenceTypes.FinanceMailboxConnection)
            return null;
        if ((businessReview || register || link) && record.RecordType != FinancePlanningReferenceTypes.SupplierBillInbox)
            return null;
        if (submitReview && record.RecordType != FinancePlanningReferenceTypes.PaymentBatch)
            return null;

        string? tool = null;
        if (scan)
        {
            tool = SupplierBillIntakeAgentTools.ScanMailbox;
            arguments["connectionId"] = id;
        }
        else if (record.RecordType == FinancePlanningReferenceTypes.ReportRun && !tracking && !pause && !resume)
        {
            tool = string.IsNullOrEmpty(format) ? ReportAgentToolIds.ReadRun : ReportAgentToolIds.ExportRun;
            arguments["runId"] = id;
            if (!string.IsNullOrEmpty(format))
                arguments["format"] = format == "excel" ? "xlsx" : format;
        }
        else if (record.RecordType == FinancePlanningReferenceTypes.ReportSchedule && !tracking && format.Length == 0)
        {
            tool = pause ? ReportAgentToolIds.PauseSchedule : resume ? ReportAgentToolIds.ResumeSchedule : ReportAgentToolIds.ReadSchedule;
            arguments["scheduleId"] = id;
            if (pause || resume)
            {
                if (facts?["version"] is not JsonValue version || !version.TryGetValue<int>(out _))
                    return new(null, turn.Text("Read the current report schedule before requesting a change.",
                        "Läs det aktuella rapportschemat innan du begär en ändring."));
                arguments["expectedVersion"] = version.DeepClone();
            }
        }
        else if (record.RecordType == "finance_obligation_review" && tracking &&
            facts?["expectedReviewHash"] is JsonValue && facts["recordType"] is JsonValue)
        {
            tool = FinanceCashOverviewAgentToolIds.CreateFollowUp;
            arguments["recordId"] = id;
            foreach (var key in new[] { "recordType", "expectedReviewHash", "scenarioDate" })
                if (facts[key] is { } fact) arguments[key] = fact.DeepClone();
        }
        else if (submitReview)
        {
            if (facts?["submission"] is not JsonObject submission)
                return new(null, turn.Text("Read the current payment batch before submitting it for review.",
                    "Läs den aktuella betalningsbatchen innan du skickar den för granskning."));
            tool = FinancePaymentsAgentTools.SubmitBatchReview;
            arguments = submission.DeepClone().AsObject();
        }
        else if (record.RecordType == "finance_issue_source" && !pause && !resume && format.Length == 0)
        {
            tool = tracking ? FinanceIssueAgentToolIds.Track : FinanceIssueAgentToolIds.Inspect;
            arguments["sourceId"] = id;
            foreach (var key in new[] { "kind", "currency", "expectedEvidenceHash" })
                if ((!key.Equals("expectedEvidenceHash", StringComparison.Ordinal) || tracking) && facts?[key] is { } fact)
                    arguments[key] = fact.DeepClone();
        }
        else if (link)
        {
            if (facts?["expectedReviewHash"] is not JsonValue reviewHash || facts["attachmentSnapshotId"] is not JsonValue attachmentId ||
                facts["expectedSourceSha256"] is not JsonValue sourceHash)
                return new(null, turn.Text("Read the current inbox item to verify its source PDF before linking it.",
                    "Läs den aktuella inkorgsposten för att verifiera PDF-underlaget innan du länkar det."));
            tool = SupplierBillIntakeAgentTools.LinkSourcePdf;
            arguments["inboxItemId"] = id;
            arguments["attachmentSnapshotId"] = attachmentId.DeepClone();
            arguments["expectedSourceSha256"] = sourceHash.DeepClone();
            arguments["expectedReviewHash"] = reviewHash.DeepClone();
        }
        else if (record.RecordType == FinancePlanningReferenceTypes.SupplierBillInbox && (businessReview || register))
        {
            var reason = match.Groups["reason"].Value.Trim();
            if (facts?["expectedReviewHash"] is not JsonValue reviewHash || reason.Length is 0 or > 1000)
                return new(null, turn.Text("Read the current inbox item and include the reason for the requested decision.",
                    "Läs den aktuella inkorgsposten och ange skälet för det begärda beslutet."));
            tool = register ? SupplierBillIntakeAgentTools.RequestFortnoxRegistration : SupplierBillIntakeAgentTools.ApplyBusinessReview;
            arguments["inboxItemId"] = id;
            arguments["expectedReviewHash"] = reviewHash.DeepClone();
            arguments["rationale"] = reason;
            if (businessReview)
                arguments["action"] = action is "reject it" or "avvisa den" ? SupplierBillIntakeAgentTools.Reject : SupplierBillIntakeAgentTools.Approve;
        }
        else if (!tracking && !pause && !resume && format.Length == 0)
        {
            (tool, var key) = record.RecordType switch
            {
                FinancePlanningReferenceTypes.SupplierBillInbox => (SupplierBillIntakeAgentTools.ReadInboxItem, "inboxItemId"),
                FinancePlanningReferenceTypes.FinanceFollowUp => (FinanceCashOverviewAgentToolIds.ReadFollowUp, "taskId"),
                FinancePlanningReferenceTypes.FinanceIssueFollowUp => (FinanceIssueAgentToolIds.Inspect, "taskId"),
                FinancePlanningReferenceTypes.PaymentBatch => (FinancePaymentsAgentTools.ReadBatch, "batchId"),
                FinancePlanningReferenceTypes.StatementImport => (FinanceTransactionsAgentToolIds.ReviewImportRows, "jobId"),
                FinancePlanningReferenceTypes.ReconciliationGroup => (FinanceAdvancedAccountingAgentToolIds.ReadReconciliation, "groupId"),
                FinancePlanningReferenceTypes.SupplierSubscription => (SupplierSubscriptionAgentToolIds.ReadAgreement, "subscriptionId"),
                FinancePlanningReferenceTypes.SupplierSubscriptionProposal => (SupplierSubscriptionAgentToolIds.ReadDiscovery, "proposalId"),
                FinancePlanningReferenceTypes.ManualJournalDraft => (FinanceAccountingDraftAgentToolIds.ReadPostingEvidence, "draftId"),
                FinancePlanningReferenceTypes.CloseInstance => (FinanceCloseComplianceAgentToolIds.AssembleEvidence, "closeInstanceId"),
                "supplier_payment_review" or "supplier_provider_action" => (SupplierBillAccountingAgentToolIds.ReadPostingState, "billId"),
                _ => (null, null)
            };
            if (key is not null) arguments[key] = id;
        }

        if (tool is null) return null;
        var candidate = DescribeCandidates(agent, effective).FirstOrDefault(candidate =>
            candidate.Name == tool && candidate.Scope == "finance" && (!readOnly || candidate.Action == ToolActionType.Read));
        if (candidate is null)
            return new(null, turn.Text("I don’t have access to that Finance workflow action.",
                "Jag saknar behörighet för den här ekonomiåtgärden."));

        var attempt = await FindAttemptAsync(question, ct) ??
            await ExecuteAsync(question, agent, effective, candidate, arguments, turn, Stage.Primary, ct);
        return new(attempt, attempt is not null && RenderFinanceWorkflow(attempt, turn.Swedish, statusOnly: true) is { } rendered
            ? rendered : await AnswerFromAttemptAsync(question, agent, turn, attempt, ct));
    }

    internal static string? RenderFinanceWorkflow(ToolExecutionAttempt attempt, bool swedish, bool statusOnly = false)
    {
        var tool = attempt.ToolName;
        var report = ReportAgentToolIds.ScheduleWrites.Contains(tool) ||
            tool is ReportAgentToolIds.ExportRun or ReportAgentToolIds.ReadSchedule or ReportAgentToolIds.ReadRun or ReportAgentToolIds.Generate;
        var followUp = FinanceCashOverviewAgentToolIds.FollowUpCommands.Contains(tool) ||
            tool is FinanceCashOverviewAgentToolIds.ReadFollowUp or FinanceCashOverviewAgentToolIds.ReviewFollowUp;
        var intake = tool is SupplierBillIntakeAgentTools.ScanMailbox or SupplierBillIntakeAgentTools.ApplyBusinessReview or
            SupplierBillIntakeAgentTools.RequestFortnoxRegistration or SupplierBillIntakeAgentTools.ApplyFortnoxDraftAction or
            SupplierBillIntakeAgentTools.LinkSourcePdf;
        if (IsAdditionalFinanceWorkflow(tool))
            return attempt.ActionType == ToolActionType.Execute || statusOnly
                ? RenderAdditionalFinanceWorkflow(attempt, null, swedish)
                : null;
        if (!report && !followUp && !intake)
            return null;
        string Text(string en, string sv) => swedish ? sv : en;
        if (attempt.Status == ToolExecutionStatus.AwaitingApproval && attempt.ApprovalRequestId is Guid approvalId)
        {
            var status = attempt.ResultPayload.ContainsKey(ActionApprovalTargetHandler.FinanceWorkflowQueuedKey)
                ? ActionApprovalTargetHandler.ApprovedQueuedFinanceWorkflowMessage(swedish)
                : Text("The proposed action is ready for approval.", "Den föreslagna åtgärden är klar för godkännande.");
            return $"{status}\n\n[{Text("Open approval", "Öppna godkännande")}](/approvals?companyId={attempt.CompanyId:D}&approvalId={approvalId:D})";
        }

        if (attempt.Status != ToolExecutionStatus.Executed)
            return null;

        var data = (attempt.ResultPayload.GetValueOrDefault("payload") as JsonObject)?["data"] as JsonObject;
        var result = data?[report ? "report" : "result"] as JsonObject;
        if (result is null)
            return null;
        var metadata = attempt.ResultPayload.GetValueOrDefault("metadata") as JsonObject;
        var payload = attempt.ResultPayload.GetValueOrDefault("payload") as JsonObject;
        var path = (result["path"] ?? result["href"] ?? result["url"] ?? metadata?["url"])?.ToString();
        var summary = (attempt.ResultPayload.GetValueOrDefault("userSafeSummary") ?? payload?["userSafeSummary"])?.ToString();
        if (!statusOnly && (tool == FinanceCashOverviewAgentToolIds.ReviewFollowUp ||
            tool == ReportAgentToolIds.ReadRun && metadata?["status"]?.ToString() == "completed"))
            return null;
        if (tool is ReportAgentToolIds.ReadRun or ReportAgentToolIds.Generate)
            summary = metadata?["status"]?.ToString() switch
            {
                "completed" => Text("The report run is complete.", "Rapportkörningen är klar."),
                "pending" or "queued" => Text("The report run is queued.", "Rapportkörningen är köad."),
                "running" => Text("The report is running.", "Rapporten körs."),
                "failed" or "blocked" => Text("The report could not complete. Open the saved run for details.",
                    "Rapporten kunde inte slutföras. Öppna den sparade körningen för mer information."),
                _ => summary
            };
        if (followUp && result["status"]?.ToString() == WorkTaskStatusValues.Completed)
            summary = Text("The Finance follow-up is complete.", "Ekonomiuppföljningen är slutförd.");
        if (string.IsNullOrWhiteSpace(summary)) return null;
        if (result["fortnoxRegistration"] is JsonObject registration &&
            registration["hasExecuted"]?.GetValue<bool>() != true &&
            Guid.TryParse(registration["approvalId"]?.ToString(), out var registrationApproval))
            summary += $"\n\n[{Text("Open Fortnox approval", "Öppna Fortnox-godkännande")}](/approvals?companyId={attempt.CompanyId:D}&approvalId={registrationApproval:D})";
        if (path is not null && path.Length <= 800 &&
            (path.StartsWith("/finance/", StringComparison.Ordinal) || path.StartsWith("/work?", StringComparison.Ordinal)) &&
            FinanceCashOverviewChatReply.IsCompanyLink(path, attempt.CompanyId))
            summary += $"\n\n[{Text("Open record", "Öppna posten")}]({path})";
        return summary;
    }

    internal static bool IsAdditionalFinanceWorkflow(string tool) =>
        SupplierSubscriptionAgentToolIds.Contains(tool) || FinancePaymentsAgentTools.Contains(tool) ||
        FinanceTransactionsAgentToolIds.Contains(tool) || FinanceIssueAgentToolIds.Contains(tool) ||
        tool is FinanceAccountingDraftAgentToolIds.ReadPostingEvidence or FinanceCloseComplianceAgentToolIds.AssembleEvidence;

    internal static string? RenderAdditionalFinanceWorkflow(ToolExecutionAttempt attempt, string? answer, bool swedish)
    {
        string Text(string en, string sv) => swedish ? sv : en;
        if (attempt.Status == ToolExecutionStatus.AwaitingApproval && attempt.ApprovalRequestId is Guid approvalId)
        {
            var status = attempt.ResultPayload.ContainsKey(ActionApprovalTargetHandler.FinanceWorkflowQueuedKey)
                ? ActionApprovalTargetHandler.ApprovedQueuedFinanceWorkflowMessage(swedish)
                : Text("The proposed action is ready for approval.", "Den föreslagna åtgärden är klar för godkännande.");
            return $"{status}\n\n[{Text("Open approval", "Öppna godkännande")}](/approvals?companyId={attempt.CompanyId:D}&approvalId={approvalId:D})";
        }
        if (attempt.Status is not (ToolExecutionStatus.Executed or ToolExecutionStatus.Failed or ToolExecutionStatus.ReconciliationRequired))
            return null;

        var payload = attempt.ResultPayload.GetValueOrDefault("payload") as JsonObject;
        var data = payload?["data"] as JsonObject;
        var result = data?["result"] as JsonObject ?? data?["transactions"] as JsonObject;
        var metadata = attempt.ResultPayload.GetValueOrDefault("metadata") as JsonObject ?? payload?["metadata"] as JsonObject;
        var path = (result?["path"] ?? result?["href"] ?? metadata?["url"] ??
            (result?["source"] as JsonObject)?["path"])?.ToString();
        var summary = answer ?? (payload?["userSafeSummary"] ?? attempt.ResultPayload.GetValueOrDefault("userSafeSummary"))?.ToString();
        if (string.IsNullOrWhiteSpace(summary)) return null;
        if (path is not null && path.Length <= 800 && FinanceCashOverviewChatReply.IsCompanyLink(path, attempt.CompanyId) &&
            !summary.Contains(path, StringComparison.Ordinal))
            summary += $"\n\n[{Text("Open record", "Öppna posten")}]({path})";
        if (FinancePaymentsAgentTools.Contains(attempt.ToolName) &&
            Guid.TryParse(result?["approvalId"]?.ToString(), out var nativeApprovalId))
            summary += $"\n\n[{Text("Open payment batch approval", "Öppna betalningsbatchens godkännande")}](/approvals?companyId={attempt.CompanyId:D}&approvalId={nativeApprovalId:D})";
        return summary;
    }
}
