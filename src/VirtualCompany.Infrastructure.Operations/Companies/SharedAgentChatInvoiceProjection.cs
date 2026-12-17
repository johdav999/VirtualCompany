using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Chat;

namespace VirtualCompany.Infrastructure.Companies;

internal static class SharedAgentChatInvoiceProjection
{
    internal static SharedAgentChatOverdueInvoices? ReadOverdueInvoices(ToolExecutionAttempt? attempt)
    {
        if (ReadFinanceQueryResult(attempt) is not { } result ||
            SharedAgentChatTurn.ReadText(result["intent"]) != FinanceAgentQueryIntents.WhichCustomersAreOverdue)
            return null;

        FinanceAgentQueryResultDto? finance;
        try { finance = result.Deserialize<FinanceAgentQueryResultDto>(JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
        if (finance?.Items is null || finance.AsOfUtc == default)
            return null;

        var invoices = new List<SharedAgentChatInvoiceRow>(finance.Items.Count);
        foreach (var item in finance.Items)
        {
            if (item is not { RecordType: "invoice", RecordId: Guid id, DueUtc: DateTime dueDate, DaysOverdue: > 0 } ||
                id == Guid.Empty || string.IsNullOrWhiteSpace(item.Reference) || string.IsNullOrWhiteSpace(item.CounterpartyName) ||
                item.Amount <= 0 || item.Currency is not { Length: 3 } || !item.Currency.All(char.IsAsciiLetter))
                return null;

            invoices.Add(new(id, item.Reference, item.CounterpartyName, DateOnly.FromDateTime(dueDate),
                item.DaysOverdue.Value, item.Amount, item.Currency.ToUpperInvariant()));
        }

        var customers = invoices.Select(x => x.Customer).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return new(DateOnly.FromDateTime(finance.AsOfUtc), invoices.Count, customers.Length == 1 ? customers[0] : null,
            invoices.GroupBy(x => x.Currency).OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(group => new SharedAgentChatInvoiceTotal(group.Key, group.Sum(x => x.Outstanding))).ToArray(),
            invoices.Take(8).ToArray());
    }

    internal static SharedAgentChatInvoiceFollowUp? ReadFollowUp(ToolExecutionAttempt? attempt)
    {
        if (ReadFollowUpResult(attempt) is not { } followUp)
            return null;

        var invoices = new List<SharedAgentChatInvoiceFollowUpRow>(followUp.Items.Count);
        foreach (var item in followUp.Items)
        {
            if (item is not { RecordType: "invoice" } || item.RecordId == Guid.Empty || item.DueUtc == default ||
                string.IsNullOrWhiteSpace(item.Reference) || string.IsNullOrWhiteSpace(item.Customer) ||
                item.Outstanding < 0 || item.Currency is not { Length: 3 } || !item.Currency.All(char.IsAsciiLetter) ||
                !FinanceSettlementStatuses.IsSupported(item.SettlementStatus) || string.IsNullOrWhiteSpace(item.NextStep))
                return null;

            invoices.Add(new(item.RecordId, item.Reference, item.Customer, DateOnly.FromDateTime(item.DueUtc),
                item.Outstanding, item.Currency.ToUpperInvariant(), item.SettlementStatus, item.NextStep));
        }

        return new(DateOnly.FromDateTime(followUp.ObservedAtUtc), followUp.UnavailableCount, invoices);
    }

    internal static CustomerInvoiceFollowUpResult? ReadFollowUpResult(ToolExecutionAttempt? attempt)
    {
        if (attempt is null || FinanceAgentQueryRouting.NormalizeQueryText(
                SharedAgentChatTurn.ReadText(attempt.RequestPayload.GetValueOrDefault("queryText"))) !=
                FinanceAgentQueryIntents.ReviewCustomerInvoiceFollowUp ||
            ReadFinanceQueryResult(attempt) is not { } result)
            return null;

        CustomerInvoiceFollowUpResult? followUp;
        try { followUp = result.Deserialize<CustomerInvoiceFollowUpResult>(JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
        if (followUp?.Items is null || followUp.ObservedAtUtc == default || followUp.UnavailableCount < 0)
            return null;
        return followUp;
    }

    private static JsonObject? ReadFinanceQueryResult(ToolExecutionAttempt? attempt) =>
        attempt is { Status: ToolExecutionStatus.Executed, ToolName: "resolve_finance_agent_query", Scope: "finance" } &&
        attempt.ResultPayload.GetValueOrDefault("payload") is JsonObject payload && payload["data"] is JsonObject data
            ? data["result"] as JsonObject : null;
}
