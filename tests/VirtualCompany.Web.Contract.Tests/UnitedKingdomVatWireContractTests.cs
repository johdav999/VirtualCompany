using System.Text.Json;
using VirtualCompany.Application.Finance;
using VirtualCompany.Api.Controllers;

namespace VirtualCompany.Web.Contract.Tests;

public sealed class UnitedKingdomVatWireContractTests
{
    [Fact]
    public void Pence_fields_are_additive_and_existing_integer_contracts_remain_readable()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var original = new VatReturnBoxResultDto("10", "output_vat", 200m, 200L, "SEK", 1);
        using var oldJson = JsonDocument.Parse(JsonSerializer.Serialize(original, options));
        Assert.Equal(200L, oldJson.RootElement.GetProperty("filingAmount").GetInt64());
        Assert.False(oldJson.RootElement.TryGetProperty("filingAmountWithPence", out _));
        var british = new VatReturnBoxResultDto("1", "output_vat", 200.11m, 200L, "GBP", 1) { FilingAmountWithPence = 200.11m };
        var roundtrip = JsonSerializer.Deserialize<VatReturnBoxResultDto>(JsonSerializer.Serialize(british, options), options)!;
        Assert.Equal(200.11m, roundtrip.FilingAmountWithPence);
        Assert.Equal(200L, roundtrip.FilingAmount);
        var profile = JsonSerializer.Deserialize<SaveCompanyStatutoryProfileRequest>("{\"countryCode\":\"GB\",\"companyRegistrationNumber\":\"12345678\"}", options)!;
        Assert.Equal("12345678", profile.CompanyRegistrationNumber);
        Assert.Null(profile.SwedishOrganisationNumber);
    }
}
