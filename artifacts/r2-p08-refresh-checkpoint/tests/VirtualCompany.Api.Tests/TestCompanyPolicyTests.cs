using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Security;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Mailbox;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Support;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyPolicyTests
{
    internal static async Task<(HttpClient Client, CreateTestCompanyResult Company)> CreateAsync(TestWebApplicationFactory factory, string subject = "policy-owner")
    {
        var client = TestCompanyProvisioningTests.Client(factory, subject);
        var response = await client.PostAsJsonAsync("/api/test-companies", new CreateTestCompanyRequest("policy-company", "Policy test company", true));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var company = (await response.Content.ReadFromJsonAsync<CreateTestCompanyResult>())!;
        client.DefaultRequestHeaders.Add("X-Company-Id", company.CompanyId.ToString());
        return (client, company);
    }

    internal static async Task<Guid> SeedSenderAsync(TestWebApplicationFactory factory, Guid companyId, MailboxProvider provider = MailboxProvider.Gmail, MailboxPurpose purpose = MailboxPurpose.Support)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var encryption = scope.ServiceProvider.GetRequiredService<IFieldEncryptionService>();
        var owner = await db.CompanyMemberships.SingleAsync(x => x.CompanyId == companyId && x.Role == CompanyMembershipRole.Owner);
        var id = Guid.NewGuid();
        var mailbox = new MailboxConnection(id, companyId, owner.UserId!.Value, provider, "sender@example.invalid", purpose: purpose);
        mailbox.SetStatus(MailboxConnectionStatus.Active);
        mailbox.SetCapabilities(MailboxCapability.SendMessages | MailboxCapability.ReadMessages);
        if (provider == MailboxProvider.StandardEmail)
        {
            mailbox.ConfigureStandardConnection("manual", MailboxAuthenticationType.ApplicationPassword, "sender@example.invalid",
                "imap.example.invalid", 993, MailboxTlsMode.ImplicitTls, "smtp.example.invalid", 465, MailboxTlsMode.ImplicitTls,
                MailboxCapability.SendMessages | MailboxCapability.CreateDrafts);
            mailbox.StoreEncryptedCredentials(null, null, null, [], encryption.Encrypt(companyId, StandardMailboxCredentialPurposes.ApplicationPassword(id), "controlled-credential"));
        }
        else
        {
            var external = new ExternalAccountConnection(Guid.NewGuid(), companyId, owner.UserId.Value,
                provider == MailboxProvider.Gmail ? ExternalAccountProvider.Google : ExternalAccountProvider.Microsoft365,
                "sender@example.invalid", "Sender", "controlled-account", $"test-account:{id:N}");
            external.SetStatus(ExternalConnectionStatus.Active);
            external.StoreEncryptedCredentials(encryption.Encrypt(companyId, external.CredentialPurpose("access_token"), "controlled-credential"),
                null, DateTime.UtcNow.AddHours(2), provider == MailboxProvider.Gmail ? ["https://www.googleapis.com/auth/gmail.modify", "https://www.googleapis.com/auth/gmail.send", "https://www.googleapis.com/auth/gmail.readonly"] : ["Mail.Read", "Mail.Send"]);
            db.ExternalAccountConnections.Add(external);
            mailbox.LinkExternalAccount(external.Id);
        }
        db.MailboxConnections.Add(mailbox);
        await db.SaveChangesAsync();
        return id;
    }

    internal static UpdateTestCompanyPolicyRequest Policy(Guid connection, long revision = 0) =>
        new(revision, [TestCompanyEmailActions.Send], ["recipient@example.invalid"], [connection]);

    internal static async Task<TestCompanyPolicyDto> ConfigureAsync(HttpClient client, Guid companyId, UpdateTestCompanyPolicyRequest request)
    {
        var response = await client.PutAsJsonAsync($"/api/test-companies/{companyId}/policy", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TestCompanyPolicyDto>())!;
    }

    [Fact]
    public async Task Owner_configures_versioned_policy_and_stale_update_cannot_overwrite_it()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await CreateAsync(factory); using var owner = client;
        var before = await owner.GetFromJsonAsync<TestCompanyPolicyDto>($"/api/test-companies/{company.CompanyId}/policy");
        Assert.Equal(0, before!.Revision); Assert.False(before.EmailReady);
        var connection = await SeedSenderAsync(factory, company.CompanyId);
        var updated = await ConfigureAsync(owner, company.CompanyId, Policy(connection));
        Assert.Equal(1, updated.Revision); Assert.True(updated.EmailReady);
        var stale = await owner.PutAsJsonAsync($"/api/test-companies/{company.CompanyId}/policy", Policy(connection));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains(TestCompanyPolicyReasonCodes.Conflict, await stale.Content.ReadAsStringAsync());
        var profile = await owner.GetFromJsonAsync<TestCompanyProfileDto>($"/api/test-companies/{company.CompanyId}/profile");
        Assert.False(profile!.ExternalActionsBlocked);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.Single(await db.AuditEvents.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId && x.Action == "company.test_policy_updated").ToListAsync());
    }

    [Fact]
    public async Task Policy_rejects_foreign_connections_unsupported_categories_and_non_owner_access()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await CreateAsync(factory); using var owner = client;
        var (otherClient, otherCompany) = await CreateAsync(factory, "foreign-owner"); using var foreign = otherClient;
        var foreignConnection = await SeedSenderAsync(factory, otherCompany.CompanyId);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"/api/test-companies/{company.CompanyId}/policy", Policy(foreignConnection))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"/api/test-companies/{company.CompanyId}/policy", new UpdateTestCompanyPolicyRequest(0, ["payments"], [], []))).StatusCode);
        foreign.DefaultRequestHeaders.Remove("X-Company-Id"); foreign.DefaultRequestHeaders.Add("X-Company-Id", company.CompanyId.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await foreign.GetAsync($"/api/test-companies/{company.CompanyId}/policy")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await foreign.PutAsJsonAsync($"/api/test-companies/{company.CompanyId}/policy", new UpdateTestCompanyPolicyRequest(0, [], [], []))).StatusCode);
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        (await db.CompanyMemberships.SingleAsync(x => x.CompanyId == company.CompanyId)).UpdateRole(CompanyMembershipRole.Admin); await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync($"/api/test-companies/{company.CompanyId}/policy")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PutAsJsonAsync($"/api/test-companies/{company.CompanyId}/policy", new UpdateTestCompanyPolicyRequest(0, [], [], []))).StatusCode);
    }

    [Theory]
    [InlineData(MailboxProvider.Gmail)]
    [InlineData(MailboxProvider.Microsoft365)]
    public async Task Actual_provider_checks_recipient_binding_and_credential_before_http(MailboxProvider provider)
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await CreateAsync(factory); using var owner = client;
        var connection = await SeedSenderAsync(factory, company.CompanyId, provider);
        await ConfigureAsync(owner, company.CompanyId, Policy(connection));
        using var scope = factory.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<IMailboxProviderRegistry>().Resolve(provider);
        var request = new MailboxReplyExecutionRequest(company.CompanyId, connection, provider.ToStorageValue(), "original", null, null,
            "recipient@example.invalid", null, "Controlled test", "Controlled body", "send-key");
        Assert.Equal("sent", (await sender.SendReplyAsync("controlled-credential", request, default)).Status);
        Assert.Single(factory.Handler.Requests);
        if (provider == MailboxProvider.Gmail)
        {
            var injection = await Assert.ThrowsAsync<MailboxProviderExecutionException>(() => sender.SendReplyAsync("controlled-credential",
                request with { Subject = "Subject\r\nBcc: foreign@example.invalid" }, default));
            Assert.Equal("mailbox_invalid_header", injection.Code);
            Assert.Single(factory.Handler.Requests);
        }
        var recipient = await Assert.ThrowsAsync<MailboxProviderExecutionException>(() => sender.SendReplyAsync("controlled-credential", request with { ToEmail = "foreign@example.invalid" }, default));
        Assert.Equal(TestCompanyPolicyReasonCodes.RecipientDenied, recipient.Code);
        var credential = await Assert.ThrowsAsync<MailboxProviderExecutionException>(() => sender.SendReplyAsync("wrong-credential", request, default));
        Assert.Equal(TestCompanyPolicyReasonCodes.BindingChanged, credential.Code);
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var external = await db.ExternalAccountConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.CompanyId);
        external.UpdateProfile("different@example.invalid", null, "another-account"); await db.SaveChangesAsync();
        var binding = await Assert.ThrowsAsync<MailboxProviderExecutionException>(() => sender.SendReplyAsync("controlled-credential", request, default));
        Assert.Equal(TestCompanyPolicyReasonCodes.BindingChanged, binding.Code);
        Assert.Single(factory.Handler.Requests);
    }

    [Fact]
    public async Task Complete_smtp_envelope_endpoint_and_secret_are_rechecked_and_revocation_takes_effect()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await CreateAsync(factory); using var owner = client;
        var connection = await SeedSenderAsync(factory, company.CompanyId, MailboxProvider.StandardEmail);
        await ConfigureAsync(owner, company.CompanyId, Policy(connection));
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var mailbox = await db.MailboxConnections.IgnoreQueryFilters().SingleAsync(x => x.Id == connection);
        var context = StandardMailboxSessionCodec.Decode(StandardMailboxSessionCodec.Create(mailbox, scope.ServiceProvider.GetRequiredService<IFieldEncryptionService>()));
        var guard = scope.ServiceProvider.GetRequiredService<ITestCompanyExternalActionGuard>();
        var input = new TestCompanyEmailExecutionContext(company.CompanyId, connection, "standard_email", ["recipient@example.invalid"], false,
            context.EmailAddress, TestCompanyMailboxBinding.TransportFingerprint(context));
        Assert.True((await guard.EvaluateEmailAsync(input, context.Credential.Secret, default)).Allowed);
        var transport = scope.ServiceProvider.GetRequiredService<IMailboxTransportRegistry>().Resolve("mailkit");
        var message = new MailboxOutboundMessage("<controlled@example.invalid>", context.EmailAddress, ["recipient@example.invalid"], [], ["unapproved@example.invalid"], "Subject", "Body", null, null, [], []);
        var denied = await Assert.ThrowsAsync<MailboxProviderExecutionException>(() => transport.SendAsync(context, message, default));
        Assert.Equal(TestCompanyPolicyReasonCodes.RecipientDenied, denied.Code);
        var changed = context with { Settings = context.Settings with { Smtp = context.Settings.Smtp with { Host = "foreign.example.invalid" } } };
        var endpoint = await guard.EvaluateEmailAsync(input with { TransportFingerprint = TestCompanyMailboxBinding.TransportFingerprint(changed) }, context.Credential.Secret, default);
        Assert.Equal(TestCompanyPolicyReasonCodes.BindingChanged, endpoint.ReasonCode);
        await ConfigureAsync(owner, company.CompanyId, new(1, [], [], []));
        Assert.Equal(TestCompanyReasonCodes.ExternalActionsDisabled, (await guard.EvaluateEmailAsync(input, context.Credential.Secret, default)).ReasonCode);
    }

    [Fact]
    public async Task Internal_notifications_dispatch_but_queued_email_and_payments_stop_when_policy_is_revoked()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await CreateAsync(factory); using var owner = client;
        var connection = await SeedSenderAsync(factory, company.CompanyId);
        await ConfigureAsync(owner, company.CompanyId, Policy(connection));
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var ownerId = (await db.CompanyMemberships.SingleAsync(x => x.CompanyId == company.CompanyId)).UserId!.Value;
        var outbox = scope.ServiceProvider.GetRequiredService<ICompanyOutboxEnqueuer>();
        outbox.Enqueue(company.CompanyId, CompanyOutboxTopics.NotificationDeliveryRequested, new NotificationDeliveryRequestedMessage(company.CompanyId,
            "workflow_failure", "normal", "Test task", "Internal notification", "task", null, null, ownerId, null, null, null, "internal-key", null), idempotencyKey: "internal-key");
        outbox.Enqueue(company.CompanyId, CompanyOutboxTopics.CustomerInvoiceEmailDeliveryRequested, new CustomerInvoiceEmailDeliveryRequestedMessage(company.CompanyId, Guid.NewGuid(), null), idempotencyKey: "queued-email");
        outbox.Enqueue(company.CompanyId, CompanyOutboxTopics.PaymentBatchSubmissionRequested, new PaymentBatchSubmissionRequestedMessage(company.CompanyId, Guid.NewGuid(), null), idempotencyKey: "queued-payment");
        await db.SaveChangesAsync();
        await ConfigureAsync(owner, company.CompanyId, new(1, [], [], []));
        await scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(default);
        db.ChangeTracker.Clear();
        var records = await db.CompanyOutboxMessages.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync();
        Assert.True(await db.CompanyNotifications.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId && x.DedupeKey.StartsWith("internal-key:")) == 1,
            string.Join("\n", records.Select(x => $"{x.Topic}: {x.LastError}")));
        Assert.Equal(CompanyOutboxMessageStatus.Dispatched, records.Single(x => x.IdempotencyKey == "internal-key").Status);
        Assert.Equal(CompanyOutboxMessageStatus.Failed, records.Single(x => x.IdempotencyKey == "queued-email").Status);
        Assert.Contains("test_company_simulated_binding_denied", records.Single(x => x.IdempotencyKey == "queued-payment").LastError);
        Assert.Empty(factory.Handler.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Real_support_dispatcher_rechecks_approval_and_uses_approved_provider_route(bool approved)
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await CreateAsync(factory); using var owner = client;
        var connection = await SeedSenderAsync(factory, company.CompanyId);
        await ConfigureAsync(owner, company.CompanyId, Policy(connection));
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var ownerId = (await db.CompanyMemberships.SingleAsync(x => x.CompanyId == company.CompanyId)).UserId!.Value;
        var caseId = Guid.NewGuid(); var draftId = Guid.NewGuid();
        db.SupportCases.Add(new SupportCase(caseId, company.CompanyId, "POLICY-1", "Controlled test", "Question", "manual"));
        var draft = new SupportReplyDraft(draftId, company.CompanyId, caseId, "Thank you. We will review your question.", "Helpful", .9m, .9m, null, "[]", null, ownerId);
        if (approved) draft.Approve(ownerId);
        db.SupportReplyDrafts.Add(draft); await db.SaveChangesAsync();
        var work = new SupportReplyDeliveryRequestedMessage(company.CompanyId, caseId, draftId, ownerId, false, false,
            connection, "recipient@example.invalid", null, "Subject", "original", null, null, "support-send", null);
        var outbox = scope.ServiceProvider.GetRequiredService<ICompanyOutboxEnqueuer>();
        outbox.Enqueue(company.CompanyId, CompanyOutboxTopics.SupportReplyDeliveryRequested, work, idempotencyKey: work.IdempotencyKey);
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(default);
        db.ChangeTracker.Clear();
        Assert.True(factory.Handler.Requests.Count == (approved ? 1 : 0),
            string.Join("\n", (await db.CompanyOutboxMessages.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync()).Select(x => x.LastError)));
        Assert.Equal(approved, (await db.SupportReplyDrafts.IgnoreQueryFilters().SingleAsync(x => x.Id == draftId)).SentUtc.HasValue);
    }

    [Fact]
    public async Task Unsupported_direct_accounting_payment_electronic_and_calendar_paths_stop_before_provider_access()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await CreateAsync(factory); using var owner = client;
        using var scope = factory.Services.CreateScope();
        var fortnox = scope.ServiceProvider.GetRequiredService<IFortnoxApiClient>();
        Assert.Equal("test_company_accounting_operation_unsupported",
            (await Assert.ThrowsAsync<TestCompanyException>(() => fortnox.GetCompanyInformationAsync(new(company.CompanyId), default))).Code);
        var payment = scope.ServiceProvider.GetServices<IPaymentInitiationProvider>().Single(x => x.Descriptor.ProviderKey == "enable-banking");
        Assert.Equal(TestCompanyPolicyReasonCodes.Unsupported,
            (await Assert.ThrowsAsync<TestCompanyException>(() => payment.SubmitAsync(new(company.CompanyId, Guid.NewGuid(), "payment", "institution", "consent", null!,
                new Uri("https://example.invalid/return"), new Uri("https://example.invalid/hook"), []), default))).Code);
        var electronic = scope.ServiceProvider.GetServices<ICustomerInvoiceElectronicDeliveryProvider>().Single();
        Assert.Equal(TestCompanyPolicyReasonCodes.Unsupported,
            (await Assert.ThrowsAsync<TestCompanyException>(() => electronic.ProcessAsync(company.CompanyId, Guid.NewGuid(), default))).Code);
        var calendars = scope.ServiceProvider.GetRequiredService<VirtualCompany.Application.Sales.ICalendarProviderRegistry>();
        var context = new VirtualCompany.Application.Sales.CalendarProviderContext(company.CompanyId, Guid.NewGuid(), ExternalAccountProvider.Google,
            "sender@example.invalid", "controlled-credential", "primary");
        Assert.Equal(TestCompanyPolicyReasonCodes.Unsupported,
            (await Assert.ThrowsAsync<TestCompanyException>(() => calendars.Resolve(ExternalAccountProvider.Google).CancelMeetingAsync(context, "event", "cancel", default))).Code);
        Assert.Empty(factory.Handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Queued_support_rechecks_changed_binding_and_retry_rechecks_revoked_policy(bool retry)
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await CreateAsync(factory); using var owner = client;
        var connection = await SeedSenderAsync(factory, company.CompanyId);
        await ConfigureAsync(owner, company.CompanyId, Policy(connection));
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var ownerId = (await db.CompanyMemberships.SingleAsync(x => x.CompanyId == company.CompanyId)).UserId!.Value;
        var caseId = Guid.NewGuid(); var draftId = Guid.NewGuid();
        db.SupportCases.Add(new SupportCase(caseId, company.CompanyId, "POLICY-RETRY", "Controlled retry", "Question", "manual"));
        var draft = new SupportReplyDraft(draftId, company.CompanyId, caseId, "A controlled answer.", "Helpful", .9m, .9m, null, "[]", null, ownerId);
        draft.Approve(ownerId); db.SupportReplyDrafts.Add(draft);
        var work = new SupportReplyDeliveryRequestedMessage(company.CompanyId, caseId, draftId, ownerId, false, false,
            connection, "recipient@example.invalid", null, "Subject", "original", null, null, "retry-send", null);
        scope.ServiceProvider.GetRequiredService<ICompanyOutboxEnqueuer>().Enqueue(company.CompanyId, CompanyOutboxTopics.SupportReplyDeliveryRequested, work, idempotencyKey: work.IdempotencyKey);
        await db.SaveChangesAsync();
        var processor = scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>();
        if (retry)
        {
            factory.Handler.FailureResponsesRemaining = 1;
            await processor.DispatchPendingAsync(default);
            Assert.Single(factory.Handler.Requests);
            await ConfigureAsync(owner, company.CompanyId, new(1, [], [], []));
        }
        else
        {
            var external = await db.ExternalAccountConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.CompanyId);
            external.UpdateProfile("different@example.invalid", null, "changed-account"); await db.SaveChangesAsync();
        }
        await processor.DispatchPendingAsync(default);
        db.ChangeTracker.Clear();
        var record = await db.CompanyOutboxMessages.IgnoreQueryFilters().SingleAsync(x => x.IdempotencyKey == work.IdempotencyKey);
        Assert.Equal(CompanyOutboxMessageStatus.Failed, record.Status);
        Assert.Contains(retry ? TestCompanyReasonCodes.ExternalActionsDisabled : TestCompanyPolicyReasonCodes.BindingChanged, record.LastError);
        Assert.Equal(retry ? 1 : 0, factory.Handler.Requests.Count);
        Assert.Null((await db.SupportReplyDrafts.IgnoreQueryFilters().SingleAsync(x => x.Id == draftId)).SentUtc);
        Assert.Contains(await db.AuditEvents.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync(),
            x => x.Action == "company.test_external_action_blocked");
    }

    [Fact]
    public async Task Owner_removal_and_missing_profile_fail_closed_and_ordinary_companies_keep_their_policy()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, company) = await CreateAsync(factory); using var owner = client;
        var connection = await SeedSenderAsync(factory, company.CompanyId);
        await ConfigureAsync(owner, company.CompanyId, Policy(connection));
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var guard = scope.ServiceProvider.GetRequiredService<ITestCompanyExternalActionGuard>();
        (await db.CompanyMemberships.SingleAsync(x => x.CompanyId == company.CompanyId)).UpdateStatus(CompanyMembershipStatus.Revoked); await db.SaveChangesAsync();
        Assert.Equal(TestCompanyPolicyReasonCodes.OwnerRemoved, (await guard.EvaluateDispatchAsync(company.CompanyId, TestCompanyActionKind.EmailDispatch, default)).ReasonCode);
        var ordinary = new Company(Guid.NewGuid(), "Ordinary company"); db.Companies.Add(ordinary); await db.SaveChangesAsync();
        Assert.True((await guard.EvaluateDispatchAsync(ordinary.Id, TestCompanyActionKind.UnsupportedExternal, default)).Allowed);
        Assert.Equal(TestCompanyPolicyReasonCodes.MissingContext, (await guard.EvaluateDispatchAsync(Guid.NewGuid(), TestCompanyActionKind.InternalWorkflow, default)).ReasonCode);
        var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.CompanyId); db.Remove(profile); await db.SaveChangesAsync();
        Assert.Equal(TestCompanyPolicyReasonCodes.MissingProfile, (await guard.EvaluateDispatchAsync(company.CompanyId, TestCompanyActionKind.InternalWorkflow, default)).ReasonCode);
    }
}

