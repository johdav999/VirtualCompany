using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using static VirtualCompany.Infrastructure.Companies.SharedAgentChatTurn;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed partial class SharedAgentChatTools
{
    private static readonly JsonObject SupplierBillPostingPlanSchema = JsonNode.Parse("""
        {
          "type":"object","additionalProperties":false,
          "description":"Request posting of a supplier bill to accounting. The server verifies the bill and approval. For a named bill, copy its exact reference from the current user message. For a follow-up referring to an earlier single supplier bill, return its recordSetId and empty arguments.",
          "properties":{
            "billReference":{"type":"string","minLength":1,"maxLength":64,"x-chat-record-type":"bill",
              "description":"Exact supplier bill or invoice reference from the current user message. Omit for a bound follow-up."}
          }
        }
        """)!.AsObject();

    private static readonly Regex SupplierBillPostingFollowUp = new(
        """
        \A\s*(?:
            (?:please\s+)?post\s+(?:it|(?:this|the)\s+(?:supplier\s+)?(?:bill|invoice))
                \s+(?:to|in)\s+(?:accounting|(?:the\s+)?(?:internal\s+)?ledger)
          | (?:please\s+)?(?:bookkeep\s+it|post\s+(?:this|the)\s+supplier\s+(?:bill|invoice))
          | (?:please\s+)?approve\s+and\s+post\s+it
          | (?:godkänn\s+och\s+)?bokför\s+(?:den|denna\s+(?:leverantörs)?faktura|(?:leverantörs)?fakturan)
        )\s*[.!]?\s*\z
        """,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace | RegexOptions.NonBacktracking);

    internal static bool IsSupplierBillPostingFollowUp(string body) => SupplierBillPostingFollowUp.IsMatch(body);

    private static readonly Regex SupplierBillPreparationFollowUp = new(
        """\A\s*(?:(?:please\s+)?prepare\s+(?:it|(?:this|the)\s+(?:(?:supplier\s+)?bill|accounting\s+entry))(?:\s+for\s+(?:accounting|posting))?|förbered\s+(?:den|fakturan|bokföringsunderlaget)(?:\s+för\s+bokföring)?)\s*[.!]?\s*\z""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex SupplierBillSubmissionFollowUp = new(
        """\A\s*(?:(?:please\s+)?submit\s+(?:it(?:\s+for\s+(?:accounting\s+)?approval)?|(?:(?:the\s+)?(?:bill|entry)\s+)?for\s+accounting\s+approval)|(?:please\s+)?request\s+accounting\s+approval|skicka\s+(?:(?:den|underlaget)\s+)?för\s+bokföringsgodkännande)\s*[.!]?\s*\z""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex SupplierBillPostingStatusFollowUp = new(
        """\A\s*(?:(?:did\s+it\s+post|was\s+it\s+posted|is\s+it\s+posted|has\s+it\s+been\s+posted|is\s+it\s+paid|was\s+it\s+paid|är\s+den\s+(?:bokförd|betald)|har\s+den\s+bokförts))\s*[?.!]?\s*\z""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex SupplierBillPaymentProposalFollowUp = new(
        """\A\s*(?:(?:please\s+)?(?:request|prepare|create)\s+(?:(?:a|the)\s+)?payment\s+proposal(?:\s+for\s+(?:it|(?:this|the)\s+bill))?|(?:begär|förbered|skapa)\s+(?:ett\s+)?betalningsförslag(?:\s+för\s+(?:den|fakturan))?)\s*[.!]?\s*\z""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool IsSupplierBillPreparationFollowUp(string body) => SupplierBillPreparationFollowUp.IsMatch(body);
    internal static bool IsSupplierBillSubmissionFollowUp(string body) => SupplierBillSubmissionFollowUp.IsMatch(body);
    internal static bool IsSupplierBillPostingStatusFollowUp(string body) => SupplierBillPostingStatusFollowUp.IsMatch(body);
    internal static bool IsSupplierBillPaymentProposalFollowUp(string body) => SupplierBillPaymentProposalFollowUp.IsMatch(body);

    private async Task<Reply> RunSupplierBillAccountingFollowUpAsync(Message question, Agent agent,
        AgentEffectiveAuthorityDto effective, SharedAgentChatTurn turn,
        IReadOnlyList<SharedAgentChatRecordSet> recordSets, bool readOnly, CancellationToken ct)
    {
        if (PreviousSupplierBill(recordSets) is not { RecordIds: [var billId] } bill)
            return new(null, turn.Text("Which supplier bill should I use? Ask for its status by invoice number first.",
                "Vilken leverantörsfaktura ska jag använda? Fråga först efter status med fakturanumret."));

        var submit = IsSupplierBillSubmissionFollowUp(question.Body);
        var prepare = IsSupplierBillPreparationFollowUp(question.Body);
        var proposePayment = IsSupplierBillPaymentProposalFollowUp(question.Body);
        var toolName = proposePayment ? SupplierBillAccountingAgentToolIds.RequestPaymentProposal :
            submit ? SupplierBillAccountingAgentToolIds.SubmitAccounting : prepare
                ? SupplierBillAccountingAgentToolIds.PrepareAccounting : SupplierBillAccountingAgentToolIds.ReadPostingState;
        var action = submit || proposePayment ? ToolActionType.Execute : prepare ? ToolActionType.Recommend : ToolActionType.Read;
        var candidates = DescribeCandidates(agent, effective);
        var tool = candidates.FirstOrDefault(candidate =>
            candidate.Name == toolName && candidate.Action == action && candidate.Scope == "finance");
        if (tool is null || (action == ToolActionType.Execute && readOnly))
            return new(null, turn.Text("I don’t have permission to take that accounting step for this bill.",
                "Jag saknar behörighet att utföra det bokföringssteget för den här fakturan."));

        JsonObject arguments = new() { ["billId"] = billId.ToString("D") };
        if (submit)
        {
            var prepared = bill.SupplierBillPreparation;
            if (prepared is null || !Guid.TryParse(ReadText(prepared["billId"]), out var preparedBillId) || preparedBillId != billId)
                return new(null, turn.Text("Prepare the accounting entry first so I can submit the exact preview you reviewed.",
                    "Förbered bokföringsunderlaget först så att jag kan skicka exakt den förhandsgranskade versionen."));
            arguments = prepared.DeepClone().AsObject();
        }
        if (proposePayment)
        {
            var reviewedPayment = bill.SupplierBillPaymentProposal;
            if (reviewedPayment is null)
            {
                var read = candidates.FirstOrDefault(candidate => candidate is
                    { Name: SupplierBillAccountingAgentToolIds.ReadPostingState, Action: ToolActionType.Read, Scope: "finance" });
                if (read is null)
                    return new(null, turn.Text("I don’t have permission to verify the bill’s payment evidence.",
                        "Jag saknar behörighet att verifiera fakturans betalningsunderlag."));
                var evidence = await FindAttemptAsync(question, ct, Stage.SupplierBillPostingEvidence) ??
                    await ExecuteAsync(question, agent, effective, read, arguments, turn, Stage.SupplierBillPostingEvidence, ct);
                var paymentState = ReadSupplierBillToolData(evidence)?["result"] as JsonObject;
                reviewedPayment = paymentState?["paymentProposalReadiness"]?["submission"] as JsonObject;
                if (reviewedPayment is null)
                    return new(evidence, paymentState is not null ? RenderSupplierBillPostingState(question.CompanyId, billId, paymentState, turn.Swedish, includePayment: true)
                        : turn.Text("I couldn’t verify the bill’s payment evidence.", "Jag kunde inte verifiera fakturans betalningsunderlag."));
            }
            if (!Guid.TryParse(ReadText(reviewedPayment["billId"]), out var reviewedBillId) || reviewedBillId != billId)
                return new(null, turn.Text("Review the bill’s current payment details first.", "Granska fakturans aktuella betalningsuppgifter först."));
            arguments = reviewedPayment.DeepClone().AsObject();
        }

        var attempt = await FindAttemptAsync(question, ct) ??
            await ExecuteAsync(question, agent, effective, tool, arguments, turn, Stage.Primary, ct);
        if (attempt is null)
            return new(null, turn.Text("I couldn’t complete that step. Open the bill to see its current accounting state.",
                "Jag kunde inte slutföra steget. Öppna fakturan för att se aktuell bokföringsstatus."));
        if (submit)
            return new(attempt, RenderSupplierBillAccountingSubmission(attempt, turn.Swedish));
        if (proposePayment)
            return new(attempt, RenderSupplierBillPaymentProposal(attempt, turn.Swedish));
        if (prepare)
            return new(attempt, RenderSupplierBillPreparation(attempt, turn.Swedish));
        return new(attempt, ReadSupplierBillToolData(attempt)?["result"] is JsonObject state
            ? RenderSupplierBillPostingState(question.CompanyId, billId, state, turn.Swedish, includePayment: true)
            : turn.Text("I couldn’t verify the accounting state of that bill.", "Jag kunde inte verifiera fakturans bokföringsstatus."));
    }

    internal static SharedAgentChatRecordSet? PreviousSupplierBill(IReadOnlyList<SharedAgentChatRecordSet> recordSets) =>
        recordSets.Where(set => set.IsFromPreviousQuestion && set.Scope == "finance").ToArray() is
            [{ RecordType: "bill", RecordIds.Length: 1 } bill] ? bill : null;

    private async Task<Reply> RunSupplierBillPostingFollowUpAsync(Message question, Agent agent,
        AgentEffectiveAuthorityDto effective, SharedAgentChatTurn turn,
        IReadOnlyList<SharedAgentChatRecordSet> recordSets, bool readOnly, CancellationToken ct)
    {
        if (PreviousSupplierBill(recordSets) is not { RecordIds: [var billId] })
            return AskForSupplierBillReference(turn);

        return await RunSupplierBillPostingAsync(question, agent, effective, turn, billId, readOnly, ct);
    }

    private async Task<Reply> RunSupplierBillPostingPlanAsync(Message question, Agent agent,
        AgentEffectiveAuthorityDto effective, SharedAgentChatTurn turn,
        IReadOnlyList<SharedAgentChatRecordSet> recordSets, JsonObject arguments, string? binding,
        string? clarification, CancellationToken ct)
    {
        if (clarification is { Length: > 0 and <= 500 })
            return new(null, clarification);
        if (!ToolJsonSchemaValidator.Validate(arguments, SupplierBillPostingPlanSchema, out _))
            return AskForSupplierBillReference(turn);

        if (arguments.TryGetPropertyValue("billReference", out var referenceNode))
        {
            var reference = ReadText(referenceNode)?.Trim();
            if (reference is not { Length: > 0 and <= 64 } ||
                !IsExactReferenceInMessage(question.Body, reference))
                return AskForSupplierBillReference(turn);

            var lookup = DescribeCandidates(agent, effective).FirstOrDefault(candidate =>
                candidate is { Scope: "finance", Name: "resolve_finance_agent_query", Action: ToolActionType.Read });
            if (lookup is null)
                return new(null, turn.Text("I don’t have permission to look up supplier bill references.",
                    "Jag saknar behörighet att söka efter leverantörsfakturor med fakturareferens."));

            var lookupArguments = new JsonObject
            {
                ["queryText"] = FinanceAgentQueryIntents.GetInvoiceStatus,
                ["invoiceNumber"] = reference
            };
            var attempt = await FindAttemptAsync(question, ct, Stage.SupplierBillReference) ??
                await ExecuteAsync(question, agent, effective, lookup, lookupArguments, turn, Stage.SupplierBillReference, ct);
            if (attempt?.Status != ToolExecutionStatus.Executed ||
                !string.Equals(ReadText(attempt.RequestPayload.GetValueOrDefault("invoiceNumber")), reference, StringComparison.OrdinalIgnoreCase) ||
                ReadSupplierBillToolData(attempt)?["result"] is not JsonObject result)
                return new(null, turn.Text("I couldn’t verify the bill reference in this company.",
                    "Jag kunde inte verifiera fakturareferensen i det här företaget."));

            if (result["items"] is not JsonArray { Count: 1 } items)
                return new(null, ReadText(result["summary"]) ?? AskForSupplierBillReference(turn).Text);
            if (ReadText(items[0]?["recordType"]) != "bill" ||
                !Guid.TryParse(ReadText(items[0]?["recordId"]), out var billId) || billId == Guid.Empty)
                return new(null, turn.Text("That reference needs to identify a supplier bill in this company. Which supplier bill should I post?",
                    "Referensen behöver identifiera en leverantörsfaktura i det här företaget. Vilken leverantörsfaktura ska jag bokföra?"));

            return await RunSupplierBillPostingAsync(question, agent, effective, turn, billId, readOnly: false, ct);
        }

        var set = Guid.TryParse(binding, out var setId)
            ? recordSets.FirstOrDefault(item => item.Id == setId)
            : null;
        return set is { Scope: "finance", RecordType: "bill", RecordIds: [var contextualBillId] }
            ? await RunSupplierBillPostingAsync(question, agent, effective, turn, contextualBillId, readOnly: false, ct)
            : AskForSupplierBillReference(turn);
    }

    private static bool IsExactReferenceInMessage(string message, string reference) =>
        Regex.IsMatch(message, $@"(?<![\p{{L}}\p{{N}}_/\-])(?<![\p{{L}}\p{{N}}]\.){Regex.Escape(reference)}(?![\p{{L}}\p{{N}}_/\-]|\.[\p{{L}}\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static Reply AskForSupplierBillReference(SharedAgentChatTurn turn) =>
        new(null, turn.Text("Which supplier bill should I post? Include its exact bill reference.",
            "Vilken leverantörsfaktura ska jag bokföra? Ange dess exakta fakturareferens."));

    private async Task<Reply> RunSupplierBillPostingAsync(Message question, Agent agent,
        AgentEffectiveAuthorityDto effective, SharedAgentChatTurn turn, Guid billId, bool readOnly, CancellationToken ct)
    {
        var candidates = DescribeCandidates(agent, effective);
        var read = candidates.FirstOrDefault(tool => tool is
            { Name: SupplierBillAccountingAgentToolIds.ReadPostingState, Action: ToolActionType.Read, Scope: "finance" });
        if (read is null)
            return new(null, turn.Text("I don’t have permission to check this supplier bill’s accounting.",
                "Jag saknar behörighet att kontrollera leverantörsfakturans bokföring."));

        var arguments = new JsonObject { ["billId"] = billId.ToString("D") };
        var evidence = await FindAttemptAsync(question, ct, Stage.SupplierBillPostingEvidence) ??
            await ExecuteAsync(question, agent, effective, read, arguments, turn, Stage.SupplierBillPostingEvidence, ct);
        var state = ReadSupplierBillToolData(evidence)?["result"] as JsonObject;
        if (evidence?.Status != ToolExecutionStatus.Executed || state is null ||
            !Guid.TryParse(ReadText(evidence.RequestPayload.GetValueOrDefault("billId")), out var verifiedBillId) || verifiedBillId != billId)
            return new(evidence, turn.Text("I couldn’t read the accounting details for that supplier bill.",
                "Jag kunde inte läsa bokföringsuppgifterna för den leverantörsfakturan."));

        var post = candidates.FirstOrDefault(tool => tool is
            { Name: SupplierBillAccountingAgentToolIds.PostApproved, Action: ToolActionType.Execute, Scope: "finance" });
        if (readOnly || post is null || state["canPost"]?.GetValue<bool>() != true ||
            state["version"] is not JsonValue publishedVersion || !publishedVersion.TryGetValue<long>(out var version) || version <= 0)
            return new(evidence, RenderSupplierBillPostingState(question.CompanyId, billId, state, turn.Swedish));

        arguments["expectedVersion"] = version;
        var attempt = await FindAttemptAsync(question, ct) ??
            await ExecuteAsync(question, agent, effective, post, arguments, turn, Stage.Primary, ct);
        return new(attempt ?? evidence, attempt is null
            ? RenderSupplierBillPostingState(question.CompanyId, billId, state, turn.Swedish) : null);
    }

    private static JsonObject? ReadSupplierBillToolData(ToolExecutionAttempt? attempt) =>
        attempt?.ResultPayload.GetValueOrDefault("payload") is JsonObject payload &&
        payload["data"] is JsonObject data ? data : null;

    private static string RenderSupplierBillPostingState(Guid companyId, Guid billId, JsonObject state, bool swedish, bool includePayment = false)
    {
        string Text(string en, string sv) => swedish ? sv : en;
        var message = ReadText(state["status"]) switch
        {
            SupplierBillAccountingStatuses.Posted => PostedSupplierBillMessage(ReadText(state["voucherNumber"]), swedish),
            SupplierBillAccountingStatuses.Reversed => Text("This supplier bill’s posting was reversed.",
                "Bokföringen för den här leverantörsfakturan har återförts."),
            SupplierBillAccountingStatuses.ReadyToPost => Text("The accounting entry is approved and ready for an authorized user to post.",
                "Bokföringsunderlaget är godkänt och kan bokföras av en behörig användare."),
            SupplierBillAccountingStatuses.AwaitingApproval when ReadText(state["approvalStatus"]) == "pending" =>
                Text("The bill’s business review is complete. The prepared accounting entry is waiting for approval before posting.",
                    "Fakturans verksamhetsgranskning är klar. Det förberedda bokföringsunderlaget väntar på godkännande innan det kan bokföras."),
            _ when state["canSubmit"]?.GetValue<bool>() == true => Text(
                "The bill’s business review is complete. The next step is to prepare the accounting entry. Verify the source document, choose the account and tax treatment, then preview the entry and submit it for accounting approval.",
                "Fakturans verksamhetsgranskning är klar. Nästa steg är att förbereda bokföringsunderlaget. Kontrollera källdokumentet, välj konto och momsbehandling, förhandsgranska underlaget och skicka det för godkännande."),
            _ => Text("Open the supplier bill to review or complete its accounting approval before posting.",
                "Öppna leverantörsfakturan för att granska eller slutföra bokföringsgodkännandet innan bokföring.")
        };
        if (includePayment)
        {
            var payment = ReadText(state["settlementStatus"]) switch
            {
                "paid" => Text("Payment is recorded as paid.", "Betalningen är registrerad som betald."),
                "partially_paid" => Text("Payment is recorded as partially paid.", "Betalningen är registrerad som delbetald."),
                "unpaid" => Text("The bill is recorded as unpaid.", "Fakturan är registrerad som obetald."),
                _ => null
            };
            if (payment is not null)
                message += $"\n\n{payment}";
            if (ReadText(state["paymentProposalStatus"]) == SupplierInvoicePaymentProposalStatuses.AwaitingApproval)
                message += " " + Text("The payment proposal is awaiting its own approval.", "Betalningsförslaget väntar på ett eget godkännande.");
            if (state["linkedTransactions"] is JsonArray { Count: > 0 })
                message += " " + Text("See the linked transactions on the bill to review the settlement evidence.",
                    "Se de länkade transaktionerna på fakturan för att granska betalningsunderlaget.");
            if (state["paymentProposalReadiness"] is JsonObject proposal)
            {
                if (ReadText(proposal["explanation"]) is { Length: > 0 } explanation)
                    message += $"\n\n{explanation}";
                if (Guid.TryParse(ReadText(proposal["approvalId"]), out var paymentApprovalId))
                    message += $"\n\n[{Text("Open payment approval", "Öppna betalningsgodkännandet")}](/approvals?companyId={companyId:D}&approvalId={paymentApprovalId:D})";
                if (proposal["reconciliation"] is JsonArray reconciliation)
                {
                    var match = reconciliation.OfType<JsonObject>().FirstOrDefault();
                    var reconciliationText = ReadText(match?["status"]) switch
                    {
                        AdvancedReconciliationGroupStatuses.Accepted => Text("An accepted bank reconciliation is linked to this bill.", "En godkänd bankavstämning är länkad till fakturan."),
                        AdvancedReconciliationGroupStatuses.Proposed => Text("A bank reconciliation proposal is waiting for review.", "Ett förslag till bankavstämning väntar på granskning."),
                        AdvancedReconciliationGroupStatuses.Reversed => Text("The latest linked bank reconciliation was reversed.", "Den senaste länkade bankavstämningen har återförts."),
                        _ => Text("Review the bank reconciliation workspace for settlement evidence.", "Granska bankavstämningen för betalningsunderlag.")
                    };
                    var bankId = Guid.TryParse(ReadText(match?["bankTransactionId"]), out var parsed) ? $"/{parsed:D}" : string.Empty;
                    message += $"\n\n{reconciliationText} [{Text("Open bank reconciliation", "Öppna bankavstämning")}](/finance/accounting/reconciliation{bankId}?companyId={companyId:D})";
                }
            }
        }
        if (ReadText(state["approvalStatus"]) == "pending" && Guid.TryParse(ReadText(state["approvalId"]), out var approvalId))
            return $"{message}\n\n[{Text("Open accounting approval", "Öppna bokföringsgodkännande")}](/approvals?companyId={companyId:D}&approvalId={approvalId:D})";
        return $"{message}\n\n{SupplierBillAccountingLink(companyId, billId, swedish)}";
    }

    internal static string RenderSupplierBillPreparation(ToolExecutionAttempt attempt, bool swedish)
    {
        string Text(string en, string sv) => swedish ? sv : en;
        var result = ReadSupplierBillToolData(attempt)?["result"] as JsonObject;
        var message = ReadText(result?["status"]) switch
        {
            SupplierBillAccountingStatuses.Posted => PostedSupplierBillMessage(ReadText(result?["voucherNumber"]), swedish),
            _ when result?["isReady"]?.GetValue<bool>() == true => Text(
                "I prepared the accounting preview. Review the proposed entry, then ask me to submit it for accounting approval.",
                "Jag har förberett förhandsgranskningen. Granska bokföringsförslaget och be mig sedan skicka underlaget för godkännande."),
            _ => Text("The accounting entry needs attention before it can be submitted.",
                "Bokföringsunderlaget behöver åtgärdas innan det kan skickas för godkännande.")
        };
        if (ReadText(result?["status"]) != SupplierBillAccountingStatuses.Posted &&
            ReadText(result?["costAccountCode"]) is { } accountCode &&
            ReadText(result?["costAccountEvidence"]) is { } accountEvidence)
        {
            var account = $"{accountCode} {ReadText(result["costAccountName"])}".TrimEnd();
            message += $"\n\n{Text("Proposed account", "Föreslaget konto")} **{account}** · {accountEvidence}";
        }
        if (result?["isReady"]?.GetValue<bool>() == true && result["journalLines"] is JsonArray entries)
        {
            var lines = entries.OfType<JsonObject>().Select(entry =>
                $"- {ReadText(entry["accountCode"])} {ReadText(entry["accountName"])} · " +
                $"{Text("Debit", "Debet")} {entry["debitAmount"]} · {Text("Credit", "Kredit")} {entry["creditAmount"]} {ReadText(entry["currency"])}");
            message += "\n\n" + string.Join("\n", lines);
        }
        else if (result?["issues"] is JsonArray issues)
        {
            var explanations = issues.OfType<JsonObject>().Select(issue => ReadText(issue["explanation"]))
                .OfType<string>().Take(5).ToArray();
            if (explanations.Length > 0)
                message += "\n\n- " + string.Join("\n- ", explanations);
        }
        return AppendSupplierBillAccountingLink(attempt, message, swedish);
    }

    internal static string RenderSupplierBillAccountingSubmission(ToolExecutionAttempt attempt, bool swedish)
    {
        string Text(string en, string sv) => swedish ? sv : en;
        var result = ReadSupplierBillToolData(attempt)?["result"] as JsonObject;
        if (attempt.Status == ToolExecutionStatus.Executed &&
            Guid.TryParse(ReadText(result?["approvalId"]), out var approvalId))
        {
            var message = ReadText(result?["approvalStatus"]) == "approved"
                ? Text("The accounting entry already has an approval for these details.", "Bokföringsunderlaget har redan ett godkännande för de här uppgifterna.")
                : result?["reusedApproval"]?.GetValue<bool>() == true
                    ? Text("The accounting entry already has a review request for these details.", "Bokföringsunderlaget har redan en granskningsbegäran för de här uppgifterna.")
                    : Text("I submitted the accounting entry for approval.", "Jag har skickat bokföringsunderlaget för godkännande.");
            return $"{message}\n\n[{Text("Open accounting approval", "Öppna bokföringsgodkännande")}](/approvals?companyId={attempt.CompanyId:D}&approvalId={approvalId:D})";
        }
        if (attempt.Status == ToolExecutionStatus.AwaitingApproval)
            return Text("The request to submit the accounting entry is awaiting authorization.",
                "Begäran om att skicka bokföringsunderlaget väntar på godkännande.");
        return AppendSupplierBillAccountingLink(attempt, Text("The accounting entry was not submitted. Check the bill and prepare a current preview.",
            "Bokföringsunderlaget skickades inte. Kontrollera fakturan och förbered en aktuell förhandsgranskning."), swedish);
    }

    internal static string RenderSupplierBillPaymentProposal(ToolExecutionAttempt attempt, bool swedish)
    {
        string Text(string en, string sv) => swedish ? sv : en;
        var result = ReadSupplierBillToolData(attempt)?["result"] as JsonObject;
        if (attempt.Status == ToolExecutionStatus.Executed && Guid.TryParse(ReadText(result?["approvalId"]), out var approvalId))
        {
            var status = ReadText(result?["status"]);
            var message = status == SupplierInvoicePaymentProposalStatuses.AwaitingApproval
                ? Text("The payment proposal is ready for human review.", "Betalningsförslaget är klart för granskning.")
                : Text("I found the existing payment proposal for this request. Open its review for the current status.",
                    "Jag hittade det befintliga betalningsförslaget för begäran. Öppna granskningen för att se aktuell status.");
            return $"{message}\n\n" +
                $"[{Text("Open payment approval", "Öppna betalningsgodkännandet")}](/approvals?companyId={attempt.CompanyId:D}&approvalId={approvalId:D})";
        }
        if (attempt.Status == ToolExecutionStatus.AwaitingApproval)
            return Text("The request to prepare a payment proposal is awaiting authorization.",
                "Begäran om att förbereda ett betalningsförslag väntar på godkännande.");
        return AppendSupplierBillAccountingLink(attempt, Text("Open the bill to review the current payment proposal and settlement evidence.",
            "Öppna fakturan för att granska aktuellt betalningsförslag och betalningsunderlag."), swedish);
    }

    private static string AppendSupplierBillAccountingLink(ToolExecutionAttempt attempt, string message, bool swedish) =>
        Guid.TryParse(ReadText(attempt.RequestPayload.GetValueOrDefault("billId")), out var billId)
            ? $"{message}\n\n{SupplierBillAccountingLink(attempt.CompanyId, billId, swedish)}" : message;

    internal static string RenderSupplierBillPosting(ToolExecutionAttempt attempt, bool swedish)
    {
        string Text(string en, string sv) => swedish ? sv : en;
        var posting = ReadSupplierBillToolData(attempt)?["posting"] as JsonObject;
        if (ReadText(attempt.ResultPayload.GetValueOrDefault("errorCode")) == SupplierBillAccountingReasonCodes.ApprovalRequired)
            return AppendSupplierBillAccountingLink(attempt, CompanyAgentToolExecutionService.SupplierBillPostingBlockedMessage(swedish), swedish);

        var message = attempt.Status switch
        {
            ToolExecutionStatus.Executed when posting is not null => PostedSupplierBillMessage(ReadText(posting["voucherNumber"]), swedish),
            ToolExecutionStatus.AwaitingApproval when attempt.ResultPayload.ContainsKey(ActionApprovalTargetHandler.SupplierBillPostingQueuedKey) =>
                Text("Posting was approved and is queued.", "Bokföringen är godkänd och ligger i kö."),
            ToolExecutionStatus.AwaitingApproval => Text("The supplier bill is ready. Posting the current accounting entry is awaiting approval.",
                "Leverantörsfakturan är klar. Bokföringen av det aktuella underlaget väntar på godkännande."),
            ToolExecutionStatus.Rejected => Text("The posting request was rejected.", "Bokföringsbegäran avslogs."),
            ToolExecutionStatus.Denied => Text("Posting is blocked by accounting permissions or policy.",
                "Bokföringen blockerades av behörighet eller policy."),
            _ => Text("Posting was not confirmed. Open the bill to check the current accounting entry and approval.",
                "Bokföringen kunde inte bekräftas. Öppna fakturan för att kontrollera aktuellt underlag och godkännande.")
        };
        if (attempt.Status is ToolExecutionStatus.AwaitingApproval or ToolExecutionStatus.Denied ||
            !Guid.TryParse(ReadText(attempt.RequestPayload.GetValueOrDefault("billId")), out var billId))
            return message;
        return $"{message}\n\n{SupplierBillAccountingLink(attempt.CompanyId, billId, swedish)}";
    }

    private static string PostedSupplierBillMessage(string? voucher, bool swedish) =>
        swedish ? $"Leverantörsfakturan är bokförd.{(string.IsNullOrWhiteSpace(voucher) ? "" : $" Verifikation {voucher}.")}"
            : $"The supplier bill is posted.{(string.IsNullOrWhiteSpace(voucher) ? "" : $" Voucher {voucher}.")}";

    private static string SupplierBillAccountingLink(Guid companyId, Guid billId, bool swedish) =>
        $"[{(swedish ? "Öppna fakturans bokföring" : "Open bill accounting")}](/finance/supplier-bills/{billId:D}?companyId={companyId:D}#native-accounting-heading)";
}
