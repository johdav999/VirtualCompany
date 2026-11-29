using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Support;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Support;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Api.Tests;

// Only the external Discord boundary is controlled. API, authorization,
// tenancy, persistence, triage, knowledge, approval and outbox remain composed.
public sealed class SupportDiscordFixture : TestWebApplicationFactory
{
    public static readonly Guid Company = Guid.Parse("91919191-9191-9191-9191-919191919191");
    public static readonly Guid Other = Guid.Parse("92929292-9292-9292-9292-929292929292");
    public static readonly Guid Owner = Guid.Parse("93939393-9393-9393-9393-939393939393");
    public const string Guild = "100000000000000001", Lobby = "100000000000000002", Role = "100000000000000003", Customer = "100000000000000004", Bot = "100000000000000005", App = "100000000000000006";
    private static readonly Ed25519PrivateKeyParameters SigningKey = new(Enumerable.Range(1, 32).Select(x => (byte)x).ToArray(), 0);
    public readonly ControlledDiscordApi Discord;
    private readonly IAgentReasoningGateway? _reasoning;
    public SupportDiscordFixture(string? sql = null, IAgentReasoningGateway? reasoning = null, TimeProvider? clock = null,
        bool sqlRetries = false, ControlledDiscordApi? discord = null)
        : base(clock ?? TimeProvider.System, Configuration(sqlRetries), sqlServerConnectionString: sql)
    {
        _reasoning = reasoning;
        Discord = discord ?? new();
    }