internal sealed class TestCompanyPolicyFactory : TestWebApplicationFactory
{
    internal CapturingPolicyHttpHandler Handler { get; } = new();
    internal TestCompanyPolicyFactory(string? sql = null, TimeProvider? clock = null) : base(clock ?? TimeProvider.System,
        new Dictionary<string, string?> { ["TestCompanies:CreationEnabled"] = "true" }, sqlServerConnectionString: sql) { }
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(services =>
        {
            services.AddHttpClient(GmailMailboxProviderClient.ClientName).ConfigurePrimaryHttpMessageHandler(() => Handler);
            services.AddHttpClient(Microsoft365MailboxProviderClient.ClientName).ConfigurePrimaryHttpMessageHandler(() => Handler);
            // Safety content evaluation has separate coverage. This fixture exercises the real approval and delivery dispatcher.
            services.AddScoped<ISupportReplyDeliveryDispatcher>(sp => new SupportReplyDeliveryDispatcher(
                sp.GetRequiredService<VirtualCompanyDbContext>(), sp.GetRequiredService<VirtualCompany.Application.Support.ISupportOutboundEmailSender>(),
                sp.GetRequiredService<IAuditEventWriter>(), TimeProvider.System));
        });
    }
}

internal sealed class CapturingPolicyHttpHandler : HttpMessageHandler
{
    internal ConcurrentQueue<string> Requests { get; } = new();
    internal int FailureResponsesRemaining;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Enqueue(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
        if (FailureResponsesRemaining > 0 && Interlocked.Decrement(ref FailureResponsesRemaining) >= 0)
            return new(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{\"error\":\"controlled outage\"}") };
        return new(HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"controlled-message\",\"threadId\":\"thread\"}", Encoding.UTF8, "application/json") };
    }
}
