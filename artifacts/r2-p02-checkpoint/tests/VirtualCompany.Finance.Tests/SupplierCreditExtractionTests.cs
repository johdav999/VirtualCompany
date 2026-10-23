using VirtualCompany.Application.Finance;

namespace VirtualCompany.Finance.Tests;

public sealed class SupplierCreditExtractionTests
{
    [Theory]
    [InlineData("CREDIT NOTE", "Original invoice: INV-100", "-1250.00", "-250.00", true)]
    [InlineData("CREDIT NOTE", "", "-1250.00", "-250.00", false)]
    [InlineData("CREDIT NOTE", "Original invoice: INV-100", "1250.00", "250.00", false)]
    [InlineData("CREDIT NOTE", "Original invoice: INV-100", "-1250.00", "-1500.00", false)]
    [InlineData("INVOICE", "", "-1250.00", "-250.00", false)]
    public async Task Credit_sign_and_original_reference_are_validated_independently_of_scenarios(string kind, string original, string total, string vat, bool valid)
    {
        var text = $"SUPPLIER {kind}\nSupplier: Fictional Supplies\nInvoice number: CR-101\n{original}\nInvoice date: {DateTime.UtcNow:yyyy-MM-dd}\nDue date: {DateTime.UtcNow.AddDays(30):yyyy-MM-dd}\nPurchase reference: PO-777\nTOTAL DUE: {total} SEK\nVAT: {vat} SEK\nPayment reference: PAY-999";
        var result = await new BillInformationExtractor(new NoDuplicate(), TimeProvider.System).ExtractAsync(
            new(Guid.NewGuid(), new("text", [new("body", text, 0)]), "invoice.txt"), CancellationToken.None);
        Assert.Equal(valid, result.ValidationStatus == BillValidationStatus.Valid);
        Assert.Equal("PAY-999", result.PaymentReference);
        Assert.Contains(result.Evidence, x => x.FieldName == "purchaseReference" && x.ExtractedValue == "PO-777");
    }

    private sealed class NoDuplicate : IBillDuplicateCheckRepository
    {
        public Task<BillDuplicateCheckResult> CheckAndPersistAsync(BillDuplicateCheckRequest request, CancellationToken ct) =>
            Task.FromResult(new BillDuplicateCheckResult(Guid.NewGuid(), false, [], "No matching business invoice", DateTime.UtcNow));
    }
}
