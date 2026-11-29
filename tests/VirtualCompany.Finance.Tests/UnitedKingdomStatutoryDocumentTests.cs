using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Finance;

namespace VirtualCompany.Finance.Tests;

public sealed partial class StatutoryDocumentTests
{
    [Fact]
    public async Task Uk_invoice_issuance_retains_identity_and_blocks_unsupported_tax_points_before_allocating()
    {
        await using var f = await Fixture.CreateAsync(british: true);
        var series = await f.CreateSeriesAsync();
        var input = f.ValidDocument() with { CounterpartyCountryCode = "GB", CounterpartyPostalCode = "SW1A1AA",
            CounterpartyVatIdentifier = "GB123456789", Currency = "GBP", VatTotal = 20m, GrossTotal = 120m,
            Lines = [new("Consulting", 1m, 100m, 100m, .20m, 20m)], UkDomesticVatAttested = true };
        foreach (var invalid in new[] { input with { UkDomesticVatAttested = false }, input with { CounterpartyPostalCode = "BT11AA" },
            input with { SupplyDate = new(2026, 8, 1) }, input with { Currency = "EUR" } })
            await Assert.ThrowsAsync<StatutoryDocumentException>(() => f.Service.IssueNativeCustomerAsync(
                new(f.CompanyId, series.Id, "invalid-uk", invalid, f.ActorId), default));
        Assert.Empty(await f.Db.StatutoryDocumentNumberAllocations.ToListAsync());
        var command = new IssueNativeCustomerDocumentCommand(f.CompanyId, series.Id, "uk-invoice", input, f.ActorId);
        var issued = await f.Service.IssueNativeCustomerAsync(command, default);
        Assert.Equal(issued.Id, (await f.Service.IssueNativeCustomerAsync(command, default)).Id);
        Assert.Equal(UnitedKingdomDomesticVatPolicyPack.PackKey, issued.PolicyPackKey);
        var snapshot = (await f.Db.IssuedStatutoryDocuments.SingleAsync()).SnapshotJson;
        Assert.Contains("12345678", snapshot); Assert.Contains("GB123456789", snapshot);
        Assert.Equal(120m, (await f.Db.FinanceInvoices.SingleAsync()).Amount);
    }
}
