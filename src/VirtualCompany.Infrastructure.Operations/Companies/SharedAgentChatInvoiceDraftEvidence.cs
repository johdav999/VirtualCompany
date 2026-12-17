using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed record SharedAgentChatInvoiceDraftEvidence(JsonNode Data, Guid[] InvoiceIds, string? ReviewNotes)
{
    internal sealed record Draft(string Subject, string Body);

    internal static IReadOnlyDictionary<Guid, Draft>? ReadRetainedDrafts(Message reply, ToolExecutionAttempt attempt, JsonNode data)
    {
        if (CompanySharedAgentChatService.ReadString(reply, SharedAgentChatTurn.OperationKey) != SharedAgentChatTurn.ComposeOperation ||
            CompanySharedAgentChatService.ReadString(reply, SharedAgentChatTools.AnswerKey) is not { } answer)
            return null;

        var swedish = answer.StartsWith("**Utkast för granskning**", StringComparison.Ordinal);
        var header = swedish ? "**Utkast för granskning**" : "**Drafts for review**";
        if (!answer.StartsWith(header, StringComparison.Ordinal))
            return null;

        var drafts = new Dictionary<Guid, Draft>();
        var turn = new SharedAgentChatTurn(SharedAgentChatTurn.ComposeOperation, attempt.AgentId, [], "", swedish);
        if (Read(attempt, data, turn) is not { } evidence)
            return drafts;

        // Existing chat replies store the rendered drafts in verified invoice order.
        var heading = swedish ? "### Ämne: " : "### Subject: ";
        var notes = evidence.ReviewNotes is null ? "" : $"\n\n{evidence.ReviewNotes}";
        var prefix = $"{header}{notes}\n\n{heading}";
        if (!answer.StartsWith(prefix, StringComparison.Ordinal))
            return drafts;

        var sections = answer[prefix.Length..].Split($"\n\n{heading}", StringSplitOptions.None);
        if (sections.Length != evidence.InvoiceIds.Length)
            return drafts;

        for (var index = 0; index < sections.Length; index++)
        {
            var parts = sections[index].Split("\n\n", 2, StringSplitOptions.None);
            if (parts is not [var subject, var body] || subject.Length is < 1 or > 120 || subject.Contains('\n') ||
                body.Length is < 1 or > 560 || string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(body))
                return new Dictionary<Guid, Draft>();
            drafts.Add(evidence.InvoiceIds[index], new(subject, body));
        }
        return drafts;
    }

    internal const string Instruction = """
        Return exactly one draft per source record, using the record ID to identify it. Write only the customer-facing
        subject and body in each draft. Review checks will appear separately in chat. Never ask
        the customer to verify your accounting system or its reminder history. When a record has no amount or payment
        status in this source, the amount or status is unverified. Write a neutral payment-status enquiry with no statements
        about the balance, whether the invoice is overdue, or payment receipt. If payment needs reconciliation, ask for the payment date or reference
        if already paid, without asserting a payment. Do not create a payment demand for a disputed, held, or settled record.
        """;

    internal static SharedAgentChatInvoiceDraftEvidence? Read(ToolExecutionAttempt attempt, JsonNode data, SharedAgentChatTurn turn)
    {
        if (SharedAgentChatInvoiceProjection.ReadFollowUpResult(attempt) is not { } result)
            return null;

        var providerVerified = (data as JsonObject)?["externalProviderHistoryVerified"] is JsonValue flag &&
            flag.TryGetValue<bool>(out var verified) && verified;
        var invoices = result.Items.Where(item => item is { RecordType: "invoice" } &&
            !string.IsNullOrWhiteSpace(item.Reference) && !string.IsNullOrWhiteSpace(item.Customer)).ToArray();
        var rows = invoices.Select(invoice =>
        {
            var needsReconciliation = NeedsReconciliation(invoice);
            var onHold = invoice.OnHold || invoice.DisputeStatus == "open";
            var balanceUsable = (providerVerified || string.IsNullOrWhiteSpace(invoice.Provider)) && !needsReconciliation && !onHold;
            return new
            {
                invoice.RecordId,
                invoice.RecordType,
                invoice.Reference,
                invoice.Customer,
                invoice.DueUtc,
                Outstanding = balanceUsable ? (decimal?)invoice.Outstanding : null,
                Currency = balanceUsable ? invoice.Currency : null,
                SettlementStatus = balanceUsable ? invoice.SettlementStatus : null,
                NeedsPaymentReconciliation = needsReconciliation,
                OnHoldOrDisputed = onHold
            };
        }).ToArray();

        var notes = new List<string>();
        if (!providerVerified)
        {
            var providers = invoices.Select(row => row.Provider).OfType<string>().Where(provider => !string.IsNullOrWhiteSpace(provider))
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(provider => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(provider));
            var providerNames = string.Join(", ", providers);
            if (providerNames.Length > 0)
                notes.Add(turn.Text($"Verify the latest balances, posted payments and prior reminders in {providerNames}. The drafts use Virtual Company records and leave unverified amounts out of the emails.",
                    $"Kontrollera aktuella saldon, bokförda betalningar och tidigare påminnelser i {providerNames}. Utkasten bygger på uppgifter i Virtual Company och utelämnar obekräftade belopp i mejlen."));
        }

        var pendingReferences = string.Join(", ", rows.Where(row => row.NeedsPaymentReconciliation).Select(row => row.Reference));
        if (pendingReferences.Length > 0)
            notes.Add(turn.Text($"Reconcile the recorded payments for {pendingReferences} and confirm any remaining balance.",
                $"Stäm av de registrerade betalningarna för {pendingReferences} och bekräfta eventuellt återstående belopp."));

        var heldReferences = string.Join(", ", rows.Where(row => row.OnHoldOrDisputed).Select(row => row.Reference));
        if (heldReferences.Length > 0)
            notes.Add(turn.Text($"Review the dispute or collections hold for {heldReferences} before contacting the customer.",
                $"Granska tvisten eller kravet som pausats för {heldReferences} innan kunden kontaktas."));

        var unavailable = result.UnavailableCount + result.Items.Count - rows.Length;
        if (unavailable > 0)
            notes.Add(turn.Text($"Invoices unavailable for drafting: {unavailable}.", $"Fakturor som saknas för utkast: {unavailable}."));

        var review = notes.Count > 0 ? $"### {turn.Text("Before sending", "Innan utskick")}\n\n- {string.Join("\n- ", notes)}" : null;
        var safeResult = JsonSerializer.SerializeToNode(new
        {
            result = new { result.ObservedAtUtc, Items = rows, UnavailableCount = unavailable },
            externalProviderHistoryVerified = providerVerified
        }, JsonSerializerOptions.Web)!;
        return new(safeResult, rows.Select(row => row.RecordId).ToArray(), review);
    }

    private static bool NeedsReconciliation(CustomerInvoiceFollowUpItem invoice) =>
        invoice.RecentPayments?.Any(payment => payment is not null &&
            (string.Equals(payment.PaymentStatus, "pending", StringComparison.OrdinalIgnoreCase) ||
             payment.AllocationStatus == PaymentAllocationSettlementStatuses.LegacyUnavailable)) == true;
}