    private static Dictionary<string, string?> Configuration(bool sqlRetries) => new()
    {
        ["Testing:SqlRetries"] = sqlRetries ? "true" : "false",
        ["SupportDiscord:Enabled"] = "true", ["SupportDiscord:ApplicationId"] = App,
        ["SupportDiscord:PublicKey"] = Convert.ToHexString(SigningKey.GeneratePublicKey().GetEncoded()),
        ["SupportDiscord:ClientSecret"] = "controlled-test-secret", ["SupportDiscord:BotToken"] = "controlled-test-bot",
        ["SupportDiscord:RedirectUri"] = "http://localhost:5341/api/support/discord/oauth/callback", ["SupportDiscord:WebBaseUrl"] = "http://localhost:5342"
    };
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                var root = Path.Combine(directory.FullName, "src", "VirtualCompany.Api");
                if (!Directory.Exists(root)) continue;
                builder.UseContentRoot(root); break;
            }
        }
        builder.ConfigureServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IDiscordSupportApi>(Discord));
            if (_reasoning is not null) services.Replace(ServiceDescriptor.Singleton<IAgentReasoningGateway>(_reasoning));
        });
    }
    public Task SeedCompanyAsync() => SeedAsync(db =>
    {
        var owner = new User(Owner, "discord-owner@example.com", "Support owner", "dev-header", "discord-owner");
        var restricted = new User(Guid.NewGuid(), "discord-member@example.com", "Restricted member", "dev-header", "discord-member");
        db.Users.AddRange(owner, restricted);
        foreach (var id in new[] { Company, Other })
        {
            var company = new Company(id, id == Company ? "Discord Support UAT" : "Other support company");
            company.UpdateWorkspaceProfile(company.Name, null, null, "Europe/Stockholm", "SEK", "en-GB", "SE");
            company.CompleteOnboarding(1, null, "{}");
            company.SetFinanceSeedStatus(FinanceSeedingState.Seeded, DateTime.UtcNow, DateTime.UtcNow);
            db.Companies.Add(company);
            var membership = new CompanyMembership(Guid.NewGuid(), id, Owner, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active);
            db.CompanyMemberships.Add(membership);
            db.CompanyResponsibilityAssignments.Add(new(Guid.NewGuid(), id, ResponsibilityArea.CustomerSupport,
                ResponsibilityAssignmentKind.Primary, membership.Id, null, AgentAutonomyLevel.Level1, null, null));
        }
        db.CompanyMemberships.Add(new(Guid.NewGuid(), Company, restricted.Id, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
        var document = new CompanyKnowledgeDocument(Guid.NewGuid(), Company, "Account access help", CompanyKnowledgeDocumentType.Policy,
            "companies/discord/knowledge/access.txt", null, "access.txt", "text/plain", ".txt", 128,
            accessScope: new(Company, CompanyKnowledgeDocumentAccessScope.CompanyVisibility));
        document.MarkScanClean(); document.MarkProcessing(); document.MarkProcessed();
        document.MarkIndexed("account access help customer recovery", 1, 1, "test-provider", "test", "v1", 3, "discord-access-v1");
        db.CompanyKnowledgeDocuments.Add(document);
        db.CompanyKnowledgeChunks.Add(new(Guid.NewGuid(), Company, document.Id, 1, 0,
            "For account access help, use the secure account recovery page. Keep account and billing details in verified channels.",
            "[1,0,0]", "test-provider", "test", "v1", 3, sourceReference: "discord-access:1"));
        return Task.CompletedTask;
    });
    public HttpClient Client(string subject = "discord-owner", Guid? company = null)
    {
        var client = CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Dev-Auth-Subject", subject);
        client.DefaultRequestHeaders.Add("X-Dev-Auth-Email", subject + "@example.com");
        client.DefaultRequestHeaders.Add("X-Company-Id", (company ?? Company).ToString());
        return client;
    }
    public async Task<SupportDiscordSettings> ConnectAsync()
    {
        using var client = Client();
        var install = await client.PostAsync("api/support/discord/installation", null); install.EnsureSuccessStatusCode();
        var link = (await install.Content.ReadFromJsonAsync<SupportDiscordInstallLink>())!;
        var state = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(link.Url).Query)["state"].ToString();
        using var callback = await client.GetAsync($"api/support/discord/oauth/callback?state={state}&code=controlled-code&guild_id={Guild}");
        if (callback.StatusCode != HttpStatusCode.Redirect || !callback.Headers.Location!.Query.Contains("connected")) throw new InvalidOperationException("Controlled installation failed.");
        var settings = (await client.GetFromJsonAsync<SupportDiscordSettings>("api/support/discord"))!;
        var configured = await client.PostAsJsonAsync("api/support/discord/settings", new ConfigureSupportDiscordRequest(Lobby, Role, settings.Connection!.Version));
        configured.EnsureSuccessStatusCode(); return (await configured.Content.ReadFromJsonAsync<SupportDiscordSettings>())!;
    }
    public static JsonObject Intake(string id = "200000000000000001", string subject = "Account access") => new()
    {
        ["id"] = id, ["application_id"] = App, ["type"] = 5, ["guild_id"] = Guild, ["channel_id"] = Lobby,
        ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = Customer, ["username"] = "Unverified customer" } },
        ["data"] = new JsonObject { ["custom_id"] = "vc-support-new:v1", ["components"] = new JsonArray(
            new JsonObject { ["components"] = new JsonArray(new JsonObject { ["custom_id"] = "subject", ["value"] = subject }) },
            new JsonObject { ["components"] = new JsonArray(new JsonObject { ["custom_id"] = "description", ["value"] = "Please help me access my account." }) }) }
    };
    public static HttpRequestMessage Signed(JsonObject payload, long? at = null)
    {
        var body = payload.ToJsonString(); var timestamp = (at ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString();
        var bytes = Encoding.UTF8.GetBytes(timestamp + body); var signer = new Ed25519Signer(); signer.Init(true, SigningKey); signer.BlockUpdate(bytes, 0, bytes.Length);
        var request = new HttpRequestMessage(HttpMethod.Post, "api/support/discord/interactions") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Signature-Ed25519", Convert.ToHexString(signer.GenerateSignature())); request.Headers.Add("X-Signature-Timestamp", timestamp);
        return request;
    }
    public async Task TickAsync()
    {
        await ExecuteScopeAsync(scope => scope.ServiceProvider.GetRequiredService<ISupportDiscordProcessor>().ProcessAsync(default));
        var failure = await ExecuteDbContextAsync(db => db.SupportDiscordConnections.IgnoreQueryFilters().Where(x => x.CompanyId == Company).Select(x => x.FailureSummary).SingleOrDefaultAsync());
        if (failure is not null) throw new InvalidOperationException("Discord tick: " + failure);
    }
    public Task GatewayAsync(string name, JsonObject value) => ExecuteScopeAsync(scope => scope.ServiceProvider.GetRequiredService<ISupportDiscordProcessor>().ReceiveGatewayAsync(name, value, default));
    public async Task<Guid> CreateTicketAsync(string id = "200000000000000001")
    {
        using var client = Client(); using var request = Signed(Intake(id)); (await client.SendAsync(request)).EnsureSuccessStatusCode();
        await TickAsync();
        return await ExecuteDbContextAsync(db => db.SupportDiscordTickets.IgnoreQueryFilters().Where(x => x.InteractionId == id).Select(x => x.SupportCaseId).SingleAsync());
    }
    public Task<SupportReplyDraft> SeedReplyDraftAsync(Guid caseId, string body = "Please use the secure account recovery page.") =>
        ExecuteDbContextAsync(async db =>
        {
            var chunk = await db.CompanyKnowledgeChunks.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == Company);
            var sources = new JsonArray(new JsonObject { ["type"] = "knowledge_chunk", ["documentId"] = chunk.DocumentId.ToString(), ["entityId"] = chunk.Id.ToString(), ["trusted"] = true, ["excerpt"] = chunk.Content });
            var draft = new SupportReplyDraft(Guid.NewGuid(), Company, caseId, body, "helpful", .9m, .9m,
                "Reviewed knowledge", sources.ToJsonString(), null, Owner);
            db.SupportReplyDrafts.Add(draft);
            await db.SaveChangesAsync();
            return draft;
        });

    public async Task<SupportReplyDeliveryRequestedMessage> QueueReplyAsync(Guid caseId, string body = "Please use the secure account recovery page.", bool resolve = false)
    {
        var draftId = (await SeedReplyDraftAsync(caseId, body)).Id;
        using var client = Client();
        (await client.PostAsJsonAsync($"api/support/reply-drafts/{draftId}/approve", new SupportActionRequest())).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"api/support/reply-drafts/{draftId}/send", new SendSupportReplyDraftRequest(ResolveAfterSend: resolve, ToEmail: "ignored@example.com", ProviderThreadId: "ignored-provider-thread"))).EnsureSuccessStatusCode();
        return await ExecuteDbContextAsync(async db =>
        {
            var outbox = await db.CompanyOutboxMessages.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == Company && x.Topic == CompanyOutboxTopics.SupportReplyDeliveryRequested && x.PayloadJson.Contains(draftId.ToString()));
            return JsonSerializer.Deserialize<SupportReplyDeliveryRequestedMessage>(outbox.PayloadJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        });
    }
    public Task DispatchAsync(SupportReplyDeliveryRequestedMessage message) => ExecuteScopeAsync(async scope =>
    {
        using var company = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(message.CompanyId);
        await scope.ServiceProvider.GetRequiredService<ISupportReplyDeliveryDispatcher>().DispatchAsync(message, default);
    });
}

