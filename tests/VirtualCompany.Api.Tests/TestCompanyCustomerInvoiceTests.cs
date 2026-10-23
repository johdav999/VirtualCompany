using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyCustomerInvoiceTests
{
    [Fact] public async Task Interrupted_creation_recovers_the_original_draft_before_any_issue() {
        using var f = new SupplierBillFactory(interceptors: [new InterruptCheckpoint()]); var (c, company, p) = await SetupAsync(f); using var owned = c; p = p with { Count = 1 };
        var r = await QueueAsync(c, company, p); await Assert.ThrowsAsync<OperationCanceledException>(() => DispatchAsync(f, company, r.Id));
        await DispatchAsync(f, company, r.Id); Assert.Equal("completed", (await StateAsync(c,company,r.Id)).Status);
        await f.SeedAsync(async db => Assert.Single(await db.CustomerInvoiceDrafts.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync())); Assert.Equal(0, f.Transport.SendCount);
    }
    private sealed class InterruptCheckpoint : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor {
        private int fired;
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData e, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken ct = default) {
            if(e.Context!.ChangeTracker.Entries<TestCompanyRunRecord>().Any(x => x.State == EntityState.Added && x.Entity.RecordType == "customer_invoice_draft") && Interlocked.Exchange(ref fired,1)==0) throw new OperationCanceledException("Simulated crash after owning draft commit, before run checkpoint");
            return ValueTask.FromResult(result);
        }
    }
    internal static string Root(Guid company) => $"/api/test-companies/{company}/customer-invoices";
    internal static async Task<(HttpClient Client, Guid Company, GenerateTestCompanyCustomerInvoicesRequest Request)> SetupAsync(SupplierBillFactory f, bool ready = false) {
        var (client, created) = await TestCompanyPolicyTests.CreateAsync(f, "invoice-test-owner"); var company = created.CompanyId;
        var population = await client.PostAsJsonAsync($"/api/test-companies/{company}/populate", TestCompanyPopulationTests.Request());
        Assert.Equal(HttpStatusCode.Accepted, population.StatusCode);
        var run = (await population.Content.ReadFromJsonAsync<TestCompanyRunDto>())!;
        await TestCompanyPopulationTests.DrainAsync(f, client, run);
        var setup = (await client.GetFromJsonAsync<TestCompanyCustomerInvoiceSetupDto>(Root(company) + "/setup"))!;
        var request = new GenerateTestCompanyCustomerInvoicesRequest("customer-1", setup.Customers[0].Id, 2, 73, new(2026,1,10), new(2026,2,9), "Fictional consulting", 2, 100, "generic-exempt", "exempt", "drafts");
        if (ready) { await PrepareAsync(f, client, company); request = request with { TaxRuleKey = SwedishDomesticVatCandidatePackV1_1.DomesticSales25RuleKey, TaxClassification = "standard_goods_or_services", TaxEvidence = "operator_classified_domestic_standard_25" }; }
        return (client, company, request);
    }
    internal static async Task PrepareAsync(SupplierBillFactory f, HttpClient client, Guid company) {
        var sender = await TestCompanyPolicyTests.SeedSenderAsync(f, company, MailboxProvider.StandardEmail, MailboxPurpose.Finance);
        await f.SeedAsync(async db => {
            var owner = (await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Role == CompanyMembershipRole.Owner)).UserId!.Value;
            db.VoucherSeries.Add(new(Guid.NewGuid(), company, "TEST", "Test invoice vouchers", "TEST", true, DateTime.UtcNow));
            var statutory = await db.CompanyStatutoryProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company);
            statutory.Update(new CompanyStatutoryProfileValues("Fictional company", "556016-0680", "SE556016068001", "registered", "1 Fictional Lane", null, "11122", "Stockholm", "SE", null, null, null, null, null, "SE", "SEK", "calendar_year", "accrual", new(2000,1,1), new(2000,1,1), null, true, "unverified", "user_entry", "Controlled local test attestation", DateTime.UtcNow, null, null), owner, DateTime.UtcNow);
            var config = await db.AccountingConfigurations.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company);
            var pack = new SwedishStatutoryDocumentCandidatePack(); config.ApplyPolicyPack(pack.Definition.PackKey, pack.Definition.Version, new(2026,1,1), owner, DateTime.UtcNow);
            var roles = await db.AccountingConfigurationAccountRoles.IgnoreQueryFilters().Where(x => x.CompanyId == company).Select(x => x.RoleKey).ToListAsync();
            foreach (var a in pack.Definition.ChartTemplates[0].Accounts.Where(x => x.DefaultRoleKey is not null && !roles.Contains(x.DefaultRoleKey))) {
                var account = new FinanceAccount(Guid.NewGuid(), company, a.Code, a.Label, a.AccountClass, "SEK", 0, DateTime.UtcNow, accountClass: a.AccountClass, normalBalance: a.NormalBalance, effectiveFrom: new DateOnly(2026,1,1), isPostingEnabled: true); db.FinanceAccounts.Add(account);
                db.AccountingConfigurationAccountRoles.Add(new(Guid.NewGuid(), company, config.Id, a.DefaultRoleKey!, account.Id, DateTime.UtcNow));
            }
            config.SetSetupState("ready", owner, DateTime.UtcNow);
        });
        await TestCompanyPolicyTests.ConfigureAsync(client, company, new(0, [TestCompanyEmailActions.Send], ["receiver@example.invalid"], [sender]));
    }
    internal static Task DispatchAsync(TestWebApplicationFactory f, Guid company, Guid run) => f.ExecuteScopeAsync(async sp => await sp.ServiceProvider.GetRequiredService<ITestCompanyCustomerInvoiceDispatcher>().ProcessAsync(new(company, run), default));
    internal static async Task<TestCompanyCustomerInvoiceRunDto> StateAsync(HttpClient c, Guid company, Guid run) => (await c.GetFromJsonAsync<IReadOnlyList<TestCompanyCustomerInvoiceRunDto>>(Root(company)))!.Single(x => x.Id == run);
    internal static async Task<TestCompanyCustomerInvoiceRunDto> QueueAsync(HttpClient c, Guid company, GenerateTestCompanyCustomerInvoicesRequest p) {
        var response = await c.PostAsJsonAsync(Root(company), p); Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync()); return (await response.Content.ReadFromJsonAsync<TestCompanyCustomerInvoiceRunDto>())!;
    }
    internal static async Task<GenerateTestCompanyCustomerInvoicesRequest> DeliveryRequestAsync(HttpClient c, Guid company, GenerateTestCompanyCustomerInvoicesRequest p) {
        var setup = (await c.GetFromJsonAsync<TestCompanyCustomerInvoiceSetupDto>(Root(company) + "/setup"))!;
        Assert.Single(setup.Senders); Assert.Single(setup.Series); Assert.Single(setup.VoucherSeries);
        return p with { Count = 1, StopAt = "delivery", RecipientEmail = "receiver@example.invalid", SenderConnectionId = setup.Senders.Single().Id, SeriesId = setup.Series.Single().Id, FiscalPeriodId = setup.Periods[0].Id, VoucherSeriesCode = setup.VoucherSeries.Single() };
    }
    internal static async Task ApproveAsync(HttpClient c, Guid company, Guid approval, string decision = "approve") {
        var response = await c.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/companies/{company}/approvals/{approval}");
        var result = await c.PostAsJsonAsync($"/api/companies/{company}/approvals/{approval}/decisions", new { decision, stepId = response.GetProperty("steps")[0].GetProperty("id").GetGuid(), comment = "Reviewed fictional invoice" });
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
    }
    [Fact] public async Task Drafts_only_use_real_calculation_and_replay_without_issue_or_mail() {
        using var f = new SupplierBillFactory(); var (c, company, p) = await SetupAsync(f); using var owned = c;
        var r = await QueueAsync(c, company, p); await DispatchAsync(f, company, r.Id); await DispatchAsync(f, company, r.Id);
        Assert.Equal(r.Id, (await QueueAsync(c, company, p)).Id); var state = await StateAsync(c, company, r.Id);
        Assert.Equal("completed", state.Status); Assert.Equal(2, state.Steps.Count); Assert.All(state.Steps, x => Assert.Single(x.Records));
        await f.SeedAsync(async db => { Assert.Equal(2, await db.CustomerInvoiceDrafts.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company)); Assert.Empty(await db.IssuedStatutoryDocuments.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync()); Assert.Empty(await db.CustomerInvoiceEmailDeliveries.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync()); });
        Assert.Equal(0, f.Transport.SendCount);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync(Root(company), p with { Quantity = 3 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(Root(company), p with { IdempotencyKey = "bounds", Count = 6 })).StatusCode);
    }
    [Fact] public async Task Delivery_surfaces_unattested_setup_and_never_issues() {
        using var f = new SupplierBillFactory(); var (c, company, p) = await SetupAsync(f, true); using var owned = c;
        await f.SeedAsync(async db => { var config = await db.AccountingConfigurations.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company); config.SetSetupState("incomplete", config.UpdatedByUserId, DateTime.UtcNow); });
        p = await DeliveryRequestAsync(c, company, p); var r = await QueueAsync(c, company, p); await DispatchAsync(f, company, r.Id);
        var s = await StateAsync(c, company, r.Id); Assert.Equal("waiting", s.Status); Assert.Equal(0, f.Transport.SendCount);
    }
    [Fact] public async Task Approved_lifecycle_renders_immutable_pdf_and_sends_once_after_recovery() {
        using var f = new SupplierBillFactory(); var (c, company, p) = await SetupAsync(f, true); using var owned = c;
        p = await DeliveryRequestAsync(c, company, p); var r = await QueueAsync(c, company, p); await DispatchAsync(f, company, r.Id);
        var state = await StateAsync(c, company, r.Id); var approval = state.Steps.Single().Records.Single(x => x.RecordType == "approval_request").RecordId;
        var review = await c.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/companies/{company}/approvals/{approval}");
        Assert.Contains(review.GetProperty("review").GetProperty("comparison").EnumerateArray(),x=>x.GetProperty("field").GetString()=="Line 1");
        Assert.Contains("/finance/invoices/drafts/",review.GetProperty("review").GetProperty("evidence")[0].GetProperty("href").GetString());
        Assert.Equal(0, f.Transport.SendCount); await ApproveAsync(c, company, approval); await DispatchAsync(f, company, r.Id);
        state = await StateAsync(c, company, r.Id); Assert.True(state.Steps.Single().Records.Any(x => x.RecordType == "finance_invoice"), System.Text.Json.JsonSerializer.Serialize(state));
        await f.ExecuteScopeAsync(async sp => { using var tenant = sp.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company); var db = sp.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var artifact = await db.CustomerInvoiceRenderedArtifacts.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company); await sp.ServiceProvider.GetRequiredService<ICustomerInvoiceDeliveryDispatcher>().RenderAsync(company, artifact.Id, default); });
        await f.ExecuteScopeAsync(async sp => { using var tenant = sp.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company); var db = sp.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var a = await db.CustomerInvoiceRenderedArtifacts.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company); var owner = (await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Role == CompanyMembershipRole.Owner)).UserId!.Value; var service = sp.ServiceProvider.GetRequiredService<ICustomerInvoiceDeliveryService>();
            var blocked = await service.RequestPreferredDeliveryAsync(new(company,a.InvoiceId,a.Id,"receiver@example.invalid",false,"Test unsupported provider","preferred-blocked",owner),default); Assert.Equal("none",blocked.SelectedChannel);
            await Assert.ThrowsAsync<TestCompanyException>(() => service.RequestElectronicAsync(new(company,a.InvoiceId,a.Id,false,"receiver@example.invalid","Test denied electronic","electronic-blocked",owner),default));
            Assert.Empty(await db.CustomerInvoiceElectronicDeliveries.IgnoreQueryFilters().Where(x=>x.CompanyId==company).ToListAsync());
        });
        await DispatchAsync(f, company, r.Id);
        await f.ExecuteScopeAsync(async sp => { using var tenant = sp.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company); var db = sp.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var email = await db.CustomerInvoiceEmailDeliveries.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company); var dispatch = sp.ServiceProvider.GetRequiredService<ICustomerInvoiceDeliveryDispatcher>(); await dispatch.DeliverAsync(company, email.Id, default); await dispatch.DeliverAsync(company, email.Id, default); });
        await DispatchAsync(f, company, r.Id); state = await StateAsync(c, company, r.Id); Assert.Equal("completed", state.Status); Assert.Equal(1, f.Transport.SendCount);
        var bytes = await c.GetByteArrayAsync(Root(company) + $"/{r.Id}/pdf/invoice_01"); Assert.Equal(f.Transport.Sent.Single().Attachments.Single().Content, bytes);
        var invoiceId=state.Steps.Single().Records.Single(x=>x.RecordType=="finance_invoice").RecordId;
        var detail=await c.GetAsync($"/internal/companies/{company}/finance/invoices/{invoiceId}?source=operational");Assert.True(detail.IsSuccessStatusCode,await detail.Content.ReadAsStringAsync());
        await f.SeedAsync(async db=>{var line=await db.CustomerInvoiceAccountingLines.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==company); db.Entry(line).Property(x=>x.TaxFactsJson).CurrentValue="[]";});
        var legacy=await c.GetAsync($"/internal/companies/{company}/finance/invoices/{invoiceId}?source=operational");Assert.True(legacy.IsSuccessStatusCode,await legacy.Content.ReadAsStringAsync());
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(bytes); Assert.Contains("Fictional consulting", pdf.GetPage(1).Text);
        await f.SeedAsync(async db => { Assert.Single(await db.CustomerInvoiceDrafts.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync()); Assert.Single(await db.IssuedStatutoryDocuments.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync()); Assert.Single(await db.CustomerInvoiceEmailDeliveries.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync()); });
    }
    [Fact] public async Task Changed_invoice_requires_new_current_approval_and_rejection_cannot_issue() {
        using var f = new SupplierBillFactory(); var (c, company, p) = await SetupAsync(f, true); using var owned = c; p = await DeliveryRequestAsync(c, company, p);
        var r = await QueueAsync(c, company, p); await DispatchAsync(f, company, r.Id); var state = await StateAsync(c, company, r.Id);
        var approval = state.Steps.Single().Records.Single(x => x.RecordType == "approval_request").RecordId; await ApproveAsync(c, company, approval, "reject"); await DispatchAsync(f, company, r.Id);
        Assert.Equal("waiting", (await StateAsync(c, company, r.Id)).Status); Assert.Equal(0, f.Transport.SendCount);
        await f.ExecuteScopeAsync(async sp => { using var tenant = sp.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company); var service = sp.ServiceProvider.GetRequiredService<ICustomerInvoiceDraftService>(); var id = state.Steps.Single().Records.Single(x => x.RecordType == "customer_invoice_draft").RecordId; var d = await service.GetAsync(new(company,id), default);
            var input = new CustomerInvoiceDraftInput(d.CustomerId, d.DocumentType, d.IssueDate, d.SupplyDate, d.DueDate, d.Currency, d.PaymentTermKind, d.PaymentTermDays, null, null, "Changed", d.DeliveryIntent, d.SourceKind, d.SourceReference, d.Lines.Select(x => new CustomerInvoiceDraftLineInput(x.Sequence, x.Description, 3, x.Unit, x.UnitPrice, x.DiscountPercent, x.TaxRuleKey, x.TaxClassification, x.TaxEvidence, RevenueAccountRoleKey: "revenue")).ToArray(), []);
            await service.UpdateAsync(new(company,id,d.Version,input,"edited",d.CreatedByUserId), default);
        });
        await DispatchAsync(f, company, r.Id); var changed = await StateAsync(c, company, r.Id); Assert.Contains("approval_stale", changed.Steps.Single().Explanation); Assert.Equal(0, f.Transport.SendCount);
    }
    [Fact] public async Task Foreign_scope_and_unapproved_destination_are_denied() {
        using var f = new SupplierBillFactory(); var (c, company, p) = await SetupAsync(f,true); using var owned = c; p = await DeliveryRequestAsync(c,company,p);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(Root(company),p with { RecipientEmail = "foreign@example.invalid" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(Root(company),p with { SenderConnectionId = Guid.NewGuid() })).StatusCode);
        await f.SeedAsync(db => { var member = new User(Guid.NewGuid(), "invoice-employee@example.invalid", "Employee", "dev-header", "invoice-employee"); db.Users.Add(member); db.CompanyMemberships.Add(new(Guid.NewGuid(),company,member.Id,CompanyMembershipRole.Employee,CompanyMembershipStatus.Active)); return Task.CompletedTask; });
        using var employee = TestCompanyProvisioningTests.Client(f,"invoice-employee"); employee.DefaultRequestHeaders.Add("X-Company-Id",company.ToString());
        Assert.Equal(HttpStatusCode.Forbidden,(await employee.GetAsync(Root(company)+"/setup")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await employee.GetAsync(Root(company))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await employee.PostAsJsonAsync(Root(company),p)).StatusCode);
        var foreign = Guid.NewGuid(); c.DefaultRequestHeaders.Remove("X-Company-Id"); c.DefaultRequestHeaders.Add("X-Company-Id", foreign.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync(Root(foreign))).StatusCode);
    }
    [Theory] [InlineData("lost_response")] [InlineData("owner_removed")] [InlineData("policy_revoked")]
    public async Task Dispatch_rechecks_access_and_never_resends_uncertain_outcomes(string mode) {
        using var f = new SupplierBillFactory(); var (c,company,p)=await SetupAsync(f,true); using var owned=c; p=await DeliveryRequestAsync(c,company,p);
        var r=await QueueAsync(c,company,p); await DispatchAsync(f,company,r.Id); var state=await StateAsync(c,company,r.Id); await ApproveAsync(c,company,state.Steps.Single().Records.Single(x=>x.RecordType=="approval_request").RecordId); await DispatchAsync(f,company,r.Id);
        await f.ExecuteScopeAsync(async sp=>{using var tenant=sp.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company); var db=sp.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var a=await db.CustomerInvoiceRenderedArtifacts.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==company); await sp.ServiceProvider.GetRequiredService<ICustomerInvoiceDeliveryDispatcher>().RenderAsync(company,a.Id,default);}); await DispatchAsync(f,company,r.Id);
        if(mode=="lost_response") f.Transport.LoseResponse=true;
        if(mode=="policy_revoked") await TestCompanyPolicyTests.ConfigureAsync(c,company,new(1,[],[],[]));
        if(mode=="owner_removed") await f.SeedAsync(async db=>{var member=await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==company&&x.Role==CompanyMembershipRole.Owner); member.UpdateRole(CompanyMembershipRole.Employee);});
        await f.ExecuteScopeAsync(async sp=>{using var tenant=sp.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company);var db=sp.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();var email=await db.CustomerInvoiceEmailDeliveries.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==company);var d=sp.ServiceProvider.GetRequiredService<ICustomerInvoiceDeliveryDispatcher>();
            if(mode=="lost_response") {await d.DeliverAsync(company,email.Id,default);await d.DeliverAsync(company,email.Id,default);Assert.Equal(CustomerInvoiceDeliveryStatuses.ReconciliationRequired,email.Status);}else await Assert.ThrowsAsync<VirtualCompany.Infrastructure.BackgroundJobs.PermanentBackgroundJobException>(()=>d.DeliverAsync(company,email.Id,default));
        }); Assert.Equal(mode=="lost_response"?1:0,f.Transport.SendCount);
    }
}
