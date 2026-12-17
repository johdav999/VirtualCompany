using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class CustomerCollectionsService
{
    public async Task<CustomerInvoiceFollowUpResult> GetInvoiceFollowUpByNumberAsync(
        Guid companyId, string invoiceNumber, CancellationToken ct)
    {
        EnsureCompany(companyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(invoiceNumber);
        var id = await FollowUpInvoices(companyId)
            .Where(invoice => invoice.InvoiceNumber == invoiceNumber)
            .Select(invoice => (Guid?)invoice.Id)
            .SingleOrDefaultAsync(ct);

        return id is Guid invoiceId
            ? await GetInvoiceFollowUpAsync(companyId, [invoiceId], ct)
            : new(DateTime.UtcNow, [], 1);
    }

    public async Task<CustomerInvoiceFollowUpResult> GetInvoiceFollowUpAsync(
        Guid companyId, IReadOnlyList<Guid> invoiceIds, CancellationToken ct)
    {
        EnsureCompany(companyId);
        if (invoiceIds.Count is < 1 or > 20 || invoiceIds.Contains(Guid.Empty))
            throw new ArgumentException("Supply from one to twenty valid invoice IDs.", nameof(invoiceIds));

        var ids = invoiceIds.Distinct().ToArray();
        var now = DateTime.UtcNow;
        var invoices = await FollowUpInvoices(companyId)
            .Where(x => ids.Contains(x.Id))
            .Select(x => new { Invoice = x, x.Counterparty.Name, Provider = EF.Property<string?>(x, "ProviderKey") })
            .ToDictionaryAsync(x => x.Invoice.Id, ct);
        var cases = await db.CustomerCollectionCases.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && ids.Contains(x.InvoiceId)).ToDictionaryAsync(x => x.InvoiceId, ct);
        var policy = await GetPolicyAsync(companyId, ct);
        var localAllocationIds = invoices.Values.Where(x => x.Provider is not (FinanceDataSources.Spiris or "xero"))
            .Select(x => x.Invoice.Id).ToArray();
        var allocations = await EffectiveAllocationsAsync(companyId, localAllocationIds, now.AddTicks(1), ct);
        var results = new List<CustomerInvoiceFollowUpItem>(invoices.Count);
        foreach (var id in ids)
        {
            if (!invoices.TryGetValue(id, out var row))
                continue;

            var payments = await db.PaymentAllocations.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.InvoiceId == id && x.Payment.CompanyId == companyId &&
                    x.Payment.PaymentType == PaymentTypes.Incoming)
                .OrderByDescending(x => x.Payment.PaymentDate).ThenBy(x => x.Id).Take(5)
                .Select(x => new CustomerInvoicePaymentEvidence(x.Payment.PaymentDate, x.AllocatedAmount,
                    x.Payment.Status, x.SettlementStatus)).ToArrayAsync(ct);

            var collectionCase = cases.GetValueOrDefault(id);
            CustomerInvoiceCollectionEvent[] events = collectionCase is null ? [] : await db.CustomerCollectionActions.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.CaseId == collectionCase.Id)
                .OrderByDescending(x => x.OccurredUtc).ThenBy(x => x.Id).Take(8)
                .Select(x => new CustomerInvoiceCollectionEvent(x.OccurredUtc, x.ActionType, x.Outcome)).ToArrayAsync(ct);

            var reminderDrafts = db.CustomerReminderDrafts.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.InvoiceId == id);
            var deliveries = db.CustomerReminderDeliveries.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId);
            // An accepted delivery and newer drafts are separate evidence. A prepared stage is not a sent reminder.
            var sentStage = await (from draft in reminderDrafts
                                   join delivery in deliveries on draft.Id equals delivery.ReminderDraftId
                                   where delivery.AcceptedUtc != null
                                   select (int?)draft.Stage).MaxAsync(ct) ?? 0;
            var reminders = await reminderDrafts.OrderByDescending(x => x.UpdatedUtc).ThenBy(x => x.Id).Take(5)
                .Select(draft => new CustomerInvoiceReminderEvidence(draft.Stage, draft.Status,
                    deliveries.Where(x => x.ReminderDraftId == draft.Id).OrderByDescending(x => x.UpdatedUtc)
                        .Select(x => x.Status).FirstOrDefault(),
                    deliveries.Where(x => x.ReminderDraftId == draft.Id).Max(x => x.AcceptedUtc))).ToArrayAsync(ct);

            var invoice = row.Invoice;
            // Provider balances and local allocations can cover the same payment.
            var settledAmount = Math.Max(invoice.PaidAmount, allocations.GetValueOrDefault(id)?.DocumentAmount ?? 0m);
            var balance = FinanceOperationalReportService.RemainingBalance(invoice.Amount, settledAmount);
            var next = RecommendFollowUp(invoice, row.Provider, collectionCase, policy, balance, sentStage, reminders, now);
            results.Add(new(id, "invoice", invoice.InvoiceNumber, row.Name, invoice.Currency, invoice.DueUtc,
                balance, invoice.PaidAmount, invoice.SettlementStatus, row.Provider, collectionCase?.DisputeStatus,
                collectionCase?.IsOnHold == true, collectionCase?.PromiseStatus, collectionCase?.PromiseDueDate,
                payments, events, reminders, next, invoice.Amount) { PostingStatus = invoice.PostingStatus });
        }
        return new(now, results, ids.Length - results.Count);
    }

    private IQueryable<FinanceInvoice> FollowUpInvoices(Guid companyId) =>
        db.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
            .Where(invoice => invoice.CompanyId == companyId && invoice.Counterparty.CompanyId == companyId &&
                invoice.DocumentKind == FinanceDocumentKinds.Invoice && invoice.SourceSimulationEventRecordId == null);

    private static string RecommendFollowUp(FinanceInvoice invoice, string? provider, CustomerCollectionCase? collectionCase,
        CustomerCollectionPolicyDto? policy, decimal balance, int sentStage, CustomerInvoiceReminderEvidence[] reminders, DateTime now)
    {
        if (invoice.PostingStatus != FinanceDocumentPostingStatuses.Booked || invoice.Status == "cancelled")
            return LocalizedText("Review the current invoice status before taking collection action.", "Granska fakturans aktuella status innan någon kravåtgärd vidtas.");
        if (balance == 0 || invoice.SettlementStatus == FinanceSettlementStatuses.Paid)
            return LocalizedText("Confirm the settlement and close any open collections follow-up.", "Bekräfta betalningen och avsluta eventuell öppen kravuppföljning.");
        if (collectionCase?.DisputeStatus == "open")
            return LocalizedText("Resolve the recorded dispute before sending a reminder.", "Lös den registrerade tvisten innan en påminnelse skickas.");
        if (collectionCase?.IsOnHold == true || collectionCase?.Status == CustomerCollectionCaseStatuses.Resolved)
            return LocalizedText("Review the collection case with its owner before contacting the customer.", "Granska kravärendet med dess ansvariga innan kunden kontaktas.");
        if (collectionCase?.PromiseStatus == "pending")
            return LocalizedText("Check the recorded promise date and reconcile any payment before following up on the promise.", "Kontrollera utlovat betalningsdatum och stäm av eventuell betalning innan löftet följs upp.");
        if (reminders.Any(x => x.DeliveryStatus is "pending" or "sending" or "reconciliation_required" ||
            x.DraftStatus is CustomerReminderDraftStatuses.Queued or CustomerReminderDraftStatuses.ReconciliationRequired))
            return LocalizedText("Verify the existing reminder’s delivery status before preparing another one.", "Kontrollera leveransstatus för den befintliga påminnelsen innan en ny förbereds.");
        if (reminders.Any(x => x.DraftStatus is CustomerReminderDraftStatuses.Prepared or CustomerReminderDraftStatuses.AwaitingApproval))
            return LocalizedText("Review the existing reminder draft and its approval status.", "Granska det befintliga påminnelseutkastet och dess godkännandestatus.");

        var today = DateOnly.FromDateTime(now);
        if (DaysOverdue(invoice.DueUtc, today) <= 0)
            return LocalizedText("Monitor the invoice through its due date.", "Bevaka fakturan fram till förfallodagen.");
        if (provider is FinanceDataSources.Spiris or "xero" || provider == FinanceDataSources.Fortnox && sentStage == 0)
            return LocalizedText($"Check payment and reminder history in {provider} before deciding on outreach. Only records retained in Virtual Company were checked.",
                $"Kontrollera betalnings- och påminnelsehistoriken i {provider} innan kunden kontaktas. Endast uppgifter sparade i Virtual Company har granskats.");
        if (policy is null || balance <= policy.MaterialityThreshold ||
            policy.CustomerExceptions.Any(x => x.CustomerId == invoice.CounterpartyId &&
                (!x.ExcludedUntilDate.HasValue || x.ExcludedUntilDate.Value >= today)))
            return LocalizedText("Review the collections policy and customer exceptions with the responsible person.", "Granska kravpolicyn och eventuella kundundantag med den ansvariga.");

        var stage = policy.Stages.Where(x => x.Stage > sentStage &&
                x.DaysAfterDue + policy.GracePeriodDays <= DaysOverdue(invoice.DueUtc, today))
            .OrderByDescending(x => x.Stage).FirstOrDefault();
        if (stage is null)
            return LocalizedText("Review the current reminder history and schedule the next policy follow-up with the case owner.",
                "Granska påminnelsehistoriken och planera nästa uppföljning enligt policyn med ärendets ansvariga.");
        return LocalizedText($"Prepare reminder stage {stage.Stage} for review through the collections workflow.",
            $"Förbered påminnelsesteg {stage.Stage} för granskning i kravflödet.");
    }
}
