using VirtualCompany.Api.Tests;
using VirtualCompany.Infrastructure.Auth;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Contract.Tests;

public sealed class TestCompanyControlsWireContractTests
{
    [Fact]
    public async Task Real_wire_preserves_test_marker_policy_population_and_supplier_setup_and_empty_runs()
    {
        using var factory = new TestWebApplicationFactory(new Dictionary<string, string?> { ["TestCompanies:CreationEnabled"] = "true" });
        using var http = factory.CreateClient();
        http.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.SubjectHeader, "test-controls-wire");
        http.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.EmailHeader, "wire@example.invalid");
        var client = new TestCompanyApiClient(http, new CompanyApiTransport(http), false);
        var created = await client.CreateAsync(new("wire-create", "Wire test company", true));
        Assert.True(created.IsTestCompany);
        var context = await new OnboardingApiClient(http).GetCurrentUserContextAsync(created.CompanyId);
        Assert.True(context!.Memberships.Single(x => x.CompanyId == created.CompanyId).IsTestCompany);
        var profile = await client.ProfileAsync(created.CompanyId); Assert.Equal(created.CompanyId, profile.CompanyId);
        var policy = await client.PolicyAsync(created.CompanyId); Assert.False(policy.EmailReady); Assert.Empty(policy.AvailableConnections!);
        Assert.Empty(await client.RunsAsync(created.CompanyId));
        var run = await client.PopulateAsync(created.CompanyId, new("wire-populate", 73, "small", new(2026, 1, 1), new(2026, 1, 31)));
        Assert.Equal("queued", run.Status); Assert.Equal(4, run.Steps.Count);
        var setup = await client.SupplierSetupAsync(created.CompanyId); Assert.Equal("SEK", setup.Currency); Assert.Empty(setup.Mailboxes);
        Assert.Empty(await client.SupplierRunsAsync(created.CompanyId));
        var invoiceSetup = await client.InvoiceSetupAsync(created.CompanyId);
        Assert.Equal("SEK", invoiceSetup.Currency); Assert.Empty(invoiceSetup.Customers);
        Assert.Empty(await client.InvoiceRunsAsync(created.CompanyId));
        Assert.Empty(await client.FreshOperationsAsync(created.CompanyId));
        var fresh = await client.CreateFreshAsync(created.CompanyId,new("wire-fresh","Fresh wire company","fictional-services/1",73,"small",new(2026,1,1),new(2026,1,31),true));
        Assert.NotEqual(created.CompanyId,fresh.NewCompanyId);Assert.NotNull(fresh.Population);
        Assert.Equal(fresh.NewCompanyId,(await client.ResumeFreshAsync(created.CompanyId,fresh.Id)).NewCompanyId);
        await Assert.ThrowsAsync<TestCompanyApiException>(() => client.GenerateInvoicesAsync(created.CompanyId,
            new("wire-invoices", Guid.NewGuid(), 1, 73, new(2026,1,1), new(2026,1,31), "Fictional service", 1, 100, "generic-exempt", "exempt", "drafts")));
        await Assert.ThrowsAsync<TestCompanyApiException>(() => client.SendSupplierBillsAsync(created.CompanyId,
            new("wire-send", Guid.NewGuid(), Guid.NewGuid(), "Fictional supplier", 1, 1, new(2026, 1, 1), new(2026, 1, 31), "SEK")));
    }
}
