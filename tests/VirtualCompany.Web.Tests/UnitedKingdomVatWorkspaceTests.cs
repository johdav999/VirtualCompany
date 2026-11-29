using Bunit;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Components.Finance;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class UnitedKingdomVatWorkspaceTests
{
    [Fact]
    public void Uk_return_renders_pence_nine_boxes_sources_and_draft_boundary()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var result = new VatReturnResponse
        {
            Id = Guid.NewGuid(), PeriodCode = "2026-Q3", Currency = "GBP", Status = "calculated",
            SettlementExact = 180.08m, SettlementFilingAmount = 180, SettlementAmountWithPence = 180.08m, IncludedSourceCount = 2,
            AllowedActions = ["recalculate"],
            Boxes = Enumerable.Range(1, 9).Select(i => new VatReturnBoxResultResponse
                { BoxCode = i.ToString(), FactType = "taxable_basis", Currency = "GBP", ExactAmount = i == 5 ? 180.08m : 0m, FilingAmountWithPence = i == 5 ? 180.08m : 0m }).ToArray()
        };
        var component = context.RenderComponent<VatReturnWorkspace>(p => p.Add(x => x.IsUnitedKingdom, true)
            .Add(x => x.CanManage, true).Add(x => x.CurrentReturn, result));
        Assert.Contains("UK draft VAT return", component.Markup);
        Assert.Contains("HMRC submission is unavailable", component.Markup);
        Assert.Equal(180.08m, decimal.Parse(component.Find(".vat-settlement").TextContent.Replace(" GBP", ""),
            System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.CurrentCulture));
        Assert.Equal(180.08m, decimal.Parse(component.FindAll("tbody tr")[4].QuerySelector("td:last-child")!.TextContent.Replace(" GBP", ""),
            System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.CurrentCulture));
        Assert.Equal(9, component.FindAll("tbody tr").Count);
        Assert.DoesNotContain("Create SIE", component.Markup);
        Assert.DoesNotContain("Request approval", component.Markup);
        Assert.DoesNotContain("Finalize VAT", component.Markup);
    }
}
