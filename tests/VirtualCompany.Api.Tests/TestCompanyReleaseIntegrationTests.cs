using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyReleaseIntegrationTests
{
    [Theory]
    [InlineData(typeof(TestCompanySupplierResetParticipant))]
    [InlineData(typeof(SimulatedBankResetParticipant))]
    [InlineData(typeof(TestCompanyAccountingResetParticipant))]
    [InlineData(typeof(TestCompanyCustomerScenarioResetParticipant))]
    public async Task Missing_R2_owner_blocks_preview_and_confirmation_before_fencing(Type omitted)
    {
        using var factory = new MissingParticipantFactory(omitted);
        var (client, company, _) = await TestCompanyResetTests.SetupAsync(factory);
        using var owner = client;
        var root = TestCompanyResetTests.Root(company);
        var preview = (await owner.GetFromJsonAsync<TestCompanyResetPreviewDto>(root + "/reset-preview"))!;
        Assert.False(preview.Supported);
        Assert.Contains("reset_participant_registration_incomplete", preview.Blockers);
        var saved = (await (await owner.PostAsync(root + "/reset-previews", null)).Content.ReadFromJsonAsync<TestCompanyResetPreviewDto>())!;
        var refused = await owner.PostAsJsonAsync(root + "/resets", new ConfirmTestCompanyResetRequest(saved.PreviewId!.Value, saved.Fingerprint, true));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(0, await factory.ExecuteDbContextAsync(db => db.TestCompanyResetOperations.IgnoreQueryFilters().CountAsync()));
        Assert.Equal("active", await factory.ExecuteDbContextAsync(async db => (await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company)).ExecutionLifecycle));
        Assert.Equal(5, await factory.ExecuteDbContextAsync(db => db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company)));
    }

    [Theory]
    [InlineData("fictional-services/1")]
    [InlineData("fictional-workshop/1")]
    public async Task Combined_registry_is_unique_and_both_templates_restore_with_all_owners_present(string template)
    {
        using var factory = new TestCompanyResetFactory();
        using (var scope = factory.Services.CreateScope())
        {
            var participants = scope.ServiceProvider.GetServices<ITestCompanyResetParticipant>().ToArray();
            Assert.Equal(9, participants.Length);
            Assert.Equal(participants.Length, participants.Select(x => x.Key).Distinct().Count());
            var scenarios = scope.ServiceProvider.GetServices<ITestCompanyScheduledScenario>().ToArray();
            Assert.Equal(5, scenarios.Length);
            Assert.Equal(scenarios.Length, scenarios.Select(x => (x.Identity.Key, x.Identity.Version)).Distinct().Count());
            var verifiers = scope.ServiceProvider.GetServices<ITestCompanyProviderBindingVerifier>().ToArray();
            Assert.Equal(2, verifiers.Length);
            Assert.Equal(verifiers.Length, verifiers.Select(x => x.Provider).Distinct().Count());
            foreach (var service in new[] { typeof(ITestCompanyPopulationDispatcher), typeof(ITestCompanySupplierBillDispatcher),
                typeof(ITestCompanyCustomerInvoiceDispatcher), typeof(ITestCompanyCustomerScenarioDispatcher),
                typeof(ITestCompanyAccountingDispatcher), typeof(ITestCompanyScheduleProcessor), typeof(ITestCompanyResetService) })
                Assert.Single(scope.ServiceProvider.GetServices(service));
        }
        var (client, company, baseline) = await TestCompanyResetTests.SetupAsync(factory, template);
        using var owner = client;
        var preview = await TestCompanyResetTests.SaveAsync(owner, company);
        Assert.Equal(10, preview.Participants.Count); // Nine owners plus actual dependency inventory.
        var result = await TestCompanyResetTests.ConfirmAsync(owner, company, preview);
        Assert.Equal("completed", result.State);
        Assert.Equal(6, result.CompletedStages);
        Assert.Equal(template, result.TemplateVersion);
        Assert.True(await factory.ExecuteDbContextAsync(db => db.TestCompanyRuns.IgnoreQueryFilters().AnyAsync(x => x.Id == baseline.Id)));
    }

    private sealed class MissingParticipantFactory(Type omitted) : TestWebApplicationFactory(
        TimeProvider.System, new Dictionary<string, string?> { ["TestCompanies:CreationEnabled"] = "true" })
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                var descriptor = services.Single(x => x.ServiceType == typeof(ITestCompanyResetParticipant) && x.ImplementationType == omitted);
                services.Remove(descriptor);
            });
        }
    }
}
