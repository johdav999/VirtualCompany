using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Finance;
using VirtualCompany.Web.Components.Finance;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class XeroInvoiceExportPanelTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_admin_can_request_export_of_the_displayed_saved_draft(bool isAdmin)
    {
        var company = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var handler = new ExportHandler(company, draft);
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.Services.AddSingleton(new FinanceApiClient(new HttpClient(handler) { BaseAddress = new("http://localhost/") }));
        var panel = context.RenderComponent<XeroInvoiceExportPanel>(p => p.Add(x => x.CompanyId, company)
            .Add(x => x.DraftId, draft).Add(x => x.ResultHash, "saved-version").Add(x => x.CanManage, isAdmin));
        if (!isAdmin)
        {
            panel.WaitForAssertion(() => Assert.Empty(panel.FindAll("input")));
            Assert.Empty(panel.FindAll("button"));
            Assert.Null(handler.Approval);
            return;
        }

        panel.WaitForElement("input");
        Assert.True(panel.Find("button").HasAttribute("disabled"));
        panel.FindAll("input")[0].Input(contact.ToString());
        panel.FindAll("input")[1].Input("200");
        panel.Find("button").Click();
        panel.WaitForAssertion(() => Assert.Contains("Awaiting export approval", panel.Markup));
        Assert.Equal(new XeroInvoiceExportRequest(contact, "200", "saved-version"), handler.Approval);
        Assert.Contains("approvalId=", panel.Find("a").GetAttribute("href"));
    }

    private sealed class ExportHandler(Guid company, Guid draft) : HttpMessageHandler
    {
        public XeroInvoiceExportRequest? Approval { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var root = $"/api/companies/{company}/finance/integrations/xero";
            Assert.Equal(company.ToString(), request.Headers.GetValues("X-Company-Id").Single());
            if (request.RequestUri!.AbsolutePath == $"{root}/status")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { providerKey = "xero", isConnected = true }) };
            Assert.Equal($"{root}/invoice-drafts/{draft}/export", request.RequestUri.AbsolutePath);
            if (request.Method == HttpMethod.Get) return new(HttpStatusCode.NotFound);
            Assert.Equal(HttpMethod.Post, request.Method);
            Approval = await request.Content!.ReadFromJsonAsync<XeroInvoiceExportRequest>(ct);
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new XeroInvoiceExportStatus(Guid.NewGuid(), Guid.NewGuid(), "awaiting_approval", null, null))
            };
        }
    }
}
