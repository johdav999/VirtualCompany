using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyPopulationTests
{
    internal static PopulateTestCompanyRequest Request(string key = "population-1") => new(key, 73, "small", new(2026, 1, 1), new(2026, 1, 31));
    internal static string Root(Guid id) => $"/api/test-companies/{id}";
    internal static async Task<TestCompanyRunDto> QueueAsync(HttpClient client, Guid companyId, PopulateTestCompanyRequest? request = null)
    {
        var response = await client.PostAsJsonAsync(Root(companyId) + "/populate", request ?? Request());
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TestCompanyRunDto>())!;
    }
    internal static async Task DrainAsync(TestWebApplicationFactory factory, HttpClient client, TestCompanyRunDto run)
    {
        for (var i = 0; i < 12; i++)
        {
            await factory.ExecuteScopeAsync(async scope => { await scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(CancellationToken.None); });
            var state = await client.GetFromJsonAsync<TestCompanyRunDto>(Root(run.CompanyId) + $"/runs/{run.Id}");
            if (state!.Status == "completed") return;
            Assert.True(state.Status != "failed", JsonSerializer.Serialize(state));
        }
        Assert.Fail("Population did not finish within its bounded number of worker dispatches.");
    }

    [Fact]
    public async Task An_invoice_number_that_looks_like_a_fixture_is_not_historical_without_population_provenance()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory);
        using (client)
        {
            var run = await QueueAsync(client, company.CompanyId); await DrainAsync(factory, client, run);
            var invoiceId = Guid.NewGuid();
            await factory.SeedAsync(async db =>
            {
                var customer = await db.FinanceCounterparties.IgnoreQueryFilters().FirstAsync(x => x.CompanyId == company.CompanyId && x.CounterpartyType == "customer");
                db.FinanceInvoices.Add(new FinanceInvoice(invoiceId, company.CompanyId, customer.Id, "FIX-I-USER-CREATED", DateTime.UtcNow,
                    DateTime.UtcNow.AddDays(30), 100m, "SEK", "draft"));
            });
            var detail = await client.GetFromJsonAsync<JsonElement>($"/internal/companies/{company.CompanyId}/finance/invoices/{invoiceId}");
            Assert.False(detail.GetProperty("isHistoricalTestSample").GetBoolean());
            Assert.Equal("draft", detail.GetProperty("status").GetString());
            var rows = await client.GetFromJsonAsync<JsonElement>($"/internal/companies/{company.CompanyId}/finance/invoices?limit=100");
            Assert.False(rows.EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == invoiceId).GetProperty("isHistoricalTestSample").GetBoolean());
        }
    }

    [Fact]
    public async Task Real_outbox_populates_ordinary_records_and_reads_are_pure()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory);
        using (client)
        {
            var run = await QueueAsync(client, company.CompanyId);
            Assert.Equal("queued", run.Status); Assert.Equal(4, run.Steps.Count);
            await client.GetAsync(Root(company.CompanyId) + "/runs");
            var uninitialized = await client.GetAsync($"/internal/companies/{company.CompanyId}/finance/invoices?limit=100");
            Assert.Equal(HttpStatusCode.Conflict, uninitialized.StatusCode);
            var problem = await uninitialized.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(problem.GetProperty("canTriggerSeed").GetBoolean()); Assert.False(problem.GetProperty("seedRequested").GetBoolean());
            await factory.SeedAsync(async db => Assert.Empty(await db.FinanceAccounts.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync()));
            await DrainAsync(factory, client, run);
            var complete = (await client.GetFromJsonAsync<TestCompanyRunDto>(Root(company.CompanyId) + $"/runs/{run.Id}"))!;
            Assert.All(complete.Steps, s => { Assert.Equal("completed", s.Status); Assert.Equal(1, s.Attempts); Assert.NotEmpty(s.Records); });
            Assert.Contains(complete.SetupRequirements, x => x.Contains("no real organisation"));
            await factory.SeedAsync(async db =>
            {
                var accounts = await db.FinanceAccounts.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync();
                Assert.Equal(6, accounts.Count); Assert.Equal(0, accounts.Sum(x => x.OpeningBalance));
                Assert.Equal(4, await db.FinanceCounterparties.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
                Assert.Equal(2, await db.CustomerBillingProfiles.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
                var invoices = await db.FinanceInvoices.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync();
                Assert.Equal(5, invoices.Count); Assert.All(invoices, x =>
                {
                    Assert.Equal("paid", x.Status); Assert.Equal("booked", x.PostingStatus); Assert.Equal("paid", x.SettlementStatus);
                    Assert.Equal(x.Amount, x.PaidAmount); Assert.Equal("not_due", x.DueStatus);
                });
                Assert.Equal(5, await db.FinanceBills.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
                var cash = accounts.Single(x => x.Code == "1000");
                var movements = await db.FinanceTransactions.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).Select(x => x.Amount).ToListAsync();
                var balances = await db.FinanceBalances.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId && x.AccountId == cash.Id).OrderBy(x => x.AsOfUtc).ToListAsync();
                Assert.Equal(42000m + movements.Sum(), balances.Last().Amount);
                var identity = await db.CompanyStatutoryProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.CompanyId);
                Assert.Null(identity.SwedishOrganisationNumber); Assert.False(identity.IsUserAttested);
                Assert.Equal("incomplete", (await db.AccountingConfigurations.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.CompanyId)).SetupState);
                Assert.Single(await db.StatutoryDocumentSeries.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync());
                Assert.DoesNotContain(await db.CompanyOutboxMessages.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).Select(x => x.Topic).ToListAsync(), x => x.Contains("email_delivery") || x.Contains("payment_batch"));
            });
            foreach (var (path, count) in new[] { ("customers", 2), ("suppliers", 2), ("invoices", 5), ("bills", 5), ("accounting/accounts", 6) })
            {
                var response = await client.GetAsync($"/internal/companies/{company.CompanyId}/finance/{path}?limit=100");
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
                var rows = await response.Content.ReadFromJsonAsync<JsonElement>(); Assert.Equal(count, rows.GetArrayLength());
                if (path == "invoices")
                {
                    foreach (var invoice in rows.EnumerateArray())
                    {
                        Assert.True(invoice.GetProperty("isHistoricalTestSample").GetBoolean());
                        Assert.Equal(0m, invoice.GetProperty("paymentContext").GetProperty("remainingAmount").GetDecimal());
                    }
                    var detail = await client.GetFromJsonAsync<JsonElement>($"/internal/companies/{company.CompanyId}/finance/invoices/{rows[0].GetProperty("id").GetGuid()}");
                    Assert.True(detail.GetProperty("isHistoricalTestSample").GetBoolean());
                }
            }
            var customerId = TestCompanyPopulationTemplateV1.Id(company.CompanyId, "customer:0");
            var billing = await client.GetAsync($"/internal/companies/{company.CompanyId}/finance/customers/{customerId}/billing-profile");
            Assert.True(billing.IsSuccessStatusCode, await billing.Content.ReadAsStringAsync());
            var docId = TestCompanyPopulationTemplateV1.Id(company.CompanyId, "product-catalog");
            var document = await client.GetAsync($"/api/companies/{company.CompanyId}/documents/{docId}");
            Assert.True(document.IsSuccessStatusCode, await document.Content.ReadAsStringAsync());
            await factory.ExecuteScopeAsync(async scope =>
            {
                var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
                var doc = await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().SingleAsync(x => x.Id == docId);
                await using var stream = await scope.ServiceProvider.GetRequiredService<ICompanyDocumentStorage>().OpenReadAsync(doc.StorageKey, CancellationToken.None);
                var text = await new StreamReader(stream).ReadToEndAsync(); Assert.Contains("Fictional service 03", text);
            });
            Assert.Equal(run.Id, (await QueueAsync(client, company.CompanyId)).Id);
            var replacement = await client.PostAsJsonAsync($"/internal/companies/{company.CompanyId}/finance/manual-seed", new { mode = "replace", confirmReplace = true });
            Assert.Equal(HttpStatusCode.Forbidden, replacement.StatusCode);
            await factory.ExecuteScopeAsync(async scope =>
            {
                var seed = scope.ServiceProvider.GetRequiredService<IFinanceSeedBootstrapService>();
                await Assert.ThrowsAsync<TestCompanyException>(() => seed.GenerateAsync(new(company.CompanyId, 42, ReplaceExisting: true), CancellationToken.None));
            });
            await factory.SeedAsync(async db => Assert.Equal(5, await db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId)));
            var staleSeedId = Guid.NewGuid();
            await factory.SeedAsync(async db =>
            {
                db.BackgroundExecutions.Add(new BackgroundExecution(staleSeedId, company.CompanyId, BackgroundExecutionType.FinanceSeed,
                    "finance_seed", company.CompanyId.ToString("D"), "stale-seed", $"stale-finance-seed:{company.CompanyId:N}", maxAttempts: 5));
                await db.SaveChangesAsync();
            });
            await factory.ExecuteScopeAsync(async scope => { await scope.ServiceProvider.GetRequiredService<IFinanceSeedJobRunner>().RunDueAsync(CancellationToken.None); });
            await factory.SeedAsync(async db =>
            {
                Assert.Equal(FinanceSeedingState.Seeded, (await db.Companies.SingleAsync(x => x.Id == company.CompanyId)).FinanceSeedStatus);
                Assert.Equal(5, await db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
                Assert.Equal(BackgroundExecutionStatus.Failed, (await db.BackgroundExecutions.IgnoreQueryFilters().SingleAsync(x => x.Id == staleSeedId)).Status);
            });
        }
    }

    [Fact]
    public async Task Conflicts_invalid_inputs_and_baseline_rejections_precede_business_mutation()
    {
        using var factory = new TestCompanyPolicyFactory(); var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory);
        using (client)
        {
            foreach (var invalid in new[] { Request() with { Size = "huge" }, Request() with { EndDate = new(2025, 1, 1) }, Request() with { TemplateVersion = "unknown" }, Request() with { IdempotencyKey = "" } })
                Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root(company.CompanyId) + "/populate", invalid)).StatusCode);
            var run = await QueueAsync(client, company.CompanyId);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Root(company.CompanyId) + "/populate", Request() with { Seed = 99 })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Root(company.CompanyId) + "/populate", Request("another-key"))).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Root(company.CompanyId) + "/populate", Request("additional") with { AdditionalPopulation = true })).StatusCode);
            await factory.SeedAsync(async db => Assert.Empty(await db.FinanceAccounts.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync()));
        }
        using var other = new TestCompanyPolicyFactory(); var (second, c2) = await TestCompanyPolicyTests.CreateAsync(other);
        using (second)
        {
            var accountId = Guid.NewGuid();
            await other.SeedAsync(async db => { db.FinanceAccounts.Add(new(accountId, c2.CompanyId, "MANUAL", "Manual cash", "asset", "SEK", 123m, DateTime.UtcNow)); await db.SaveChangesAsync(); });
            Assert.Equal(HttpStatusCode.Conflict, (await second.PostAsJsonAsync(Root(c2.CompanyId) + "/populate", Request())).StatusCode);
            await other.SeedAsync(async db => { Assert.Equal(123m, (await db.FinanceAccounts.IgnoreQueryFilters().SingleAsync(x => x.Id == accountId)).OpeningBalance); Assert.Empty(await db.TestCompanyRuns.IgnoreQueryFilters().ToListAsync()); });
        }
    }

    [Fact]
    public async Task Additional_history_reuses_baseline_and_preserves_manual_master_data()
    {
        using var factory = new TestCompanyPolicyFactory(); var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory);
        using (client)
        {
            var manual = Guid.NewGuid();
            await factory.SeedAsync(async db => { db.FinanceCounterparties.Add(new(manual, company.CompanyId, "Manual customer", "customer")); await db.SaveChangesAsync(); });
            var initial = await QueueAsync(client, company.CompanyId); await DrainAsync(factory, client, initial);
            var future = Guid.NewGuid();
            await factory.SeedAsync(async db =>
            {
                var account = TestCompanyPopulationTemplateV1.Id(company.CompanyId, "account:1000");
                db.FinanceTransactions.Add(new FinanceTransaction(future, company.CompanyId, account, manual, null, null,
                    new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc), "consulting_revenue", 555m, "SEK", "Manual future receipt", "manual-future"));
                await db.SaveChangesAsync();
            });
            var extra = Request("additional") with { AdditionalPopulation = true, StartDate = new(2026, 2, 1), EndDate = new(2026, 2, 28) };
            var run = await QueueAsync(client, company.CompanyId, extra); Assert.Single(run.Steps); await DrainAsync(factory, client, run);
            await factory.SeedAsync(async db =>
            {
                Assert.Equal(6, await db.FinanceAccounts.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
                Assert.Equal(42000m, (await db.FinanceAccounts.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.CompanyId && x.Code == "1000")).OpeningBalance);
                Assert.Equal(10, await db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
                Assert.Equal("Manual customer", (await db.FinanceCounterparties.IgnoreQueryFilters().SingleAsync(x => x.Id == manual)).Name);
                Assert.Equal(555m, (await db.FinanceTransactions.IgnoreQueryFilters().SingleAsync(x => x.Id == future)).Amount);
                var cashId = TestCompanyPopulationTemplateV1.Id(company.CompanyId, "account:1000");
                var closing = await db.FinanceBalances.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId && x.AccountId == cashId).OrderByDescending(x => x.AsOfUtc).FirstAsync();
                var movements = await db.FinanceTransactions.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId && x.TransactionUtc <= closing.AsOfUtc).Select(x => x.Amount).ToListAsync();
                Assert.Equal(42000m + movements.Sum(), closing.Amount);
            });
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Root(company.CompanyId) + "/populate", extra with { IdempotencyKey = "overlap" })).StatusCode);
        }
    }

    [Fact]
    public async Task Equivalent_inputs_are_reproducible_with_company_isolated_ids_and_cross_company_reads_denied()
    {
        using var factory = new TestCompanyPolicyFactory(); var (one, c1) = await TestCompanyPolicyTests.CreateAsync(factory, "population-one");
        var (two, c2) = await TestCompanyPolicyTests.CreateAsync(factory, "population-two");
        using (one) using (two)
        {
            var first = await QueueAsync(one, c1.CompanyId); var second = await QueueAsync(two, c2.CompanyId);
            await DrainAsync(factory, one, first); await DrainAsync(factory, two, second);
            await factory.SeedAsync(async db =>
            {
                var invoices = await db.FinanceInvoices.IgnoreQueryFilters().OrderBy(x => x.InvoiceNumber).ToListAsync();
                Assert.Equal(invoices.Where(x => x.CompanyId == c1.CompanyId).Select(x => (x.InvoiceNumber, x.Amount, x.IssuedUtc)),
                    invoices.Where(x => x.CompanyId == c2.CompanyId).Select(x => (x.InvoiceNumber, x.Amount, x.IssuedUtc)));
                Assert.Equal(10, invoices.Select(x => x.Id).Distinct().Count());
            });
            Assert.Equal(HttpStatusCode.NotFound, (await two.GetAsync(Root(c2.CompanyId) + $"/runs/{first.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await two.GetAsync(Root(c2.CompanyId) + $"/runs/{first.Id}/steps")).StatusCode);
            one.DefaultRequestHeaders.Remove("X-Company-Id"); one.DefaultRequestHeaders.Add("X-Company-Id", c2.CompanyId.ToString());
            Assert.Equal(HttpStatusCode.Forbidden, (await one.GetAsync(Root(c2.CompanyId) + "/runs")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await one.PostAsJsonAsync(Root(c2.CompanyId) + "/populate", Request())).StatusCode);
        }
    }

    [Fact]
    public async Task Storage_failure_is_visible_then_retried_without_repeating_completed_steps()
    {
        using var factory = new TestCompanyPolicyFactory(); var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory);
        using (client)
        {
            var run = await QueueAsync(client, company.CompanyId);
            await DispatchAsync(factory); await DispatchAsync(factory);
            factory.DocumentStorage.FailNext(); await DispatchAsync(factory);
            var failed = (await client.GetFromJsonAsync<TestCompanyRunDto>(Root(company.CompanyId) + $"/runs/{run.Id}"))!;
            var step = failed.Steps.Single(x => x.Key == "product_catalog");
            Assert.Equal("retry_scheduled", step.Status); Assert.Equal("outbox_retry", step.WaitingCondition); Assert.Equal(1, step.Attempts);
            Assert.Empty(step.Records); Assert.NotNull(step.FailureCode);
            await DrainAsync(factory, client, run);
            var done = (await client.GetFromJsonAsync<TestCompanyRunDto>(Root(company.CompanyId) + $"/runs/{run.Id}"))!;
            Assert.Equal(2, done.Steps.Single(x => x.Key == "product_catalog").Attempts);
            Assert.Equal(1, done.Steps.Single(x => x.Key == "finance_setup").Attempts);
        }
    }

    [Fact]
    public async Task Bounded_storage_failures_stop_with_truthful_run_and_waiting_step()
    {
        using var factory = new TestCompanyPolicyFactory(); var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory);
        using (client)
        {
            var run = await QueueAsync(client, company.CompanyId); factory.DocumentStorage.FailNext(20);
            for (var i = 0; i < 8; i++) await DispatchAsync(factory);
            var failed = (await client.GetFromJsonAsync<TestCompanyRunDto>(Root(company.CompanyId) + $"/runs/{run.Id}"))!;
            Assert.Equal("failed", failed.Status);
            Assert.Equal(5, failed.Steps.Single(x => x.Key == "product_catalog").Attempts);
            Assert.Equal("operator_review", failed.Steps.Single(x => x.Key == "product_catalog").WaitingCondition);
            Assert.Equal("previous_step", failed.Steps.Single(x => x.Key == "history").WaitingCondition);
            await factory.SeedAsync(async db => Assert.Empty(await db.FinanceInvoices.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync()));
            Assert.Equal(run.Id, (await QueueAsync(client, company.CompanyId)).Id);
        }
    }

    [Fact]
    public async Task Cancellation_after_history_save_rolls_back_business_and_next_enqueue_and_new_worker_recovers()
    {
        var fault = new CancelAfterPopulationSave();
        using var factory = new TestWebApplicationFactory(TimeProvider.System,
            new Dictionary<string, string?> { ["TestCompanies:CreationEnabled"] = "true" }, dbInterceptors: [fault]);
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory);
        using (client)
        {
            var run = await QueueAsync(client, company.CompanyId);
            await DispatchAsync(factory); await DispatchAsync(factory); await DispatchAsync(factory);
            await Assert.ThrowsAsync<OperationCanceledException>(() => factory.ExecuteScopeAsync(async scope =>
            {
                await scope.ServiceProvider.GetRequiredService<ITestCompanyPopulationDispatcher>().ProcessAsync(new(company.CompanyId, run.Id, "history"), CancellationToken.None);
            }));
            await factory.SeedAsync(async db =>
            {
                Assert.Empty(await db.FinanceInvoices.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync());
                Assert.Empty(await db.TestCompanyRunRecords.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId && x.StepKey == "history").ToListAsync());
                Assert.Null((await db.TestCompanyRuns.IgnoreQueryFilters().SingleAsync(x => x.Id == run.Id)).CompletedUtc);
                Assert.Equal("running", (await db.TestCompanyRunSteps.IgnoreQueryFilters().SingleAsync(x => x.RunId == run.Id && x.Key == "history")).Status);
            });
            await DrainAsync(factory, client, run);
            var done = (await client.GetFromJsonAsync<TestCompanyRunDto>(Root(company.CompanyId) + $"/runs/{run.Id}"))!;
            Assert.Equal(2, done.Steps.Single(x => x.Key == "history").Attempts);
        }
    }

    internal static Task DispatchAsync(TestWebApplicationFactory factory) => factory.ExecuteScopeAsync(async scope =>
    { await scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(CancellationToken.None); });

    [Theory]
    [InlineData("medium", 5, 3, 20)]
    [InlineData("large", 10, 5, 50)]
    public async Task Supported_sizes_persist_the_bounded_dataset_and_explicit_date_window(string size, int customers, int suppliers, int history)
    {
        using var factory = new TestCompanyPolicyFactory(); var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory);
        using (client)
        {
            var p = Request() with { Size = size, Seed = int.MinValue, StartDate = new(2025, 12, 20), EndDate = new(2026, 1, 1) };
            var run = await QueueAsync(client, company.CompanyId, p); await DrainAsync(factory, client, run);
            await factory.SeedAsync(async db =>
            {
                Assert.Equal(customers, await db.FinanceCounterparties.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId && x.CounterpartyType == "customer"));
                Assert.Equal(suppliers, await db.FinanceCounterparties.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId && x.CounterpartyType == "supplier"));
                var rows = await db.FinanceInvoices.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync();
                Assert.Equal(history, rows.Count); Assert.Equal(p.StartDate, DateOnly.FromDateTime(rows.Min(x => x.IssuedUtc))); Assert.Equal(p.EndDate, DateOnly.FromDateTime(rows.Max(x => x.IssuedUtc)));
                Assert.Equal(2, await db.FiscalPeriods.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
            });
        }
    }

    [Fact]
    public async Task Anonymous_and_active_non_owner_members_cannot_populate_or_inspect_runs()
    {
        using var factory = new TestCompanyPolicyFactory(); var (owner, company) = await TestCompanyPolicyTests.CreateAsync(factory, "population-owner");
        var (viewer, _) = await TestCompanyPolicyTests.CreateAsync(factory, "population-viewer");
        using (owner) using (viewer) using (var anonymous = factory.CreateClient())
        {
            var run = await QueueAsync(owner, company.CompanyId);
            await factory.SeedAsync(async db =>
            {
                var user = await db.Users.SingleAsync(x => x.AuthSubject == "population-viewer");
                db.CompanyMemberships.Add(new(Guid.NewGuid(), company.CompanyId, user.Id, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
                await db.SaveChangesAsync();
            });
            viewer.DefaultRequestHeaders.Remove("X-Company-Id"); viewer.DefaultRequestHeaders.Add("X-Company-Id", company.CompanyId.ToString());
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(Root(company.CompanyId) + "/populate", Request())).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(Root(company.CompanyId) + "/populate", Request())).StatusCode);
            foreach (var path in new[] { "/runs", $"/runs/{run.Id}", $"/runs/{run.Id}/steps" })
                Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(Root(company.CompanyId) + path)).StatusCode);
        }
    }

    internal sealed class CancelAfterPopulationSave : SaveChangesInterceptor
    {
        private int fired;
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<TestCompanyRunStep>().Any(x => x.Entity.Key == "history" && x.Entity.Status == "completed") &&
                Interlocked.Exchange(ref fired, 1) == 0)
                throw new OperationCanceledException("Injected process interruption after history save, before commit.");
            return ValueTask.FromResult(result);
        }
    }
}
