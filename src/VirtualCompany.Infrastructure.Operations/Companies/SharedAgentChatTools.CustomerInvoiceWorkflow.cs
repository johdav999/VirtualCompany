using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using static VirtualCompany.Application.Finance.CustomerInvoiceWorkflowAgentTools;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed partial class SharedAgentChatTools
{
    private static readonly Regex CustomerInvoiceFollowUp = new(
        @"\A\s*(?<action>prepare it|submit it(?: for approval)?|post it to accounting|did it post|did it issue|did it send|was it delivered|send the reminder|apply the allocation|activate the schedule|pause the schedule|resume the schedule|end the schedule|förbered den|skicka den för godkännande|bokfördes den|levererades den|skicka påminnelsen|tillämpa betalningsfördelningen|aktivera schemat|pausa schemat|återuppta schemat|avsluta schemat)\s*[?!.]?\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static SharedAgentChatRecordSet? PreviousCustomerInvoice(IReadOnlyList<SharedAgentChatRecordSet> sets) =>
        sets.Where(set => set.IsFromPreviousQuestion && set.Scope == "finance").ToArray() is
            [{ RecordType: "invoice" or "customer_invoice_draft" or "customer_invoice_schedule", RecordIds.Length: 1 } record] ? record : null;

    internal static bool IsCustomerInvoiceWorkflowFollowUp(string body) => CustomerInvoiceFollowUp.IsMatch(body);

    internal static JsonObject? RetainCustomerInvoiceWorkflow(JsonObject result)
    {
        var draft = result["draft"] ?? result["submission"]?["draft"];
        var delivery = result["delivery"];
        var email = delivery?["emailDelivery"];
        var electronic = delivery?["electronicDeliveryId"];
        var reminder = result["reminder"];
        var schedule = result["schedule"] ?? result["submission"]?["schedule"];
        var allocation = result["expectedSourceHash"] is not null && result["paymentId"] is not null;
        return new JsonObject
        {
            ["version"] = draft?["version"]?.DeepClone(),
            ["resultHash"] = draft?["resultHash"]?.DeepClone(),
            ["deliveryId"] = delivery?["reminderDraftId"] is null ? (email?["id"] ?? electronic ?? delivery?["id"])?.DeepClone() : null,
            ["channel"] = email is not null ? "email" : electronic is not null || delivery?["providerKey"] is not null
                ? "peppol" : delivery?["id"] is not null && delivery?["reminderDraftId"] is null ? "email" : null,
            ["reminderDraftId"] = (reminder?["reminderDraftId"] ?? reminder?["id"] ?? delivery?["reminderDraftId"])?.DeepClone(),
            ["reminderVersion"] = reminder?["version"]?.DeepClone(),
            ["reminderSourceHash"] = reminder?["sourceHash"]?.DeepClone(),
            ["scheduleVersion"] = schedule?["version"]?.DeepClone(),
            ["allocationPaymentId"] = allocation ? result["paymentId"]?.DeepClone() : null,
            ["allocationAmount"] = allocation ? result["amount"]?.DeepClone() : null,
            ["allocationSourceHash"] = allocation ? result["expectedSourceHash"]?.DeepClone() : null,
            ["allocationId"] = result["allocation"]?["id"]?.DeepClone(),
            ["correctionId"] = result["correction"]?["id"]?.DeepClone()
        };
    }

    private async Task<Reply> RunCustomerInvoiceWorkflowFollowUpAsync(Message question, Agent agent,
        AgentEffectiveAuthorityDto effective, SharedAgentChatTurn turn,
        SharedAgentChatRecordSet record, bool readOnly, CancellationToken ct)
    {
        var action = CustomerInvoiceFollowUp.Match(question.Body).Groups["action"].Value.ToLowerInvariant();
        var id = record.RecordIds[0];
        var token = record.CustomerInvoiceWorkflow;
        var tool = record.RecordType switch
        {
            "customer_invoice_draft" => ReadDraft,
            "customer_invoice_schedule" => ReadSchedule,
            _ => ReadInvoice
        };
        var recordKey = tool switch { ReadDraft => "draftId", ReadSchedule => "scheduleId", _ => "invoiceId" };
        var arguments = new JsonObject { [recordKey] = id.ToString("D") };
        var scheduleAction = action switch
        {
            "activate the schedule" or "aktivera schemat" => "activate",
            "pause the schedule" or "pausa schemat" => "pause",
            "resume the schedule" or "återuppta schemat" => "resume",
            "end the schedule" or "avsluta schemat" => "end",
            "submit it" or "submit it for approval" or "skicka den för godkännande" when tool == ReadSchedule => "submit",
            _ => null
        };
        if (scheduleAction is not null)
        {
            if (readOnly || tool != ReadSchedule || token?["scheduleVersion"] is not JsonValue version ||
                !version.TryGetValue<long>(out var value) || value <= 0)
                return new(null, turn.Text("Open the current recurring billing schedule before requesting a change.",
                    "Öppna det aktuella faktureringsschemat innan du begär en ändring."));
            tool = ManageSchedule;
            arguments["action"] = scheduleAction;
            arguments["expectedVersion"] = value;
        }
        else if (action is "send the reminder" or "skicka påminnelsen")
        {
            if (readOnly || tool != ReadInvoice || token?["reminderDraftId"] is not JsonValue draft ||
                !Guid.TryParse(draft.ToString(), out var draftId) || token["reminderVersion"] is not JsonValue version ||
                !version.TryGetValue<long>(out var value) || value <= 0 || token["reminderSourceHash"] is not JsonValue sourceHash)
                return new(null, turn.Text("Open one current reminder before requesting delivery.",
                    "Öppna en aktuell betalningspåminnelse innan du begär leverans."));
            tool = SendReminder;
            arguments["reminderDraftId"] = draftId.ToString("D");
            arguments["expectedVersion"] = value;
            arguments["expectedSourceHash"] = sourceHash.DeepClone();
        }
        else if (action is "apply the allocation" or "tillämpa betalningsfördelningen")
        {
            if (readOnly || tool != ReadInvoice || token?["allocationPaymentId"] is not JsonValue payment ||
                !Guid.TryParse(payment.ToString(), out var paymentId) || token["allocationAmount"] is not JsonValue amount ||
                token["allocationSourceHash"] is not JsonValue sourceHash)
                return new(null, turn.Text("Open the current payment allocation proposal before requesting settlement.",
                    "Öppna det aktuella förslaget till betalningsfördelning innan du begär reglering."));
            tool = ApplyAllocation;
            arguments["paymentId"] = paymentId.ToString("D");
            arguments["amount"] = amount.DeepClone();
            arguments["expectedSourceHash"] = sourceHash.DeepClone();
        }
        else if (action is "submit it" or "submit it for approval" or "skicka den för godkännande")
        {
            if (readOnly || tool != ReadDraft || token?["version"] is not JsonValue version ||
                !version.TryGetValue<long>(out var value) || value <= 0 ||
                token["resultHash"] is not JsonValue hash || !hash.TryGetValue<string>(out var hashValue))
                return new(null, turn.Text("Open the current customer invoice draft before requesting accounting approval.",
                    "Öppna det aktuella kundfakturautkastet innan du begär bokföringsgodkännande."));
            tool = SubmitDraft;
            arguments["expectedVersion"] = value;
            arguments["expectedResultHash"] = hashValue;
        }
        else if (action is "did it send" or "was it delivered" or "levererades den")
        {
            if (tool == ReadInvoice && token?["reminderDraftId"] is JsonValue reminderId &&
                Guid.TryParse(reminderId.ToString(), out var retainedReminder))
            {
                tool = ReadReminder;
                arguments["reminderDraftId"] = retainedReminder.ToString("D");
            }
            else if (token?["deliveryId"] is not JsonValue deliveryId ||
                !Guid.TryParse(deliveryId.ToString(), out var retainedDelivery) ||
                token["channel"] is not JsonValue channel)
                return new(null, turn.Text("Open the invoice’s delivery history to check its current delivery.",
                    "Öppna fakturans leveranshistorik för att kontrollera aktuell leverans."));
            else
            {
                tool = ReadDelivery;
                arguments = new() { ["deliveryId"] = retainedDelivery.ToString("D"), ["channel"] = channel.DeepClone() };
            }
        }
        else if (tool == ReadInvoice && (action is "did it post" or "bokfördes den"))
        {
            if (token?["allocationId"] is JsonValue allocationId &&
                Guid.TryParse(allocationId.ToString(), out var retainedAllocation))
            {
                tool = ReadAllocation;
                arguments = new() { ["allocationId"] = retainedAllocation.ToString("D") };
            }
            else if (token?["correctionId"] is JsonValue correctionId &&
                     Guid.TryParse(correctionId.ToString(), out var retainedCorrection))
            {
                tool = ReadCorrection;
                arguments = new() { ["correctionId"] = retainedCorrection.ToString("D") };
            }
        }
        var candidate = DescribeCandidates(agent, effective).FirstOrDefault(candidate => candidate.Name == tool && candidate.Scope == "finance");
        if (candidate is null)
            return new(null, turn.Text("I don’t have access to that customer invoice action.",
                "Jag saknar behörighet för den kundfakturaåtgärden."));
        var attempt = await FindAttemptAsync(question, ct) ??
            await ExecuteAsync(question, agent, effective, candidate, arguments, turn, Stage.Primary, ct);
        return new(attempt, attempt is null ? null : RenderCustomerInvoiceWorkflow(attempt, turn.Swedish));
    }

    internal static string? RenderCustomerInvoiceWorkflow(ToolExecutionAttempt attempt, bool swedish)
    {
        if (!CustomerInvoiceWorkflowAgentTools.Contains(attempt.ToolName)) return null;
        string Text(string en, string sv) => swedish ? sv : en;
        if (attempt.Status == ToolExecutionStatus.AwaitingApproval && attempt.ApprovalRequestId is Guid approvalId)
            return $"{(attempt.ResultPayload.ContainsKey(ActionApprovalTargetHandler.FinanceWorkflowQueuedKey)
                ? ActionApprovalTargetHandler.ApprovedQueuedFinanceWorkflowMessage(swedish)
                : Text("The customer invoice action is waiting for review.", "Kundfakturaåtgärden väntar på granskning."))}\n\n" +
                $"[{Text("Open approval", "Öppna godkännande")}](/approvals?companyId={attempt.CompanyId:D}&approvalId={approvalId:D})";
        if (attempt.Status != ToolExecutionStatus.Executed) return null;
        var result = (attempt.ResultPayload.GetValueOrDefault("payload") as JsonObject)?["data"]?["result"] as JsonObject;
        if (result is null) return null;
        var draft = result["draft"] ?? result["submission"]?["draft"];
        var invoice = result["invoice"];
        var delivery = result["delivery"];
        var issue = result["issue"];
        var status = draft?["status"] ?? invoice?["postingStatus"] ?? result["artifact"]?["status"] ?? delivery?["status"];
        var message = RenderCustomerReceivablesWorkflow(attempt.ToolName, result, swedish) ?? attempt.ToolName switch
        {
            SubmitDraft => Text("The customer invoice draft entered the accounting approval workflow.",
                "Kundfakturautkastet har gått vidare till bokföringsgodkännande."),
            IssueDraft when issue is not null => Text($"Invoice {issue["documentNumber"]} was issued.",
                $"Faktura {issue["documentNumber"]} har utfärdats."),
            PrepareReminder => Text("The customer reminder was saved for review.", "Kundpåminnelsen sparades för granskning."),
            ProposeAllocation => Text("A payment allocation candidate is ready for review.", "Ett förslag till betalningsfördelning är klart för granskning."),
            ReviewCorrection => Text("The current correction policy was checked. Review its decision on the invoice.",
                "Den aktuella policyn för korrigering har kontrollerats. Granska beslutet på fakturan."),
            RequestCorrection => Text("The customer invoice correction is ready for review.", "Kundfakturakorrigeringen är klar för granskning."),
            _ when status is not null => Text($"Status {status}.", $"Status {status}."),
            _ => Text("Open the customer invoice workflow to review the current result.",
                "Öppna kundfakturaflödet för att granska det aktuella resultatet.")
        };
        if (SharedAgentChatTurn.ReadText(result["path"]) is { } path &&
            (path.StartsWith("/finance/", StringComparison.Ordinal) || path.StartsWith("/approvals?", StringComparison.Ordinal)))
            message += $"\n\n[{Text("Open finance record", "Öppna ekonomipost")}]({path})";
        return message;
    }
}
