using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Api.Tests;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Shared.Contracts.Companies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Security;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Auth;

internal static class TestCompanyUatHost
{
    public static async Task RunAsync(string[] args)
    {
        using var factory = new SupplierUatFactory();
        await factory.SeedAsync(async db =>
        {
            var owner = new User(Guid.NewGuid(), "p04-owner@example.invalid", "Test owner", "dev-header", "p04-owner");
            var member = new User(Guid.NewGuid(), "p04-member@example.invalid", "Test member", "dev-header", "p04-member");
            var company = new Company(Guid.Parse("04040404-0404-0404-0404-040404040404"), "Ordinary UAT company");
            company.UpdateWorkspaceProfile(company.Name, null, null, "Europe/Stockholm", "SEK", "en", "SE"); company.CompleteOnboarding(1, null, "{}");
            db.Users.AddRange(owner, member); db.Companies.Add(company);
            db.CompanyMemberships.AddRange(new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company.Id, member.Id, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
            await db.SaveChangesAsync();
        });
        using var api = factory.CreateClient(new() { AllowAutoRedirect = false });
        var builder = WebApplication.CreateBuilder(args); builder.Logging.ClearProviders(); builder.Logging.AddConsole(); var app = builder.Build();
        var lostResetResponses = new System.Collections.Concurrent.ConcurrentDictionary<Guid, byte>();
        app.Run(async context =>
        {
            if (context.Request.Path == "/_uat/activity-provider-dependency" && context.Request.Method == "POST" && Environment.GetEnvironmentVariable("TESTCOMPANY_ACTIVITY_UAT") == "1" && Guid.TryParse(context.Request.Query["companyId"], out var dependencyCompany))
            {
                await factory.SeedAsync(async db => { db.FinanceIntegrationConnections.Add(new(Guid.NewGuid(), dependencyCompany, "fortnox", FinanceIntegrationConnectionStatuses.Disabled, null, DateTime.UtcNow)); await db.SaveChangesAsync(); });
                await context.Response.WriteAsJsonAsync(new { mode = "Disposable disabled accounting connection; no credentials or provider calls" }); return;
            }
            if (context.Request.Path == "/_uat/activity-loss-arm" && context.Request.Method == "POST" && Environment.GetEnvironmentVariable("TESTCOMPANY_ACTIVITY_UAT") == "1" && Guid.TryParse(context.Request.Query["companyId"], out var dropCompany))
            { lostResetResponses[dropCompany] = 1; context.Response.StatusCode = 204; return; }
            if (context.Request.Path == "/_uat/activity-tick" && context.Request.Method == "POST" && Environment.GetEnvironmentVariable("TESTCOMPANY_ACTIVITY_UAT") == "1")
            {
                factory.Clock.Advance(TimeSpan.FromMinutes(2));
                await factory.ExecuteScopeAsync(s => s.ServiceProvider.GetRequiredService<VirtualCompany.Application.Companies.ITestCompanyScheduleProcessor>().TickAsync(context.RequestAborted));
                await context.Response.WriteAsJsonAsync(new { utcNow = factory.Clock.GetUtcNow(), mode = "Explicit disposable clock advance; actual schedule processor" }); return;
            }
            if (context.Request.Path == "/_uat/p10-fixtures" && context.Request.Method == "POST" &&
                Guid.TryParse(context.Request.Query["companyId"], out var financeCompany) && Guid.TryParse(context.Request.Query["billId"], out var approvedBill))
            {
                Guid receiptAccount=Guid.NewGuid(),paymentAccount=Guid.NewGuid(),revokeAccount=Guid.NewGuid(); PaymentBatchDetailDto? batch=null;
                await factory.ExecuteScopeAsync(async scope => {
                    using var tenant=scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(financeCompany);
                    var db=scope.ServiceProvider.GetRequiredService<VirtualCompany.Infrastructure.Persistence.VirtualCompanyDbContext>();
                    var actor=(await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==financeCompany&&x.Role==CompanyMembershipRole.Owner)).UserId!.Value;
                    var member=await db.Users.SingleAsync(x=>x.AuthSubject=="p04-member");
                    db.CompanyMemberships.Add(new(Guid.NewGuid(),financeCompany,member.Id,CompanyMembershipRole.Owner,CompanyMembershipStatus.Active));
                    var role=await db.AccountingConfigurationAccountRoles.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==financeCompany&&x.RoleKey==AccountingAccountRoleKeys.Bank);
                    db.FinanceBalances.Add(new(Guid.NewGuid(),financeCompany,role.FinanceAccountId,DateTime.UtcNow,50000,"SEK"));
                    foreach(var (id,name) in new[]{(receiptAccount,"Receipt simulation account"),(paymentAccount,"Payment simulation account"),(revokeAccount,"Revocation simulation account")})
                        db.CompanyBankAccounts.Add(new(id,financeCompany,role.FinanceAccountId,name,"Controlled simulation","•••• 1930","SEK"));
                    if(!await db.VoucherSeries.IgnoreQueryFilters().AnyAsync(x=>x.CompanyId==financeCompany&&x.Code=="B"))db.VoucherSeries.Add(new(Guid.NewGuid(),financeCompany,"B","Bank postings","B",true,DateTime.UtcNow));
                    var bill=await db.FinanceBills.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==financeCompany&&x.Id==approvedBill&&x.Status=="approved");
                    var supplier=await db.FinanceCounterparties.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==financeCompany&&x.Id==bill.CounterpartyId);
                    var proposal=await db.SupplierInvoicePaymentProposals.IgnoreQueryFilters().FirstOrDefaultAsync(x=>x.CompanyId==financeCompany&&x.BillId==bill.Id);
                    if(proposal is null){proposal=new(Guid.NewGuid(),financeCompany,bill.Id,supplier.Id,supplier.Name,bill.Amount,bill.Currency,bill.DueUtc,bill.BillNumber,actor,DateTime.UtcNow);db.SupplierInvoicePaymentProposals.Add(proposal);}
                    proposal.MarkReadyForPayment(actor,DateTime.UtcNow,"Disposable ordinary approved supplier bill; no external payment");
                    await db.SaveChangesAsync();
                    await scope.ServiceProvider.GetRequiredService<ICustomerCollectionsService>().UpsertPolicyAsync(new(financeCompany,null,0,0,"en",true,false,false,[new(1,1,"email","gentle",true)],actor),default);
                    var service=scope.ServiceProvider.GetRequiredService<IPaymentBatchService>();
                    await service.RegisterBeneficiaryAsync(new(financeCompany,"supplier",supplier.Id,supplier.Name,PaymentRails.Bankgiro,"1234567","•••• 567","SEK","p10-fixture-beneficiary",new string('a',64),actor),default);
                    var eligible=(await service.ListEligibleObligationsAsync(new(financeCompany),default)).Single(x=>x.SourceId==proposal.Id);
                    batch=await service.CreateAsync(new(financeCompany,"P10 ordinary supplier payment",eligible.RecommendedExecutionDate,"p10-batch",actor),default);
                    batch=await service.AddObligationAsync(new(financeCompany,batch.Summary.Id,PaymentBatchObligationTypes.SupplierPaymentProposal,proposal.Id,batch.Summary.Version,"p10-add",actor),default);
                    batch=await service.ValidateAsync(new(financeCompany,batch.Summary.Id,batch.Summary.Version,"p10-validate",actor),default);
                    batch=await service.SubmitAsync(new(financeCompany,batch.Summary.Id,batch.Summary.Version,"p10-submit",actor),default);
                });
                await context.Response.WriteAsJsonAsync(new{receiptAccount,paymentAccount,revokeAccount,batchId=batch!.Summary.Id,mode="Disposable fixture only; supplier bill already approved through ordinary UI; batch awaiting independent UI approval"});return;
            }
            if(context.Request.Path=="/_uat/p10-payment-date"&&context.Request.Method=="POST"&&Guid.TryParse(context.Request.Query["companyId"],out var advanceCompany)){
                DateOnly target=default;await factory.SeedAsync(async db=>target=(await db.PaymentBatches.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==advanceCompany&&x.Name=="P10 ordinary supplier payment")).PlannedExecutionDate);
                factory.Clock.AdvanceTo(target);await context.Response.WriteAsJsonAsync(new{businessDate=target,mode="Explicit controlled UAT clock advanced to native approved execution date"});return;
            }
            // Explicit disposable test setup only; production controls never attest statutory identity.
            if (context.Request.Path == "/_uat/customer-accounting" && context.Request.Method == "POST" && Guid.TryParse(context.Request.Query["companyId"], out var customerCompany)) {
                await factory.SeedAsync(async db => {
                    var owner = (await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == customerCompany && x.Role == CompanyMembershipRole.Owner)).UserId!.Value;
                    var statutory = await db.CompanyStatutoryProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == customerCompany);
                    statutory.Update(new("Fictional UAT company", "556016-0680", "SE556016068001", "registered", "1 Fictional Lane", null, "11122", "Stockholm", "SE", null, null, null, null, null, "SE", "SEK", "calendar_year", "accrual", new(2000,1,1), new(2000,1,1), null, true, "unverified", "user_entry", "Disposable controlled test attestation", DateTime.UtcNow, null, null), owner, DateTime.UtcNow);
                    var config = await db.AccountingConfigurations.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == customerCompany); var pack = new SwedishStatutoryDocumentCandidatePack(); config.ApplyPolicyPack(pack.Definition.PackKey,pack.Definition.Version,new(2026,1,1),owner,DateTime.UtcNow);
                    var roles = await db.AccountingConfigurationAccountRoles.IgnoreQueryFilters().Where(x => x.CompanyId == customerCompany).Select(x=>x.RoleKey).ToListAsync();
                    foreach(var a in pack.Definition.ChartTemplates[0].Accounts.Where(x=>x.DefaultRoleKey is not null&&!roles.Contains(x.DefaultRoleKey))) {
                        var account=new FinanceAccount(Guid.NewGuid(),customerCompany,a.Code,a.Label,a.AccountClass,"SEK",0,DateTime.UtcNow,accountClass:a.AccountClass,normalBalance:a.NormalBalance,effectiveFrom:new DateOnly(2026,1,1),isPostingEnabled:true);db.FinanceAccounts.Add(account);db.AccountingConfigurationAccountRoles.Add(new(Guid.NewGuid(),customerCompany,config.Id,a.DefaultRoleKey!,account.Id,DateTime.UtcNow));
                    }
                    if(!await db.VoucherSeries.IgnoreQueryFilters().AnyAsync(x=>x.CompanyId==customerCompany))db.VoucherSeries.Add(new(Guid.NewGuid(),customerCompany,"TEST","Test invoice vouchers","TEST",true,DateTime.UtcNow));
                    config.SetSetupState("ready",owner,DateTime.UtcNow);
                }); await Results.Ok(new{fixture="Explicit test accounting; no statutory or production acceptance"}).ExecuteAsync(context);return;
            }
            if (context.Request.Path == "/_uat/supplier-mailboxes" && context.Request.Method == "POST" && Guid.TryParse(context.Request.Query["companyId"], out var fixtureCompany))
            {
                await factory.ExecuteScopeAsync(async scope =>
                {
                    var db = scope.ServiceProvider.GetRequiredService<VirtualCompany.Infrastructure.Persistence.VirtualCompanyDbContext>();
                    var owner = await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == fixtureCompany && x.Role == CompanyMembershipRole.Owner);
                    foreach (var purpose in new[] { MailboxPurpose.Sales, MailboxPurpose.Finance })
                    {
                        var id = Guid.NewGuid(); var address = purpose == MailboxPurpose.Sales ? "sender@example.invalid" : "receiver@example.invalid";
                        var mailbox = new MailboxConnection(id, fixtureCompany, owner.UserId!.Value, MailboxProvider.StandardEmail, address, purpose: purpose);
                        mailbox.ConfigureStandardConnection("manual", MailboxAuthenticationType.ApplicationPassword, address, "imap.example.invalid", 993,
                            MailboxTlsMode.ImplicitTls, "smtp.example.invalid", 465, MailboxTlsMode.ImplicitTls, MailboxCapability.ReadMessages | MailboxCapability.SendMessages);
                        mailbox.StoreEncryptedCredentials(null, null, null, [], scope.ServiceProvider.GetRequiredService<IFieldEncryptionService>().Encrypt(fixtureCompany,
                            StandardMailboxCredentialPurposes.ApplicationPassword(id), "controlled-local-transport"));
                        mailbox.SetStatus(MailboxConnectionStatus.Active); db.MailboxConnections.Add(mailbox);
                    }
                    await db.SaveChangesAsync();
                });
                await context.Response.WriteAsJsonAsync(new { fixture = "controlled transport only; no external mailbox", companyId = fixtureCompany }); return;
            }
            if (context.Request.Path == "/_uat/health") { await Results.Ok(new { fixture = "test-company", realApi = true }).ExecuteAsync(context); return; }
            if (context.Request.Path == "/_uat/fail-storage" && context.Request.Method == "POST")
            { factory.DocumentStorage.FailNext(1); context.Response.StatusCode = 204; return; }
            if (context.Request.Path == "/_uat/mailbox" && context.Request.Method == "POST")
            {
                var companyId = Guid.Parse(context.Request.Query["companyId"]!);
                await factory.SeedAsync(async db =>
                {
                    var owner = await db.Users.SingleAsync(x => x.AuthSubject == "p04-owner");
                    var mailbox = new MailboxConnection(Guid.NewGuid(), companyId, owner.Id, MailboxProvider.StandardEmail,
                        "supplier-fixture@example.invalid", "Controlled UAT sender");
                    mailbox.SetStatus(MailboxConnectionStatus.Active); mailbox.SetCapabilities(MailboxCapability.SendMessages | MailboxCapability.ReadMessages);
                    db.MailboxConnections.Add(mailbox);
                    var member = await db.Users.SingleAsync(x => x.AuthSubject == "p04-member");
                    db.CompanyMemberships.Add(new(Guid.NewGuid(), companyId, member.Id, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
                    await db.SaveChangesAsync();
                });
                context.Response.StatusCode = 204; return;
            }
            using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString);
            if (context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding")) request.Content = new StreamContent(context.Request.Body);
            foreach (var header in context.Request.Headers.Where(x => !string.Equals(x.Key, "Host", StringComparison.OrdinalIgnoreCase)))
                if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()) && request.Content is not null) request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            using var response = await api.SendAsync(request, context.RequestAborted);
            if (Environment.GetEnvironmentVariable("TESTCOMPANY_ACTIVITY_UAT") == "1" && context.Request.Method == "POST" && context.Request.Path.Value is string resetPath && resetPath.EndsWith("/resets", StringComparison.Ordinal) && Guid.TryParse(resetPath.Split('/')[3], out var resetCompany) && response.IsSuccessStatusCode && lostResetResponses.TryRemove(resetCompany, out _))
            { context.Response.StatusCode = 503; await context.Response.WriteAsJsonAsync(new { detail = "Controlled UAT lost acknowledgement; original reset remains persisted." }); return; }
            context.Response.StatusCode = (int)response.StatusCode;
            foreach (var header in response.Headers.Concat(response.Content.Headers)) context.Response.Headers[header.Key] = header.Value.ToArray();
            context.Response.Headers.Remove("transfer-encoding"); await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        });
        using var workerStop = new CancellationTokenSource();
        var worker = Task.Run(async () =>
        {
            while (!workerStop.IsCancellationRequested)
            {
                try { await factory.ExecuteScopeAsync(async scope => { await scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(workerStop.Token); if(Environment.GetEnvironmentVariable("TESTCOMPANY_FINANCE_UAT")=="1")await scope.ServiceProvider.GetRequiredService<IBankFeedSynchronizationRunner>().RunDueAsync(workerStop.Token); }); }
                catch (OperationCanceledException) when (workerStop.IsCancellationRequested) { break; }
                await Task.Delay(1000, workerStop.Token);
            }
        });
        try { await app.RunAsync(); }
        finally { workerStop.Cancel(); try { await worker; } catch (OperationCanceledException) { } }
    }
}

