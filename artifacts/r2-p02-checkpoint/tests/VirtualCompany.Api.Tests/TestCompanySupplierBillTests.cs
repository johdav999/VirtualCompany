using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Security;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Mailbox;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanySupplierBillTests
{
    internal static string Root(Guid company) => $"/api/test-companies/{company}/supplier-bills";
    internal static async Task<(HttpClient Client, Guid Company, SendTestCompanySupplierBillsRequest Request)> SetupAsync(SupplierBillFactory factory)
    {
        var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "supplier-owner");
        var sender = await TestCompanyPolicyTests.SeedSenderAsync(factory, company.CompanyId, MailboxProvider.StandardEmail);
        var receiver = Guid.NewGuid();
        await factory.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var owner = await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.CompanyId && x.Role == CompanyMembershipRole.Owner);
            var mailbox = new MailboxConnection(receiver, company.CompanyId, owner.UserId!.Value, MailboxProvider.StandardEmail, "receiver@example.invalid", purpose: MailboxPurpose.Finance);
            mailbox.ConfigureStandardConnection("manual", MailboxAuthenticationType.ApplicationPassword, "receiver@example.invalid",
                "imap.example.invalid", 993, MailboxTlsMode.ImplicitTls, "smtp.example.invalid", 465, MailboxTlsMode.ImplicitTls,
                MailboxCapability.ReadMessages);
            mailbox.StoreEncryptedCredentials(null, null, null, [], scope.ServiceProvider.GetRequiredService<IFieldEncryptionService>().Encrypt(company.CompanyId,
                StandardMailboxCredentialPurposes.ApplicationPassword(receiver), "controlled-receiver"));
            mailbox.SetStatus(MailboxConnectionStatus.Active); db.MailboxConnections.Add(mailbox); await db.SaveChangesAsync();
        });
        await TestCompanyPolicyTests.ConfigureAsync(client, company.CompanyId, new(0, [TestCompanyEmailActions.Send], ["receiver@example.invalid"], [sender]));
        return (client, company.CompanyId, new("supplier-1", sender, receiver, "Fictional Consulting Ltd", 1, 73, DateOnly.FromDateTime(DateTime.UtcNow), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)), "SEK"));
    }
    internal static async Task<TestCompanySupplierBillRunDto> QueueAsync(HttpClient client, Guid company, SendTestCompanySupplierBillsRequest request)
    {
        var response = await client.PostAsJsonAsync(Root(company), request);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TestCompanySupplierBillRunDto>())!;
    }
    internal static Task DispatchAsync(SupplierBillFactory factory, Guid company, Guid run) => factory.ExecuteScopeAsync(async scope =>
        await scope.ServiceProvider.GetRequiredService<ITestCompanySupplierBillDispatcher>().ProcessAsync(new(company, run), CancellationToken.None));
    [Fact]
    public async Task Real_pdf_goes_through_ordinary_ingestion_then_authorised_review_promotes_the_bill()
    {
        using var factory = new SupplierBillFactory(); var (client, company, request) = await SetupAsync(factory); using var owned = client;
        var run = await QueueAsync(client, company, request);
        // Exercise the real outbox, not a request-handler send.
        await factory.ExecuteScopeAsync(async scope => await scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(CancellationToken.None));
        var state = (await client.GetFromJsonAsync<TestCompanySupplierBillRunDto>(Root(company) + $"/{run.Id}"))!;
        Assert.Equal(1, factory.Transport.SendCount);
        var input = state.Steps.Single(x => x.Key == "bill_01");
        var diagnostics = await factory.ExecuteDbContextAsync(async db => new {
            snapshots = await db.EmailMessageSnapshots.IgnoreQueryFilters().Where(x => x.CompanyId == company).Select(x => new { x.Subject, x.FromAddress, x.ReasonSummary }).ToListAsync(),
            scans = await db.EmailIngestionRuns.IgnoreQueryFilters().Where(x => x.CompanyId == company).Select(x => x.FailureDetails).ToListAsync()
        });
        Assert.True(input.WaitingCondition == "bill_review", System.Text.Json.JsonSerializer.Serialize(state) + " " + System.Text.Json.JsonSerializer.Serialize(diagnostics));
        Assert.Contains(input.Records, x => x.RecordType == "email_message"); Assert.Contains(input.Records, x => x.RecordType == "bill_extraction");
        var detectedId = input.Records.Single(x => x.RecordType == "detected_bill").RecordId;
        await factory.SeedAsync(async db => { Assert.Empty(await db.FinanceBills.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync()); });
        var pdf = await client.GetByteArrayAsync(Root(company) + $"/{run.Id}/pdf/bill_01");
        Assert.Equal(factory.Transport.Sent.Single().Attachments.Single().Content, pdf);
        using var document = UglyToad.PdfPig.PdfDocument.Open(pdf);
        Assert.Contains("FICTIONAL TEST COMPANY INPUT", document.GetPage(1).Text);
        Assert.Contains("TOTAL DUE", document.GetPage(1).Text);
        await factory.ExecuteScopeAsync(async scope =>
        {
            using var tenant = scope.ServiceProvider.GetRequiredService<VirtualCompany.Application.Auth.ICompanyExecutionScopeFactory>().BeginScope(company);
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var owner = await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Role == CompanyMembershipRole.Owner);
            var bill = await db.DetectedBills.IgnoreQueryFilters().SingleAsync(x => x.Id == detectedId);
            Assert.Equal("SEK", bill.Currency); Assert.Equal("valid", bill.ValidationStatus);
            var service = scope.ServiceProvider.GetRequiredService<IFinanceBillInboxService>();
            await service.ApproveAsync(new(company, detectedId, owner.UserId, "Supplier owner", "Reviewed the retained fictional PDF."), CancellationToken.None);
        });
        await DispatchAsync(factory, company, run.Id);
        var complete = (await client.GetFromJsonAsync<TestCompanySupplierBillRunDto>(Root(company) + $"/{run.Id}"))!;
        Assert.Equal("completed", complete.Status);
        Assert.Contains(complete.Steps.SelectMany(x => x.Records), x => x.RecordType == "finance_bill");
        Assert.Contains(complete.Steps.SelectMany(x => x.Records), x => x.RecordType == "finance_bill_review_action");
        Assert.Equal(1, factory.Transport.SendCount);
        Assert.Empty((await client.GetFromJsonAsync<IReadOnlyList<TestCompanyRunDto>>($"/api/test-companies/{company}/runs"))!);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Lost_submission_response_is_reconciled_without_resend(bool receipt)
    {
        using var factory = new SupplierBillFactory(); var (client, company, request) = await SetupAsync(factory); using var owned = client;
        factory.Transport.LoseResponse = true; factory.Transport.Deliver = receipt;
        var run = await QueueAsync(client, company, request); await DispatchAsync(factory, company, run.Id); await DispatchAsync(factory, company, run.Id);
        var state = (await client.GetFromJsonAsync<TestCompanySupplierBillRunDto>(Root(company) + $"/{run.Id}"))!;
        Assert.Equal(1, factory.Transport.SendCount);
        Assert.Equal(receipt ? "waiting" : "ambiguous", state.Status);
        Assert.Equal(receipt ? "bill_review" : "submission_reconciliation", state.Steps.Single(x => x.Key == "bill_01").WaitingCondition);
        Assert.Equal(run.Id, (await QueueAsync(client, company, request)).Id);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Root(company), request with { Count = 2 })).StatusCode);
    }
    [Fact]
    public async Task Policy_revoked_after_queue_stops_the_actual_send()
    {
        using var factory = new SupplierBillFactory(); var (client, company, request) = await SetupAsync(factory); using var owned = client;
        var run = await QueueAsync(client, company, request);
        await TestCompanyPolicyTests.ConfigureAsync(client, company, new(1, [], [], []));
        await DispatchAsync(factory, company, run.Id);
        var state = (await client.GetFromJsonAsync<TestCompanySupplierBillRunDto>(Root(company) + $"/{run.Id}"))!;
        Assert.Equal("failed", state.Status); Assert.Equal(0, factory.Transport.SendCount);
        Assert.Contains(state.Steps, x => x.FailureMessage is not null);
    }
    [Fact]
    public async Task Foreign_mailboxes_and_non_owner_reads_and_mutations_are_rejected()
    {
        using var factory = new SupplierBillFactory(); var (client, company, request) = await SetupAsync(factory); using var owned = client;
        var foreign = await TestCompanyPolicyTests.CreateAsync(factory, "foreign-supplier"); using var foreignClient = foreign.Client;
        var foreignSender = await TestCompanyPolicyTests.SeedSenderAsync(factory, foreign.Company.CompanyId, MailboxProvider.StandardEmail);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root(company), request with { SenderConnectionId = foreignSender })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root(company), request with { ReceivingConnectionId = foreignSender })).StatusCode);
        var run = await QueueAsync(client, company, request);
        foreignClient.DefaultRequestHeaders.Remove("X-Company-Id"); foreignClient.DefaultRequestHeaders.Add("X-Company-Id", company.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await foreignClient.GetAsync(Root(company))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await foreignClient.PostAsJsonAsync(Root(company), request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await foreignClient.GetAsync(Root(company) + $"/{run.Id}/pdf/bill_01")).StatusCode);
        Assert.Equal(0, factory.Transport.SendCount);
    }
    [Fact]
    public async Task Ordinary_extraction_failure_never_creates_a_replacement_finance_bill()
    {
        using var factory = new SupplierBillFactory(); var (client, company, request) = await SetupAsync(factory); using var owned = client;
        factory.Transport.HideAttachment = true;
        var run = await QueueAsync(client, company, request); await DispatchAsync(factory, company, run.Id);
        var state = (await client.GetFromJsonAsync<TestCompanySupplierBillRunDto>(Root(company) + $"/{run.Id}"))!;
        Assert.NotEqual("completed", state.Status);
        await factory.SeedAsync(async db => { Assert.Empty(await db.FinanceBills.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync()); });
        await DispatchAsync(factory, company, run.Id); Assert.Equal(1, factory.Transport.SendCount);
    }
    [Theory]
    [InlineData(0)] [InlineData(6)]
    public async Task Bounded_input_is_rejected_before_enqueue(int count)
    {
        using var factory = new SupplierBillFactory(); var (client, company, request) = await SetupAsync(factory); using var owned = client;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root(company), request with { Count = count })).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<IReadOnlyList<TestCompanySupplierBillRunDto>>(Root(company)))!);
    }
    [Fact]
    public async Task Changed_sender_and_revoked_owner_stop_before_submission()
    {
        using var factory = new SupplierBillFactory(); var (client, company, request) = await SetupAsync(factory); using var owned = client;
        var run = await QueueAsync(client, company, request);
        await factory.SeedAsync(async db => { var sender = await db.MailboxConnections.IgnoreQueryFilters().SingleAsync(x => x.Id == request.SenderConnectionId); sender.UpdateMailboxProfile("changed@example.invalid", "Changed sender"); });
        await DispatchAsync(factory, company, run.Id); Assert.Equal(0, factory.Transport.SendCount);
        var blocked = (await client.GetFromJsonAsync<TestCompanySupplierBillRunDto>(Root(company) + $"/{run.Id}"))!;
        Assert.Equal("failed", blocked.Status);
        await factory.SeedAsync(async db => { var sender = await db.MailboxConnections.IgnoreQueryFilters().SingleAsync(x => x.Id == request.SenderConnectionId); sender.UpdateMailboxProfile("sender@example.invalid", "Restored sender"); });
        var next = await QueueAsync(client, company, request with { IdempotencyKey = "owner-revoked" });
        await factory.SeedAsync(async db => { var owner = await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Role == CompanyMembershipRole.Owner); owner.UpdateRole(CompanyMembershipRole.Employee); });
        await DispatchAsync(factory, company, next.Id); Assert.Equal(0, factory.Transport.SendCount);
        await factory.SeedAsync(async db => { var retained = await db.TestCompanyRuns.IgnoreQueryFilters().SingleAsync(x => x.Id == next.Id); Assert.Equal("failed", retained.Status); });
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Root(company))).StatusCode);
    }
    [Fact]
    public async Task Ordinary_review_rejection_stops_observation_without_resending()
    {
        using var factory = new SupplierBillFactory(); var (client, company, request) = await SetupAsync(factory); using var owned = client;
        var run = await QueueAsync(client, company, request); await DispatchAsync(factory, company, run.Id);
        var state = (await client.GetFromJsonAsync<TestCompanySupplierBillRunDto>(Root(company) + $"/{run.Id}"))!;
        var billId = state.Steps.SelectMany(x => x.Records).Single(x => x.RecordType == "detected_bill").RecordId;
        await factory.ExecuteScopeAsync(async scope =>
        {
            using var tenant = scope.ServiceProvider.GetRequiredService<VirtualCompany.Application.Auth.ICompanyExecutionScopeFactory>().BeginScope(company);
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var actor = await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Role == CompanyMembershipRole.Owner);
            await scope.ServiceProvider.GetRequiredService<IFinanceBillInboxService>().RejectAsync(new(company, billId, actor.UserId, "Owner", "Rejected during ordinary human review."), CancellationToken.None);
        });
        await DispatchAsync(factory, company, run.Id);
        state = (await client.GetFromJsonAsync<TestCompanySupplierBillRunDto>(Root(company) + $"/{run.Id}"))!;
        Assert.Equal("failed", state.Status); Assert.Equal(1, factory.Transport.SendCount);
        Assert.Contains(state.Steps, x => x.FailureMessage?.Contains("rejected") == true);
    }
    [Fact]
    public async Task Exhausted_pdf_preparation_is_visible_and_original_run_recovers_without_a_duplicate_submission()
    {
        var clock = new SupplierClock(); using var factory = new SupplierBillFactory(clock: clock);
        var (client, company, request) = await SetupAsync(factory); using var owned = client;
        var run = await QueueAsync(client, company, request); factory.DocumentStorage.FailNext(5);
        for (var i = 0; i < 5; i++)
        {
            await factory.ExecuteScopeAsync(async scope => await scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(CancellationToken.None));
            clock.Advance();
        }
        var failed = (await client.GetFromJsonAsync<TestCompanySupplierBillRunDto>(Root(company) + $"/{run.Id}"))!;
        Assert.Equal("failed", failed.Status); Assert.Contains(failed.Steps, x => x.WaitingCondition == "operator_review"); Assert.Equal(0, factory.Transport.SendCount);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync(Root(company) + $"/{run.Id}/observe", new { })).StatusCode);
        await factory.ExecuteScopeAsync(async scope => await scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(CancellationToken.None));
        var recovered = (await client.GetFromJsonAsync<TestCompanySupplierBillRunDto>(Root(company) + $"/{run.Id}"))!;
        Assert.Equal("waiting", recovered.Status); Assert.Equal(1, factory.Transport.SendCount); Assert.Equal(run.Id, recovered.Id);
    }
}

internal sealed class SupplierBillFactory : TestWebApplicationFactory
{
    internal SupplierBillTransport Transport { get; } = new();
    internal SupplierBillFactory(string? sql = null, TimeProvider? clock = null, IReadOnlyList<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>? interceptors = null, bool sqlRetries = false) : base(clock ?? TimeProvider.System, new Dictionary<string, string?> { ["TestCompanies:CreationEnabled"] = "true", ["Testing:SqlRetries"] = sqlRetries ? "true" : "false" }, dbInterceptors: interceptors, sqlServerConnectionString: sql) { }
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder); builder.ConfigureServices(services =>
        {
            services.RemoveAll<IMailboxTransport>(); services.AddSingleton<IMailboxTransport>(Transport);
        });
    }
}

internal sealed class SupplierClock : TimeProvider
{
    private DateTimeOffset utc = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => utc;
    public void Advance() => utc = utc.AddMinutes(2);
}

