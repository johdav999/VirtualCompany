using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Finance;

namespace VirtualCompany.Finance.Tests;

public sealed class UnitedKingdomVatPolicyTests
{
    private readonly UnitedKingdomDomesticVatPolicyPack _pack = new();
    private readonly AccountingTaxDecisionPolicy _policy = new();
    private static AccountingTaxDecisionInput Sale() => new(
        UnitedKingdomDomesticVatPolicyPack.SalesRule, new(2026, 8, 24), "sales", "customer_invoice",
        "standard_goods_or_services", 1000m, 2, AccountingRoundingModeValues.AwayFromZero, "registered",
        CounterpartyJurisdiction: "GB", CompanyCountryCode: "GB", AccountingCurrency: "GBP", BookkeepingMethod: "accrual", DocumentCurrency: "GBP",
        Evidence: [new(UnitedKingdomDomesticVatPolicyPack.DomesticEvidence, "invoice:1"),
            new(UnitedKingdomDomesticVatPolicyPack.TaxPointEvidence, "invoice:1"),
            new(UnitedKingdomDomesticVatPolicyPack.EntityEvidence, "profile:1")]);

    [Fact]
    public void Standard_sale_and_full_recovery_purchase_produce_exact_balanced_amounts()
    {
        Assert.Empty(_policy.Validate(_pack));
        var sale = _policy.Decide(_pack, Sale());
        Assert.True(sale.IsAllowed); Assert.Equal(1000m, sale.TaxableBasis); Assert.Equal(200m, sale.TaxAmount); Assert.Equal(1200m, sale.GrossAmount);
        var purchase = _policy.Decide(_pack, Sale() with { RequestedRuleKey = UnitedKingdomDomesticVatPolicyPack.PurchaseRule,
            Direction = "purchase", DocumentType = "supplier_invoice", LineClassification = "expense", LineAmount = 120m,
            CounterpartyVatStatus = "registered", Evidence = [.. Sale().Evidence!, new("business_use_full_recovery", "bill:1"), new("valid_supplier_vat_invoice", "bill:1")] });
        Assert.True(purchase.IsAllowed); Assert.Equal(100m, purchase.TaxableBasis); Assert.Equal(20m, purchase.TaxAmount);
        Assert.Equal(new[] { "4", "7" }, purchase.VatBoxMappings);
        Assert.Empty(new UnitedKingdomBookkeepingPolicyPack().Definition.TaxRules);
    }

    [Fact]
    public void Unsupported_scope_missing_evidence_and_dates_fail_closed()
    {
        foreach (var input in new[] { Sale() with { DocumentCurrency = "EUR" }, Sale() with { CompanyCountryCode = "SE" },
            Sale() with { BookkeepingMethod = "cash" }, Sale() with { CompanyVatRegistrationStatus = "unknown" },
            Sale() with { CounterpartyJurisdiction = "XI" }, Sale() with { RequestedRuleKey = "zero" },
            Sale() with { AccountingDate = new(2025, 12, 31) }, Sale() with { Evidence = [] },
            Sale() with { RoundingPrecision = 3 } })
            Assert.False(_policy.Decide(_pack, input).IsAllowed);
    }

    [Fact]
    public void British_profile_keeps_registration_separate_from_swedish_identity()
    {
        var values = new CompanyStatutoryProfileValues("Example Ltd", null, "GB 123456789", "registered",
            "1 High Street", null, "SW1A 1AA", "London", "GB", null, null, null, null, null, "GB", "GBP", "calendar_year", "accrual",
            new(2020, 1, 1), new(2020, 1, 1), null, true, "unverified", "user_entry", "registration-evidence", DateTime.UtcNow, null, null)
            { CompanyRegistrationNumber = "12345678" };
        var profile = new CompanyStatutoryProfile(Guid.NewGuid(), Guid.NewGuid(), values, Guid.NewGuid(), DateTime.UtcNow);
        Assert.True(profile.IsFormatComplete); Assert.Null(profile.SwedishOrganisationNumber);
        Assert.Equal("GB123456789", profile.VatRegistrationNumber); Assert.Equal("12345678", profile.CompanyRegistrationNumber);
        profile.Update(values with { RegisteredPostalCode = "BT1 1AA" }, Guid.NewGuid(), DateTime.UtcNow);
        Assert.False(profile.IsFormatComplete);
        Assert.Throws<ArgumentException>(() => profile.Update(values with { CompanyRegistrationNumber = "NI123456" }, Guid.NewGuid(), DateTime.UtcNow));
    }
}
