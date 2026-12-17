using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Mailbox;
using VirtualCompany.Infrastructure.Persistence;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class AgentMailboxDeliveryTransportTests
{
    [Theory]
    [InlineData(MailboxProvider.Gmail)]
    [InlineData(MailboxProvider.Microsoft365)]
    public async Task It_submits_a_new_plain_text_message_from_the_matched_connection(MailboxProvider provider)
    {
        await using var scenario = await Scenario.CreateAsync(provider);
        var result = await scenario.Transport.SendAsync(scenario.Request, default);

        Assert.Equal(MailboxSubmissionOutcome.Accepted, result.Outcome);
        Assert.Equal("provider-reference", result.ProviderReference);
        Assert.Equal(scenario.Request.ConnectionId, scenario.Guard.LastContext!.ConnectionId);
        Assert.Equal(scenario.Request.Recipient, Assert.Single(scenario.Guard.LastContext.Recipients));

        using var payload = JsonDocument.Parse(scenario.ProviderRequest!);
        if (provider == MailboxProvider.Gmail)
        {
            Assert.Equal("https://gmail.googleapis.com/gmail/v1/users/me/messages/send", scenario.ProviderUri);
            Assert.Equal("https://www.googleapis.com/auth/gmail.send", Assert.Single(scenario.Lease.RequestedScopes));
            Assert.False(payload.RootElement.TryGetProperty("threadId", out _));
            var raw = WebEncoders.Base64UrlDecode(payload.RootElement.GetProperty("raw").GetString()!);
            using var stream = new MemoryStream(raw);
            var mime = MimeKit.MimeMessage.Load(stream);
            Assert.Equal(scenario.Request.Subject, mime.Subject);
            Assert.Equal(scenario.Request.Body, mime.TextBody!.TrimEnd('\r', '\n'));
            Assert.Equal(scenario.Request.SenderAddress, mime.From.Mailboxes.Single().Address);
            Assert.Equal(scenario.Request.Recipient, mime.To.Mailboxes.Single().Address);
            Assert.Equal(result.MessageId.Trim('<', '>'), mime.MessageId);
            Assert.Empty(mime.References);
        }
        else
        {
            Assert.Equal("https://graph.microsoft.com/v1.0/me/sendMail", scenario.ProviderUri);
            Assert.Equal("Mail.Send", Assert.Single(scenario.Lease.RequestedScopes));
            var message = payload.RootElement.GetProperty("message");
            Assert.Equal(scenario.Request.Subject, message.GetProperty("subject").GetString());
            Assert.Equal(scenario.Request.Body, message.GetProperty("body").GetProperty("content").GetString());
            Assert.Equal(scenario.Request.Recipient, message.GetProperty("toRecipients")[0].GetProperty("emailAddress").GetProperty("address").GetString());
            Assert.True(payload.RootElement.GetProperty("saveToSentItems").GetBoolean());
        }
    }

    [Fact]
    public async Task It_preserves_the_standard_mailbox_message_id_and_ambiguous_outcome()
    {
        await using var scenario = await Scenario.CreateAsync(MailboxProvider.StandardEmail);
        scenario.Smtp.Outcome = MailboxSubmissionOutcome.Ambiguous;

        var result = await scenario.Transport.SendAsync(scenario.Request, default);

        Assert.Equal(MailboxSubmissionOutcome.Ambiguous, result.Outcome);
        Assert.Null(result.ProviderReference);
        Assert.Null(scenario.ProviderUri);
        var envelope = Assert.IsType<MailboxOutboundMessage>(scenario.Smtp.Envelope);
        Assert.Equal(result.MessageId, envelope.MessageId);
        Assert.Equal(result.MessageId, scenario.Smtp.LookedUpMessageId);
        Assert.Equal(scenario.Request.SenderAddress, envelope.FromAddress);
        Assert.Equal(scenario.Request.Recipient, Assert.Single(envelope.To));
        Assert.Equal(scenario.Request.Subject, envelope.Subject);
        Assert.Equal(scenario.Request.Body, envelope.PlainTextBody);
        Assert.Null(envelope.InReplyTo);
    }

    [Fact]
    public async Task It_denies_cross_company_and_other_members_mailboxes_before_acquiring_a_token()
    {
        await using var scenario = await Scenario.CreateAsync(MailboxProvider.Gmail);
        var wrongCompany = scenario.Request with { CompanyId = scenario.OtherCompanyId };
        var wrongMember = scenario.Request with { UserId = scenario.OtherUserId };

        Assert.Equal(MailboxSubmissionOutcome.PermanentFailure, (await scenario.Transport.SendAsync(wrongCompany, default)).Outcome);
        Assert.Equal(MailboxSubmissionOutcome.PermanentFailure, (await scenario.Transport.SendAsync(wrongMember, default)).Outcome);
        Assert.Equal(MailboxSubmissionOutcome.PermanentFailure,
            (await scenario.Transport.SendAsync(scenario.Request with { SenderAddress = "other@example.test" }, default)).Outcome);

        scenario.Mailbox.SetStatus(MailboxConnectionStatus.Revoked);
        await scenario.Db.SaveChangesAsync();
        Assert.Equal(MailboxSubmissionOutcome.PermanentFailure,
            (await scenario.Transport.SendAsync(scenario.Request, default)).Outcome);
        scenario.Mailbox.SetStatus(MailboxConnectionStatus.Active);
        scenario.Mailbox.SetCapabilities(MailboxCapability.ReadMessages);
        await scenario.Db.SaveChangesAsync();
        Assert.Equal(MailboxSubmissionOutcome.PermanentFailure,
            (await scenario.Transport.SendAsync(scenario.Request, default)).Outcome);
        Assert.Equal(0, scenario.Lease.Calls);
        Assert.Null(scenario.ProviderUri);
    }

    [Fact]
    public async Task It_rejects_a_sender_losing_membership_while_acquiring_credentials()
    {
        await using var scenario = await Scenario.CreateAsync(MailboxProvider.Gmail);
        scenario.Lease.BeforeReturn = async () =>
        {
            scenario.Db.CompanyMemberships.Remove(scenario.Membership);
            await scenario.Db.SaveChangesAsync();
        };

        var result = await scenario.Transport.SendAsync(scenario.Request, default);

        Assert.Equal(MailboxSubmissionOutcome.PermanentFailure, result.Outcome);
        Assert.Equal(1, scenario.Lease.Calls);
        Assert.Null(scenario.ProviderUri);
    }

    [Fact]
    public async Task It_checks_the_company_email_policy_before_provider_submission()
    {
        await using var scenario = await Scenario.CreateAsync(MailboxProvider.Gmail);
        scenario.Guard.Allow = false;
        var result = await scenario.Transport.SendAsync(scenario.Request, default);

        Assert.Equal(MailboxSubmissionOutcome.PermanentFailure, result.Outcome);
        Assert.Equal("mailbox_sending_policy_denied", result.SafeFailureCode);
        Assert.Null(scenario.ProviderUri);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, MailboxSubmissionOutcome.Ambiguous)]
    [InlineData(HttpStatusCode.TooManyRequests, MailboxSubmissionOutcome.RetryableFailure)]
    [InlineData(HttpStatusCode.Unauthorized, MailboxSubmissionOutcome.AuthenticationRequired)]
    [InlineData(HttpStatusCode.BadRequest, MailboxSubmissionOutcome.PermanentFailure)]
    public async Task It_retries_only_an_explicit_temporary_provider_rejection(HttpStatusCode status, MailboxSubmissionOutcome expected)
    {
        await using var scenario = await Scenario.CreateAsync(MailboxProvider.Gmail);
        scenario.ProviderStatus = status;
        var result = await scenario.Transport.SendAsync(scenario.Request, default);

        Assert.Equal(expected, result.Outcome);
        Assert.Null(result.ProviderReference);
        Assert.DoesNotContain("private provider diagnostic", result.SafeFailureMessage);
    }

    private sealed class Scenario : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly HttpClient _client;

        private Scenario(SqliteConnection connection, VirtualCompanyDbContext db, CompanyMembership membership, MailboxConnection mailbox,
            Guid otherCompanyId, Guid otherUserId)
        {
            _connection = connection;
            Db = db;
            Membership = membership;
            Mailbox = mailbox;
            OtherCompanyId = otherCompanyId;
            OtherUserId = otherUserId;
            ProviderStatus = mailbox.Provider == MailboxProvider.Microsoft365 ? HttpStatusCode.Accepted : HttpStatusCode.OK;
            _client = new HttpClient(new CaptureHandler(async (message, ct) =>
            {
                ProviderUri = message.RequestUri!.AbsoluteUri;
                ProviderRequest = await message.Content!.ReadAsStringAsync(ct);
                var response = new HttpResponseMessage(ProviderStatus)
                {
                    Content = new StringContent(ProviderStatus == HttpStatusCode.OK
                        ? """{"id":"provider-reference"}"""
                        : "private provider diagnostic")
                };
                response.Headers.TryAddWithoutValidation("request-id", "provider-reference");
                return response;
            }));
            var options = new StaticOptions(new MailboxIntegrationOptions());
            var factory = new StaticHttpFactory(_client);
            IMailboxProviderClient adapter = mailbox.Provider switch
            {
                MailboxProvider.Microsoft365 => new Microsoft365MailboxProviderClient(factory, options),
                MailboxProvider.StandardEmail => new StandardMailboxProviderClient(new SingleTransportRegistry(Smtp)),
                _ => new GmailMailboxProviderClient(factory, options, NullLogger<GmailMailboxProviderClient>.Instance)
            };
            Lease = new RecordingLease(mailbox);
            Transport = new AgentMailboxDeliveryTransport(db, new MailboxProviderRegistry([adapter]), Lease, Guard);
            Request = new AgentMailboxDeliveryRequest(mailbox.CompanyId, mailbox.UserId, mailbox.Id, "customer@example.test",
                "Mötesunderlag", "Här finns underlaget.", "agent-draft-example-v1") { SenderAddress = mailbox.EmailAddress };
        }

        public VirtualCompanyDbContext Db { get; }
        public CompanyMembership Membership { get; }
        public MailboxConnection Mailbox { get; }
        public Guid OtherCompanyId { get; }
        public Guid OtherUserId { get; }
        public RecordingLease Lease { get; }
        public RecordingGuard Guard { get; } = new();
        public RecordingSmtpTransport Smtp { get; } = new();
        public AgentMailboxDeliveryTransport Transport { get; }
        public AgentMailboxDeliveryRequest Request { get; }
        public string? ProviderUri { get; private set; }
        public string? ProviderRequest { get; private set; }
        public HttpStatusCode ProviderStatus { get; set; }

        public static async Task<Scenario> CreateAsync(MailboxProvider provider)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new VirtualCompanyDbContext(new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();
            var company = new Company(Guid.NewGuid(), "Mailbox company");
            var otherCompany = new Company(Guid.NewGuid(), "Other mailbox company");
            var user = new User(Guid.NewGuid(), "owner@example.test", "Sender", "test", "sender");
            var otherUser = new User(Guid.NewGuid(), "other@example.test", "Other member", "test", "other");
            var membership = new CompanyMembership(Guid.NewGuid(), company.Id, user.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active);
            var mailbox = new MailboxConnection(Guid.NewGuid(), company.Id, user.Id, provider, "sender@example.test");
            mailbox.SetStatus(MailboxConnectionStatus.Active);
            mailbox.SetCapabilities(MailboxCapability.SendMessages);
            db.AddRange(company, otherCompany, user, otherUser, membership, mailbox,
                new CompanyMembership(Guid.NewGuid(), company.Id, otherUser.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), otherCompany.Id, user.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            await db.SaveChangesAsync();
            return new Scenario(connection, db, membership, mailbox, otherCompany.Id, otherUser.Id);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class RecordingLease(MailboxConnection mailbox) : IMailboxOAuthAccessTokenLeaseService
    {
        public int Calls { get; private set; }
        public IReadOnlyCollection<string> RequestedScopes { get; private set; } = [];
        public Func<Task>? BeforeReturn { get; set; }

        public async Task<MailboxOAuthAccessTokenLease> AcquireAsync(Guid companyId, Guid connectionId,
            IReadOnlyCollection<string> requiredScopes, CancellationToken cancellationToken)
        {
            Calls++;
            RequestedScopes = requiredScopes;
            if (BeforeReturn is { } callback)
                await callback();
            var token = mailbox.Provider == MailboxProvider.StandardEmail
                ? EncodeTestSmtpContext(mailbox)
                : "unit-test-token";
            return new MailboxOAuthAccessTokenLease(mailbox.Id, mailbox.CompanyId, mailbox.Provider, mailbox.EmailAddress,
                token, null, requiredScopes);
        }

        private static string EncodeTestSmtpContext(MailboxConnection mailbox)
        {
            var session = new MailboxTransportContext(mailbox.CompanyId, mailbox.Id, mailbox.EmailAddress,
                new MailboxTransportSettings(new("imap.example.test", 993, MailboxTlsMode.ImplicitTls),
                    new("smtp.example.test", 587, MailboxTlsMode.StartTls)),
                new MailboxCredentialLease(MailboxAuthenticationType.ApplicationPassword, mailbox.EmailAddress, "unit-test-password"));
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(session)));
        }
    }

    private sealed class RecordingGuard : ITestCompanyExternalActionGuard
    {
        public bool Allow { get; set; } = true;
        public TestCompanyEmailExecutionContext? LastContext { get; private set; }

        public Task<bool> IsBlockedAsync(Guid companyId, CancellationToken cancellationToken) => Task.FromResult(!Allow);

        public Task<TestCompanyActionDecision> EvaluateDispatchAsync(Guid companyId, TestCompanyActionKind kind, CancellationToken cancellationToken) =>
            Task.FromResult(new TestCompanyActionDecision(Allow, "test", "test"));

        public Task<TestCompanyActionDecision> EvaluateEmailAsync(TestCompanyEmailExecutionContext context, string? credential, CancellationToken cancellationToken)
        {
            LastContext = context;
            return Task.FromResult(new TestCompanyActionDecision(Allow, "test", "test"));
        }
    }

    private sealed class CaptureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request, cancellationToken);
    }

    private sealed class SingleTransportRegistry(IMailboxTransport transport) : IMailboxTransportRegistry
    {
        public IMailboxTransport Resolve(string transportKey) => transport;
    }

    private sealed class RecordingSmtpTransport : IMailboxTransport
    {
        public string TransportKey => "smtp-test";
        public MailboxOutboundMessage? Envelope { get; private set; }
        public string? LookedUpMessageId { get; private set; }
        public MailboxSubmissionOutcome Outcome { get; set; } = MailboxSubmissionOutcome.Accepted;

        public Task<MailboxSubmissionResult> SendAsync(MailboxTransportContext context, MailboxOutboundMessage message, CancellationToken ct)
        {
            Envelope = message;
            return Task.FromResult(new MailboxSubmissionResult(Outcome, message.MessageId,
                Outcome == MailboxSubmissionOutcome.Accepted ? "smtp-reference" : null,
                Outcome == MailboxSubmissionOutcome.Ambiguous ? "smtp_delivery_ambiguous" : null, null));
        }

        public Task<string?> FindSentMessageAsync(MailboxTransportContext context, string messageId, CancellationToken ct)
        {
            LookedUpMessageId = messageId;
            return Task.FromResult<string?>(null);
        }

        public Task<MailboxTransportHealthResult> TestAsync(MailboxTransportContext context, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<MailboxTransportFolder>> ListFoldersAsync(MailboxTransportContext context, CancellationToken ct) => throw new NotSupportedException();
        public Task<MailboxIncrementalPage> ReadIncrementalAsync(MailboxTransportContext context, MailboxIncrementalQuery request, CancellationToken ct) => throw new NotSupportedException();
        public Task<MailboxInboundMessage> GetMessageAsync(MailboxTransportContext context, MailboxMessageFetchRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<MailboxAttachmentContent?> GetAttachmentAsync(MailboxTransportContext context, MailboxAttachmentFetchRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<MailboxSubmissionResult> CreateDraftAsync(MailboxTransportContext context, MailboxOutboundMessage message, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class StaticHttpFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StaticOptions(MailboxIntegrationOptions value) : IOptionsMonitor<MailboxIntegrationOptions>
    {
        public MailboxIntegrationOptions CurrentValue => value;
        public MailboxIntegrationOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<MailboxIntegrationOptions, string?> listener) => null;
    }
}
