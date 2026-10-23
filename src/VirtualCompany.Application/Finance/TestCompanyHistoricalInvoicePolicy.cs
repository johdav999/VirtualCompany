using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Application.Finance;

public static class TestCompanyHistoricalInvoicePolicy
{
    public const string LegacyPurpose = "historical_fixture";
    public const string CompletedPurpose = "historical_completed_invoice";

    public static bool IsUnchangedCompletedSample(FinanceInvoice invoice) =>
        invoice.Status == "paid" && invoice.SettlementStatus == "paid" && invoice.PaidAmount == Math.Abs(invoice.Amount) &&
        invoice.PostingStatus == "booked" && invoice.DueStatus == "not_due" && invoice.ProcessingStatus == "none" &&
        invoice.DocumentId is null && invoice.SourceDraftId is null && invoice.SourceDraftVersion is null &&
        invoice.SourceSimulationEventRecordId is null && invoice.ProviderStatus is null && invoice.Authority == "imported";
}