public sealed class ControlledDiscordApi : IDiscordSupportApi
{
    public bool RefuseAccess, LoseCreationAcknowledgement, LosePostAcknowledgement, HidePosts;
    public bool LoseHandoffAcknowledgement;
    public SupportDiscordException? HandoffFailure;
    public SupportDiscordException? SettingsFailure;
    public int Creates, Posts;
    public readonly List<(string Channel, string SourceMessage, DiscordConversationMessage Reply)> Handoffs = [];
    public readonly Dictionary<string, string> Tickets = new();
    public readonly Dictionary<string, string?> TicketStaffRoles = new();
    public readonly Dictionary<string, List<DiscordConversationMessage>> Messages = new();
    public readonly Dictionary<string, string> Names = new();
    public Task<DiscordInstallationIdentity> ExchangeAsync(string code, string? guild, CancellationToken ct) => Task.FromResult(new DiscordInstallationIdentity(SupportDiscordFixture.Customer, SupportDiscordFixture.Guild));
    public Task<DiscordGuildSetup> GetSetupAsync(string guild, CancellationToken ct) { Check(); return Task.FromResult(new DiscordGuildSetup(guild, "Controlled community", SupportDiscordFixture.Bot, [new(SupportDiscordFixture.Lobby, "customer-support")], [new(SupportDiscordFixture.Role, "Support team")])); }
    public Task ValidateSettingsAsync(string guild, string channel, string? role, CancellationToken ct, bool monitorMessages = false)
    {
        Check();
        if (SettingsFailure is { } failure) throw failure;
        if (guild != SupportDiscordFixture.Guild || channel != SupportDiscordFixture.Lobby || role is not null && role != SupportDiscordFixture.Role)
            throw new SupportDiscordException("scope", "Select a channel and optional staff role from this server.");
        return Task.CompletedTask;
    }
    public Task RegisterCommandAsync(string guild, CancellationToken ct) { Check(); return Task.CompletedTask; }
    public Task<string?> FindTicketAsync(string guild, string marker, CancellationToken ct) { Check(); return Task.FromResult(Tickets.GetValueOrDefault(marker)); }
    public Task<string> CreateTicketAsync(string guild, string lobby, string? role, string requester, string name, string marker, CancellationToken ct)
    {
        Check(); Creates++; var channel = (300000000000000000UL + (ulong)Creates).ToString(); Tickets.Add(marker, channel); Messages[channel] = []; Names[channel] = name;
        TicketStaffRoles[channel] = role;
        if (LoseCreationAcknowledgement) throw new SupportDiscordException("lost_create", "Discord did not confirm channel creation.", ambiguous: true);
        return Task.FromResult(channel);
    }
    public Task ValidateTicketAsync(string guild, string channel, string? role, string requester, CancellationToken ct)
    {
        Check();
        if (!TicketStaffRoles.TryGetValue(channel, out var pinnedRole) || pinnedRole != role)
            throw new SupportDiscordException("discord_ticket_privacy_changed", "The private ticket's staff role does not match.");
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<DiscordConversationMessage>> ReadMessagesAsync(string channel, string? after, CancellationToken ct)
    { Check(); return Task.FromResult<IReadOnlyList<DiscordConversationMessage>>(Messages.GetValueOrDefault(channel, []).Where(x => after is null || ulong.Parse(x.Id) > ulong.Parse(after)).OrderBy(x => ulong.Parse(x.Id)).Take(100).ToArray()); }
    public Task<DiscordConversationMessage?> FindReplyAsync(string channel, string nonce, DateTime since, CancellationToken ct)
    { Check(); return Task.FromResult(HidePosts ? null : Messages[channel].SingleOrDefault(x => x.Bot && x.UserId == SupportDiscordFixture.Bot && x.Nonce == nonce)); }
    public Task<DiscordConversationMessage?> FindTicketLinkAsync(string channel, string sourceMessage, string ticketLink, DateTime sinceUtc, CancellationToken ct)
    {
        Check();
        return Task.FromResult(Handoffs.Where(x => x.Channel == channel && x.SourceMessage == sourceMessage &&
            x.Reply.Body.EndsWith("<" + ticketLink + ">", StringComparison.Ordinal)).Select(x => x.Reply).SingleOrDefault());
    }
    public Task<string> SendTicketLinkAsync(string channel, string sourceMessage, string body, string nonce, CancellationToken ct)
    {
        Check();
        if (HandoffFailure is { } failure) throw failure;
        var id = (500000000000000001UL + (ulong)Handoffs.Count).ToString();
        var message = new DiscordConversationMessage(id, SupportDiscordFixture.Bot, body, nonce, true, [], DateTime.UtcNow, ReplyToMessageId: sourceMessage);
        Messages[channel].Add(message);
        Handoffs.Add((channel, sourceMessage, message));
        if (LoseHandoffAcknowledgement) throw new SupportDiscordException("lost_handoff", "Discord did not confirm the ticket link.", ambiguous: true);
        return Task.FromResult(id);
    }
    public Task<string> SendReplyAsync(string channel, string body, string nonce, CancellationToken ct)
    {
        Check(); Posts++; var id = (400000000000000000UL + (ulong)Posts).ToString(); Messages[channel].Add(new(id, SupportDiscordFixture.Bot, body, nonce, true, [], DateTime.UtcNow));
        if (LosePostAcknowledgement) throw new SupportDiscordException("lost_post", "Discord did not confirm the reply.", ambiguous: true);
        return Task.FromResult(id);
    }
    public Task SetTicketStatusAsync(string channel, string name, CancellationToken ct) { Check(); Names[channel] = name; return Task.CompletedTask; }
    public Task<IReadOnlyList<string>> ReadMemberRolesAsync(string guild, string user, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(user == "100000000000000009" ? [SupportDiscordFixture.Role] : []);
    private void Check() { if (RefuseAccess) throw new SupportDiscordException("permissions", "Restore Discord app permissions and refresh the connection."); }
}