internal sealed class SupplierUatFactory : TestWebApplicationFactory
{
    public FinanceUatClock Clock { get; }
    public SupplierUatFactory() : this(new FinanceUatClock()) { }
    private SupplierUatFactory(FinanceUatClock clock) : base(clock,new Dictionary<string, string?> { ["TestCompanies:CreationEnabled"] = "true" }) { Clock=clock; }
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "VirtualCompany.Api"))) root = root.Parent;
        if (root is null) throw new DirectoryNotFoundException("The UAT host must run from this repository's built test output.");
        builder.UseContentRoot(Path.Combine(root.FullName, "src", "VirtualCompany.Api"));
        builder.ConfigureServices(services =>
        { services.RemoveAll<IMailboxTransport>(); services.AddSingleton<IMailboxTransport>(new SupplierBillTransport()); });
    }
}

internal sealed class FinanceUatClock : TimeProvider
{
    private long offset;
    public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref offset));
    public void Advance(TimeSpan delta) => Interlocked.Add(ref offset, delta.Ticks);
    public void AdvanceTo(DateOnly date){var target=date.ToDateTime(new TimeOnly(12,0),DateTimeKind.Utc);if(date>DateOnly.FromDateTime(GetUtcNow().UtcDateTime))Interlocked.Exchange(ref offset,(target-DateTime.UtcNow).Ticks);}
}
