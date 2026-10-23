using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyTemplateTests
{
    [Fact]
    public async Task Population_selects_current_generation_and_stale_worker_cannot_execute_it()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory); using var owner = client;
        await factory.SeedAsync(async db => {
            var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.CompanyId);
            db.Entry(profile).Property(x => x.ExecutionGeneration).CurrentValue = 2;
            await db.SaveChangesAsync();
        });
        var request = TestCompanyPopulationTests.Request() with { TemplateVersion = "fictional-workshop/1" };
        var run = await TestCompanyPopulationTests.QueueAsync(owner, company.CompanyId, request);
        Assert.Equal(2, run.ExecutionGeneration);
        await factory.ExecuteScopeAsync(async scope => {
            var error = await Assert.ThrowsAsync<TestCompanyException>(() => scope.ServiceProvider.GetRequiredService<ITestCompanyPopulationDispatcher>()
                .ProcessAsync(new(company.CompanyId, run.Id, "finance_setup"), default));
            Assert.Equal("test_company_stale_generation", error.Code);
        });
        await TestCompanyPopulationTests.DrainAsync(factory, owner, run);
        Assert.Equal(run.Id, (await TestCompanyPopulationTests.QueueAsync(owner, company.CompanyId, request)).Id);
        await factory.SeedAsync(async db => {
            var cash = await db.FinanceAccounts.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.CompanyId && x.Code == "1000");
            Assert.Equal(new TestCompanyTemplateRegistry().Resolve(request.TemplateVersion).Id(company.CompanyId, 2, "account:1000"), cash.Id);
        });
    }

    [Theory]
    [InlineData("fictional-services/1", "small", 2, 2, 5, 42000, 30)]
    [InlineData("fictional-services/1", "medium", 5, 3, 20, 42000, 30)]
    [InlineData("fictional-services/1", "large", 10, 5, 50, 42000, 30)]
    [InlineData("fictional-workshop/1", "small", 3, 2, 8, 18000, 14)]
    [InlineData("fictional-workshop/1", "medium", 8, 4, 24, 18000, 14)]
    [InlineData("fictional-workshop/1", "large", 16, 6, 60, 18000, 14)]
    public async Task Templates_execute_all_sizes_with_reproducible_values_and_isolated_records(string version, string size,
        int customers, int suppliers, int history, int cash, int days)
    {
        using var factory = new TestCompanyPolicyFactory();
        var (first, one) = await TestCompanyPolicyTests.CreateAsync(factory, "template-one");
        var (second, two) = await TestCompanyPolicyTests.CreateAsync(factory, "template-two");
        using var c1 = first; using var c2 = second;
        var request = TestCompanyPopulationTests.Request() with { TemplateVersion = version, Size = size };
        var run1 = await TestCompanyPopulationTests.QueueAsync(c1, one.CompanyId, request);
        var run2 = await TestCompanyPopulationTests.QueueAsync(c2, two.CompanyId, request);
        Assert.Equal(new TestCompanyTemplateRegistry().Resolve(version).Identity.DefinitionHash, run1.DefinitionHash);
        await TestCompanyPopulationTests.DrainAsync(factory, c1, run1);
        await TestCompanyPopulationTests.DrainAsync(factory, c2, run2);
        Assert.Equal(run1.Id, (await TestCompanyPopulationTests.QueueAsync(c1, one.CompanyId, request)).Id);
        await factory.SeedAsync(async db =>
        {
            var invoices = await db.FinanceInvoices.IgnoreQueryFilters().OrderBy(x => x.InvoiceNumber).ToListAsync();
            Assert.Equal(history, invoices.Count(x => x.CompanyId == one.CompanyId));
            Assert.Equal(invoices.Where(x => x.CompanyId == one.CompanyId).Select(x => (x.InvoiceNumber, x.Amount, x.IssuedUtc, x.DueUtc)),
                invoices.Where(x => x.CompanyId == two.CompanyId).Select(x => (x.InvoiceNumber, x.Amount, x.IssuedUtc, x.DueUtc)));
            Assert.Equal(history * 2, invoices.Select(x => x.Id).Distinct().Count());
            Assert.All(invoices, x =>
            {
                Assert.Equal(days, (x.DueUtc - x.IssuedUtc).Days);
                Assert.True(TestCompanyHistoricalInvoicePolicy.IsUnchangedCompletedSample(x));
                Assert.Empty(x.Allocations);
            });
            var provenance = await db.TestCompanyRunRecords.IgnoreQueryFilters()
                .Where(x => x.RecordType == "finance_invoice").ToListAsync();
            Assert.All(invoices, invoice => Assert.Contains(provenance, record =>
                record.CompanyId == invoice.CompanyId && record.RecordId == invoice.Id &&
                record.Purpose == TestCompanyHistoricalInvoicePolicy.CompletedPurpose));
            Assert.Empty(await db.PaymentAllocations.IgnoreQueryFilters().ToListAsync());
            Assert.Equal(customers + suppliers, await db.FinanceCounterparties.IgnoreQueryFilters().CountAsync(x => x.CompanyId == one.CompanyId));
            var accounts = await db.FinanceAccounts.IgnoreQueryFilters().Where(x => x.CompanyId == one.CompanyId).ToListAsync();
            Assert.Equal(0m, accounts.Sum(x => x.OpeningBalance));
            Assert.Equal(cash, accounts.Single(x => x.Code == "1000").OpeningBalance);
            var movements = await db.FinanceTransactions.IgnoreQueryFilters().Where(x => x.CompanyId == one.CompanyId).Select(x => x.Amount).ToListAsync();
            var cashAccountId = accounts.Single(a => a.Code == "1000").Id;
            var closing = await db.FinanceBalances.IgnoreQueryFilters().Where(x => x.CompanyId == one.CompanyId && x.AccountId == cashAccountId).OrderByDescending(x => x.AsOfUtc).FirstAsync();
            Assert.Equal(cash + movements.Sum(), closing.Amount);
        });
    }

    [Fact]
    public async Task Catalogue_is_owner_only_pure_and_reports_real_scenario_prerequisites()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory);
        using var owner = client;
        var root = TestCompanyPopulationTests.Root(company.CompanyId);
        var before = await factory.ExecuteDbContextAsync(db => db.AuditEvents.IgnoreQueryFilters().CountAsync());
        var definitions = await owner.GetFromJsonAsync<TestCompanyTemplateDto[]>(root + "/templates");
        Assert.Equal(2, definitions!.Length);
        Assert.All(definitions, d => { Assert.Equal(3, d.Sizes.Count); Assert.Equal(64, d.Identity.DefinitionHash.Length); Assert.All(d.Scenarios, s => { Assert.True(s.Implemented); Assert.False(s.Ready); }); });
        Assert.Equal(before, await factory.ExecuteDbContextAsync(db => db.AuditEvents.IgnoreQueryFilters().CountAsync()));
        Assert.Equal(0, await factory.ExecuteDbContextAsync(db => db.TestCompanyRuns.IgnoreQueryFilters().CountAsync()));
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(root + "/populate", TestCompanyPopulationTests.Request() with { TemplateVersion = "fictional-workshop/2" })).StatusCode);
        Assert.Equal(0, await factory.ExecuteDbContextAsync(db => db.TestCompanyExecutionAttempts.IgnoreQueryFilters().CountAsync()));
        var (foreign, _) = await TestCompanyPolicyTests.CreateAsync(factory, "template-foreign"); using var other = foreign;
        other.DefaultRequestHeaders.Remove("X-Company-Id"); other.DefaultRequestHeaders.Add("X-Company-Id", company.CompanyId.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(root + "/templates")).StatusCode);
        await factory.SeedAsync(async db => { var actor = await db.Users.SingleAsync(x => x.AuthSubject == "template-foreign"); db.CompanyMemberships.Add(new(Guid.NewGuid(), company.CompanyId, actor.Id, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active)); await db.SaveChangesAsync(); });
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(root + "/templates")).StatusCode);
    }

    [Fact]
    public async Task Workshop_fresh_recovery_pins_template_and_additional_history_rejects_changed_baseline()
    {
        using var factory = new SupplierBillFactory(); var (client, source) = await TestCompanyFreshTests.SetupAsync(factory); using var owner = client;
        var request = TestCompanyFreshTests.Request() with { TemplateVersion = "fictional-workshop/1" };
        var operation = await TestCompanyFreshTests.CreateAsync(owner, source, request);
        Assert.Equal(operation.DefinitionHash, operation.Population!.DefinitionHash);
        using var target = TestCompanyFreshTests.TargetClient(factory, operation.NewCompanyId!.Value);
        await TestCompanyPopulationTests.DrainAsync(factory, target, operation.Population);
        Assert.Equal(operation.NewCompanyId, (await TestCompanyFreshTests.CreateAsync(owner, source, request)).NewCompanyId);
        var additional = TestCompanyPopulationTests.Request("workshop-additional") with { TemplateVersion = request.TemplateVersion,
            AdditionalPopulation = true, StartDate = new(2026, 2, 1), EndDate = new(2026, 2, 28) };
        var extra = await TestCompanyPopulationTests.QueueAsync(target, operation.NewCompanyId.Value, additional);
        await TestCompanyPopulationTests.DrainAsync(factory, target, extra);
        var changed = additional with { IdempotencyKey = "changed-template", TemplateVersion = "fictional-services/1", StartDate = new(2026, 3, 1), EndDate = new(2026, 3, 31) };
        Assert.Equal(HttpStatusCode.Conflict, (await target.PostAsJsonAsync(TestCompanyPopulationTests.Root(operation.NewCompanyId.Value) + "/populate", changed)).StatusCode);
        await factory.SeedAsync(async db => { var baseline = await db.TestCompanyRuns.IgnoreQueryFilters().SingleAsync(x => x.Id == operation.Population.Id); db.Entry(baseline).Property(x => x.DefinitionHash).CurrentValue = new string('0', 64); await db.SaveChangesAsync(); });
        Assert.Equal(HttpStatusCode.Conflict, (await target.PostAsJsonAsync(TestCompanyPopulationTests.Root(operation.NewCompanyId.Value) + "/populate", changed with { TemplateVersion = request.TemplateVersion })).StatusCode);
    }

    [Fact]
    public async Task Restoration_requires_durable_coordinator_grant_and_recovers_same_current_generation_baseline()
    {
        using var factory = new TestCompanyPolicyFactory(); var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "restore-owner"); using var owner = client;
        var version = new TestCompanyTemplateRegistry().Resolve("fictional-workshop/1");
        var baselineId = Guid.NewGuid(); var resetId = Guid.NewGuid(); var actor = Guid.Empty;
        await factory.SeedAsync(async db =>
        {
            actor = (await db.Users.SingleAsync(x => x.AuthSubject == "restore-owner")).Id;
            // A disposable post-cleanup checkpoint supplied by the future owning reset coordinator.
            var p = TestCompanyPopulationTests.Request() with { TemplateVersion = version.Version };
            var baseline = new TestCompanyRun(baselineId, company.CompanyId, "population", version.Version, p.IdempotencyKey,
                new string('1', 64), JsonSerializer.Serialize(p, new JsonSerializerOptions(JsonSerializerDefaults.Web)), actor, true, "SEK");
            baseline.PinDefinition(version.Identity.DefinitionHash); baseline.SetStatus("completed"); db.TestCompanyRuns.Add(baseline);
            var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.CompanyId);
            db.Entry(profile).Property(x => x.ExecutionGeneration).CurrentValue = 1;
            var reset = new TestCompanyRun(resetId, company.CompanyId, "reset", version.Version, "reset", new string('2', 64), "{}", actor, false, "SEK");
            reset.BindGeneration(1); reset.PinDefinition(version.Identity.DefinitionHash); reset.SetStatus("running");
            var eligible = new TestCompanyRunStep(company.CompanyId, resetId, "eligibility", 0); eligible.Complete(); reset.Steps.Add(eligible);
            reset.Steps.Add(new(company.CompanyId, resetId, "remove_managed_data", 1));
            var restore = new TestCompanyRunStep(company.CompanyId, resetId, "template_restore", 2);
            restore.Records.Add(new(company.CompanyId, resetId, restore.Key, "population_run", baselineId, "template_baseline")); reset.Steps.Add(restore);
            db.TestCompanyRuns.Add(reset); await db.SaveChangesAsync();
        });
        // Application service calls need the same authenticated user as the owning request.
        using var scope = factory.Services.CreateScope();
        // Use the factory's request identity seam through a normal HTTP call to initialise user only;
        // direct scoped calls establish current user via the same test header context below.
        var accessor = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[] {
            new System.Security.Claims.Claim(CurrentUserClaimTypes.UserId, actor.ToString()),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, "restore-owner"),
            new System.Security.Claims.Claim("sub", "restore-owner"),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, "restore-owner@example.invalid") }, "dev-header"));
        accessor.HttpContext = context;
        using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company.CompanyId);
        var participant = scope.ServiceProvider.GetServices<ITestCompanyResetParticipant>().Single(x => x.Key == "template_population");
        var envelope = new TestCompanyExecutionEnvelope(company.CompanyId, 1, actor, "restore:" + resetId);
        await Assert.ThrowsAsync<TestCompanyException>(() => participant.RestoreAsync(envelope, resetId, "template_restore", default));
        Assert.Equal(0, await factory.ExecuteDbContextAsync(db => db.FinanceAccounts.IgnoreQueryFilters().CountAsync()));
        await factory.SeedAsync(async db => { (await db.TestCompanyRunSteps.IgnoreQueryFilters().SingleAsync(x => x.RunId == resetId && x.Key == "remove_managed_data")).Complete(); await db.SaveChangesAsync(); });
        await participant.RestoreAsync(envelope, resetId, "template_restore", default);
        await participant.RecoverAsync(envelope, resetId, "template_restore", default);
        await factory.SeedAsync(async db => {
            var runs = await db.TestCompanyRuns.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId && x.IsBaseline).ToListAsync();
            Assert.Equal(2, runs.Count); Assert.Equal("completed", runs.Single(x => x.ExecutionGeneration == 1).Status);
            Assert.Equal(version.Id(company.CompanyId, 1, "account:1000"), (await db.FinanceAccounts.IgnoreQueryFilters().SingleAsync(x => x.Code == "1000")).Id);
            Assert.Equal(8, await db.FinanceInvoices.IgnoreQueryFilters().CountAsync());
        });
        await Assert.ThrowsAsync<TestCompanyException>(() => participant.RestoreAsync(envelope with { Generation = 0 }, resetId, "template_restore", default));
        accessor.HttpContext = null;
    }
}
