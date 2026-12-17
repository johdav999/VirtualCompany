using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using static VirtualCompany.Infrastructure.Companies.SharedAgentChatTurn;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed partial class SharedAgentChatTools
{
    internal const string DraftAttemptKey = "mailbox_draft_execution_id";
    private static readonly Regex NamedInvoice = new(
        @"\b(?:invoice|faktura)\s+(?:(?:no|nr)\.?\s+)?#?(?<reference>[\p{L}\p{N}]+(?:[-./_][\p{L}\p{N}]+)*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ExplicitInvoiceMailSend = new(
        @"\A\s*(?:(?:please\s+)?send\s+(?:(?:an?|the)\s+)?e-?mail\s+(?:for|about|regarding)\s+invoice|(?:vänligen\s+)?skicka\s+(?:ett\s+)?(?:mejl|e-postmeddelande)\s+(?:för|om|angående)\s+faktura)\s+#?[\w./-]+\s+(?:to|till)\s+[\w.%+-]+@[\w.-]+\.[\p{L}]{2,}\s*[.!]?\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static bool IsInvoiceSet(SharedAgentChatRecordSet? set) => set is { Scope: "finance", RecordType: "invoice" };

    private static string[] ReadNamedInvoiceReferences(string request) =>
        NamedInvoice.Matches(request).Select(match => match.Groups["reference"].Value)
            .Where(reference => reference.Any(char.IsDigit)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static bool IsExplicitInvoiceMailSend(string request) =>
        ExplicitInvoiceMailSend.IsMatch(request) && ReadNamedInvoiceReferences(request) is [_];

    private async Task<InvoiceMailEvidence?> LoadInvoiceMailEvidenceAsync(Message question, Agent agent,
        SharedAgentChatTurn turn, AgentEffectiveAuthorityDto effective, SharedAgentChatRecordSet? set,
        IReadOnlyList<SharedAgentChatRecordSet> recordSets, string[] namedInvoices, CancellationToken ct)
    {
        InvoiceMailEvidence? evidence;
        if (namedInvoices is [var reference])
        {
            if (reference.Length > 64)
                return null;

            var attempt = await ReadInvoiceFollowUpAsync(question, agent, effective, turn,
                new() { ["invoiceNumber"] = reference }, Stage.InvoiceEvidence, ct);
            evidence = ReadInvoiceMail(attempt, agent, turn);
            if (!string.Equals(evidence?.Reference, reference, StringComparison.OrdinalIgnoreCase))
                return null;
        }
        else
        {
            if (set is not { Scope: "finance", RecordType: "invoice" })
                return null;

            var position = turn.RecordPosition == 0 && set.RecordIds.Length == 1 ? 1 : turn.RecordPosition;
            if (position < 1 || position > set.RecordIds.Length)
                return null;

            var invoiceId = set.RecordIds[position - 1];
            var attempt = await ReadInvoiceFollowUpAsync(question, agent, effective, turn,
                new() { ["invoiceIds"] = new JsonArray(JsonValue.Create(invoiceId.ToString("D"))) }, Stage.InvoiceEvidence, ct);
            evidence = ReadInvoiceMail(attempt, agent, turn, invoiceId);
        }
        if (evidence is null || turn.Operation != MailboxSendOperation)
            return evidence;

        if (set?.InvoiceDrafts?.TryGetValue(evidence.InvoiceId, out var selectedDraft) == true)
            return evidence with { Subject = selectedDraft.Subject, Body = selectedDraft.Body };

        foreach (var previous in recordSets)
        {
            if (previous.InvoiceDrafts?.TryGetValue(evidence.InvoiceId, out var draft) == true)
                return evidence with { Subject = draft.Subject, Body = draft.Body };
        }
        return evidence;
    }

    private static InvoiceMailEvidence? ReadInvoiceMail(ToolExecutionAttempt? attempt, Agent agent,
        SharedAgentChatTurn turn, Guid? invoiceId = null)
    {
        if (attempt?.AgentId != agent.Id || SharedAgentChatInvoiceProjection.ReadFollowUpResult(attempt)?.Items is not [var invoice] ||
            (invoiceId.HasValue && invoice.RecordId != invoiceId.Value) || invoice.InvoiceAmount is not decimal amount ||
            string.IsNullOrWhiteSpace(invoice.Reference) || string.IsNullOrWhiteSpace(invoice.Currency) || invoice.DueUtc == default)
            return null;

        var culture = CultureInfo.GetCultureInfo(turn.Text("en-US", "sv-SE"));
        var date = invoice.DueUtc.ToString("d MMMM yyyy", culture);
        var total = $"{invoice.Currency} {amount.ToString("N2", culture)}";
        var subject = turn.Text($"Follow-up on invoice {invoice.Reference}", $"Uppföljning av faktura {invoice.Reference}");
        var body = turn.Text(
            $"Hello,\n\nI’m following up on invoice {invoice.Reference} for {total}, due on {date}. Could you confirm its payment status? If you have already paid, please share the payment date or reference so we can match it to the invoice.\n\nKind regards,\n{agent.DisplayName}",
            $"Hej,\n\nJag följer upp faktura {invoice.Reference} på {total}, med förfallodag {date}. Kan ni bekräfta betalningsstatusen? Om fakturan redan är betald, ange gärna betalningsdatum eller referens så att vi kan matcha betalningen mot fakturan.\n\nVänliga hälsningar,\n{agent.DisplayName}");
        var review = string.IsNullOrWhiteSpace(invoice.Provider) ? null : turn.Text(
            "Verify the current balance, payments and previous reminders in the accounting provider before approving.",
            "Kontrollera aktuellt saldo, betalningar och tidigare påminnelser hos redovisningsleverantören innan du godkänner utskicket.");
        if (invoice.OnHold || invoice.DisputeStatus == "open")
        {
            var hold = turn.Text("Review the open dispute or collection hold before approving outreach.",
                "Granska den öppna tvisten eller det pausade kravet innan du godkänner utskicket.");
            review = review is null ? hold : $"{review}\n\n{hold}";
        }
        return new(invoice.RecordId, invoice.Reference, invoice.PostingStatus, subject, body, review);
    }

    internal async Task<Reply> ContinueMailboxSendAsync(Message question, Agent agent, SharedAgentChatTurn turn,
        ToolExecutionAttempt prepared, CancellationToken ct, string? review = null)
    {
        if (prepared is not { Status: ToolExecutionStatus.Executed, ToolName: AgentMailboxEmailTools.CreateDraft } ||
            prepared.ResultPayload.GetValueOrDefault("payload") is not JsonObject payload ||
            payload["data"]?["result"]?["items"] is not JsonArray { Count: 1 } rows || rows[0] is not JsonObject row ||
            !Guid.TryParse(ReadText(row["recordId"]), out var draftId) || draftId == Guid.Empty ||
            row["recordVersion"] is not JsonValue version || !version.TryGetValue<int>(out var value) || value <= 0)
            return new(prepared, null);

        var invoice = ReadInvoiceMail(await FindAttemptAsync(question, ct, Stage.InvoiceEvidence), agent, turn);
        review ??= invoice?.Review;
        if (string.IsNullOrWhiteSpace(ReadText(row["recipient"])))
            return new(prepared, turn.Text("Who should receive this draft? Please provide an email address.",
                "Vem ska få det här utkastet? Ange en e-postadress."));

        var send = await FindAttemptAsync(question, ct);
        if (send is null)
        {
            var effective = await authority.ResolveAsync(question.CompanyId, agent.Id, ct);
            var tool = DescribeCandidates(agent, effective).FirstOrDefault(candidate => candidate.Name == AgentMailboxEmailTools.SendDraft);
            if (tool is null)
                return new(prepared, turn.Text("This agent can prepare an email draft. Sending requires mailbox send permission.",
                    "Den här agenten kan skapa ett e-postutkast. För att skicka krävs sändningsbehörighet."));

            send = await ExecuteAsync(question, agent, effective, tool,
                new JsonObject { ["draftId"] = draftId.ToString("D"), ["expectedVersion"] = value }, turn, Stage.Primary, ct);
        }

        if (send is null)
            return new(prepared, turn.Text("The draft is saved. I couldn’t request send approval.",
                "Utkastet är sparat. Jag kunde inte begära godkännande för utskick."));

        var draftText = SharedAgentChatMailboxReply.Render(prepared, turn.Swedish);
        return new(send, review is null ? draftText : $"{draftText}\n\n{review}", prepared.Id);
    }

    private sealed record InvoiceMailEvidence(Guid InvoiceId, string Reference, string? PostingStatus, string Subject, string Body, string? Review);
}
