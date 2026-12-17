using VirtualCompany.Web.Localization;

namespace VirtualCompany.Web.Tests;

public sealed class LocalizationRequestPolicyTests
{
    [Theory]
    [InlineData("en-GB", "en-GB")]
    [InlineData("eS-es", "es-ES")]
    [InlineData("SV-se", "sv-SE")]
    [InlineData("FR-fr", "fr-FR")]
    public void Registry_NormalizesOnlySupportedCultures(string input, string expected)
    {
        Assert.True(SupportedWebCultures.TryNormalize(input, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("es", "es-ES")]
    [InlineData("es-MX, en-GB;q=0.8", "es-ES")]
    [InlineData("fr-CA, en-GB;q=0.8", "fr-FR")]
    [InlineData("fr", "fr-FR")]
    [InlineData("sv", "sv-SE")]
    [InlineData("sv-FI, en-GB;q=0.8", "sv-SE")]
    [InlineData("en-GB, sv;q=0.8", "en-GB")]
    [InlineData("en-GB, es-AR;q=0.8", "en-GB")]
    public async Task BrowserRequests_PreserveLanguagePriorityAndUseAvailableCatalog(string header, string expected)
    {
        var request = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        request.Request.Headers.AcceptLanguage = header;
        var result = await new BrowserLanguageProvider().DetermineProviderCultureResult(request);
        Assert.Equal(expected, result!.UICultures[0].Value);
    }

    [Theory]
    [InlineData("https://example.com", "/")]
    [InlineData("//example.com/path", "/")]
    [InlineData("/\\example.com", "/")]
    [InlineData("/agents?companyId=1", "/agents?companyId=1")]
    public void ReturnUrlPolicy_AllowsOnlyLocalPaths(string input, string expected)
    {
        Assert.Equal(expected, LocalizationRequestPolicy.NormalizeLocalReturnUrl(input));
    }

    [Fact]
    public void CookieValue_UsesAspNetCultureCookieFormat()
    {
        Assert.Equal("c=es-ES|uic=es-ES", LocalizationRequestPolicy.CreateCookieValue("es-ES"));
        Assert.Equal("c=sv-SE|uic=sv-SE", LocalizationRequestPolicy.CreateCookieValue("sv-SE"));
    }

    [Theory]
    [InlineData("es-ES", "en-GB", true)]
    [InlineData("es-ES", "es-ES", false)]
    [InlineData(null, "sv-SE", false)]
    [InlineData("sv-SE", "sv-SE", false)]
    [InlineData("en-GB", "sv-SE", true)]
    [InlineData("de-DE", "sv-SE", false)]
    public void Synchronization_RequiresSavedSupportedCultureDifference(
        string? persisted,
        string active,
        bool expected)
    {
        Assert.Equal(expected, LocalizationRequestPolicy.ShouldSynchronize(persisted, active));
    }
}
