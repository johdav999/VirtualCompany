using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Finance;

namespace VirtualCompany.Finance.Tests;

public sealed partial class SwedishVatAccountingPolicyTests
{
    [Fact]
    public async Task Uk_registered_invoice_and_bill_produce_balanced_vat_journals_and_reject_missing_snapshot()
    {
        await using var f = await Fixture.CreateAsync(british: true);
        AccountingTaxEvidenceInput[] evidence = [new(UnitedKingdomDomesticVatPolicyPack.DomesticEvidence, "source-document"),
            new(UnitedKingdomDomesticVatPolicyPack.TaxPointEvidence, "source-document"),
            new(UnitedKingdomDomesticVatPolicyPack.EntityEvidence, "company-profile")];
        var input = new CustomerInvoiceAccountingInput(f.PeriodId, "G", null,
            [new("Consulting", 100m, UnitedKingdomDomesticVatPolicyPack.SalesRule, "standard_goods_or_services", "GB", "registered", evidence)]);
        var sales = await f.CustomerPolicy.PreviewAsync(new(f.CompanyId, f.InvoiceId, input, f.ActorId), default);
        Assert.True(sales.IsReady, string.Join("; ", sales.Issues.Select(x => x.Explanation)));
        Assert.Equal(100m, sales.NetAmount); Assert.Equal(20m, sales.TaxAmount); Assert.Equal(120m, sales.GrossAmount);
        Assert.Equal(sales.JournalLines.Sum(x => x.DebitAmount), sales.JournalLines.Sum(x => x.CreditAmount));
        var purchase = await f.SupplierPolicy.PreviewAsync(new(f.CompanyId, f.BillId, new(f.PeriodId, "G", null,
            [new("Consulting", 120m, f.ExpenseAccountId, UnitedKingdomDomesticVatPolicyPack.PurchaseRule, "expense", "GB", "registered",
                [.. evidence, new("business_use_full_recovery", "bill"), new("valid_supplier_vat_invoice", "bill")])]), f.ActorId), default);
        Assert.True(purchase.IsReady, string.Join("; ", purchase.Issues.Select(x => x.Explanation)));
        Assert.Equal(100m, purchase.NetAmount); Assert.Equal(20m, purchase.RecoverableTaxAmount);
        Assert.Equal(purchase.JournalLines.Sum(x => x.DebitAmount), purchase.JournalLines.Sum(x => x.CreditAmount));
        f.Context.IssuedStatutoryDocuments.Remove(await f.Context.IssuedStatutoryDocuments.SingleAsync(x => x.SourceRecordId == f.InvoiceId));
        await f.Context.SaveChangesAsync();
        var blocked = await f.CustomerPolicy.PreviewAsync(new(f.CompanyId, f.InvoiceId, input, f.ActorId), default);
        Assert.False(blocked.IsReady); Assert.Contains(blocked.Issues, x => x.ReasonCode == "uk_vat_document_mismatch");
        await Assert.ThrowsAsync<CustomerInvoiceAccountingException>(() => f.CustomerPolicy.PreviewAsync(
            new(Guid.NewGuid(), f.InvoiceId, input, f.ActorId), default));
    }
}
