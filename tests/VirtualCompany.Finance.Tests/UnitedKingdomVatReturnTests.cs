using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;

namespace VirtualCompany.Finance.Tests;

public sealed partial class VatReturnServiceTests
{
    [Fact]
    public async Task Uk_domestic_return_preserves_pence_sources_credits_and_draft_only_boundary()
    {
        await using var fixture = await Fixture.CreateAsync(british: true);
        var period = await fixture.CreateFilingPeriodAsync();
        await fixture.AddSalesAsync("UK-S1", 1000.55m, 200.11m);
        await fixture.AddPurchaseAsync("UK-P1", 100.15m, 20.03m);
        var command = new CalculateVatReturnCommand(fixture.CompanyId, period.Id, null, "uk-draft-v1", fixture.UserId);
        var result = await fixture.Service.CalculateAsync(command, default);
        Assert.Empty(result.Issues);
        Assert.Equal(9, result.Boxes.Count);
        Assert.Equal(180.08m, result.SettlementAmountWithPence);
        Assert.Equal(200.11m, result.Boxes.Single(x => x.BoxCode == "1").FilingAmountWithPence);
        Assert.Equal(1000m, result.Boxes.Single(x => x.BoxCode == "6").FilingAmountWithPence);
        Assert.Equal(100m, result.Boxes.Single(x => x.BoxCode == "7").FilingAmountWithPence);
        Assert.Equal(4, result.Contributions.Count);
        Assert.DoesNotContain("request_approval", result.AllowedActions);
        Assert.Equal(result.Id, (await fixture.Service.CalculateAsync(command, default)).Id);
        var blocked = await Assert.ThrowsAsync<VatReturnOperationException>(() => fixture.Service.RequestApprovalAsync(
            new(fixture.CompanyId, result.Id, result.InputHash!, fixture.UserId), default));
        Assert.Equal("uk_vat_draft_only", blocked.Code);
        await fixture.AddSalesCreditAsync("UK-C1", 1000.55m, 200.11m);
        var corrected = await fixture.Service.CalculateAsync(command with { IdempotencyKey = "uk-draft-v2" }, default);
        Assert.Empty(corrected.Issues);
        Assert.Equal(-20.03m, corrected.SettlementExact);
        Assert.Equal(20.03m, corrected.Boxes.Single(x => x.BoxCode == "5").FilingAmountWithPence);
        Assert.Equal(0m, corrected.Boxes.Single(x => x.BoxCode == "6").FilingAmountWithPence);
        Assert.Equal(3, await fixture.Context.LedgerEntries.CountAsync());
        Assert.Equal(2, await fixture.Context.VatReturns.CountAsync());
    }

    [Fact]
    public async Task Uk_period_cannot_silently_include_bookkeeping_before_vat_activation()
    {
        await using var f = await Fixture.CreateAsync(british: true);
        var error = await Assert.ThrowsAsync<VatReturnOperationException>(() => f.Service.CreateFilingPeriodAsync(
            new(f.CompanyId, "before-vat", new(2025, 10, 1), new(2025, 12, 31), "GBP", null, f.UserId), default));
        Assert.Equal("uk_vat_period_before_activation", error.Code);
        Assert.Empty(await f.Context.VatFilingPeriods.ToListAsync());
    }

    [Fact]
    public async Task Uk_period_rejects_swedish_currency_even_before_any_postings()
    {
        await using var f = await Fixture.CreateAsync(british: true);
        var error = await Assert.ThrowsAsync<VatReturnOperationException>(() => f.Service.CreateFilingPeriodAsync(
            new(f.CompanyId, "wrong-currency", new(2026, 8, 1), new(2026, 8, 31), "SEK", null, f.UserId), default));
        Assert.Equal(VatReturnIssueCodes.CurrencyMismatch, error.Code);
        Assert.Empty(await f.Context.VatFilingPeriods.ToListAsync());
    }

    [Fact]
    public async Task Uk_filing_period_and_returns_reject_other_company_access()
    {
        await using var fixture = await Fixture.CreateAsync(british: true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.CreateFilingPeriodAsync(
            new(Guid.NewGuid(), "hidden", new(2026, 8, 1), new(2026, 8, 31), "GBP", null, fixture.UserId), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.ListFilingPeriodsAsync(Guid.NewGuid(), default));
    }
}
