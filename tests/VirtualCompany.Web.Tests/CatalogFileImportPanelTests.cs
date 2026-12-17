using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Products;
using VirtualCompany.Web.Pages.Products;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class CatalogFileImportPanelTests
{
    [Fact]
    public void New_settings_require_a_fresh_preview_before_creating_drafts()
    {
        var companyId = Guid.NewGuid();
        using var handler = new CatalogHandler(companyId);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton(new ProductsApiClient(new CompanyApiTransport(client), false));
        CatalogFileImportResult? committed = null;
        var panel = context.RenderComponent<CatalogFileImportPanel>(parameters => parameters
            .Add(component => component.CompanyId, companyId)
            .Add(component => component.OnCommitted, result => committed = result));

        panel.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText(CatalogHandler.Csv, "items.csv", contentType: "text/csv"));
        Button("Preview import").Click();
        panel.WaitForAssertion(() =>
        {
            Assert.Contains("Desk lamp", panel.Markup);
            Assert.Contains("00012", panel.Markup);
            Assert.NotNull(Button("Create drafts (1)"));
        });

        panel.Find("option[value='shopify']").ParentElement!.Change("shopify");
        Assert.DoesNotContain(panel.FindAll("button"), button => button.TextContent.Contains("Create drafts", StringComparison.Ordinal));

        Button("Preview import").Click();
        panel.WaitForAssertion(() => Assert.NotNull(Button("Create drafts (1)")));
        Button("Create drafts (1)").Click();
        panel.WaitForAssertion(() => Assert.Equal(1, committed?.Created));
        Assert.Equal(new[] { "generic", "shopify", "shopify" }, handler.Presets);

        AngleSharp.Dom.IElement Button(string label) =>
            panel.FindAll("button").Single(button => button.TextContent.Trim() == label);
    }

    private sealed class CatalogHandler(Guid companyId) : HttpMessageHandler
    {
        public const string Csv = "SKU,Name\n00012,Desk lamp\n";
        public List<string> Presets { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(companyId.ToString(), request.Headers.GetValues("X-Company-Id").Single());
            var form = Assert.IsType<MultipartFormDataContent>(request.Content);
            var file = Field(form, "file");
            Assert.Equal("items.csv", file.Headers.ContentDisposition!.FileName!.Trim('"'));
            Assert.Equal(Csv, await file.ReadAsStringAsync(ct));
            var options = await Field(form, "options").ReadFromJsonAsync<CatalogFileImportOptions>(ct);
            Assert.Null(options!.NumberCulture);
            Presets.Add(options!.Preset);
            var path = request.RequestUri!.AbsolutePath;
            if (path == $"/api/companies/{companyId:D}/products/file-imports/preview")
            {
                var preview = new CatalogFileImportPreview([], null, [new(0, "SKU"), new(1, "Name")],
                    new Dictionary<string, int> { ["productCode"] = 0, ["name"] = 1 },
                    [new(2, "00012", "00012", "Desk lamp", "product", "quote", null, null, null, "new", [])],
                    [], $"preview-{options.Preset}");
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(preview) };
            }

            Assert.Equal($"/api/companies/{companyId:D}/products/file-imports/commit", path);
            Assert.Equal("preview-shopify", await Field(form, "previewToken").ReadAsStringAsync(ct));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new CatalogFileImportResult(1, 0, [Guid.NewGuid()])) };
        }

        private static HttpContent Field(MultipartFormDataContent form, string name) =>
            form.Single(part => part.Headers.ContentDisposition!.Name!.Trim('"') == name);
    }
}
