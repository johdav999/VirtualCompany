using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Auth;
using VirtualCompany.Infrastructure.BackgroundJobs;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Security;
using VirtualCompany.Infrastructure.Tenancy;

namespace VirtualCompany.Finance.Tests;

public sealed class SpirisConnectionTests
{
    [Fact]
    public async Task Consent_is_retryable_tenant_bound_and_one_time_then_refresh_and_disconnect_clear_secrets()
    {
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var context = new RequestCompanyContextAccessor();
        context.SetCompanyId(company);
        await using var database = new SqliteConnection("Data Source=:memory:");
        await database.OpenAsync();
        await using var db = new VirtualCompanyDbContext(new DbContextOptionsBuilder<VirtualCompanyDbContext>()
            .UseSqlite(database).Options, context);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company(company, "Spiris test"));
        db.Users.Add(new User(actor, "owner@example.test", "Owner", "test", actor.ToString("N")));
        db.CompanyMemberships.Add(new CompanyMembership(Guid.NewGuid(), company, actor,
            CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        await db.SaveChangesAsync();
        var clock = new TestClock();
        var identity = new Identity(actor);
        var memberships = new CompanyMembershipContextResolver(db, identity, context);
        var protection = new EphemeralDataProtectionProvider();
        var encryption = new DataProtectionFieldEncryptionService(protection);
        var transport = new Transport();
        VirtualCompany.Application.Workflows.IDistributedLockProvider locks = new InMemoryExecutionCoordinationService(
            Options.Create(new RedisExecutionCoordinationOptions()), clock);
        var service = new SpirisOAuthService(db, context, identity, memberships, new TestCompanyExternalActionGuard(db, encryption),
            new Settings(), encryption, protection, locks, transport, clock);
        const string key = FinanceIntegrationProviderKeys.Spiris;
        var start = new StartFinanceIntegrationOAuthConnectionCommand(key, company, actor);
        var attempt = await service.BuildAuthorizationUrlAsync(start, default);
        var query = QueryHelpers.ParseQuery(attempt.AuthorizationUrl.Query);
        Assert.Equal("select_account", query["prompt"]);
        Assert.Equal("identity.vismaonline.com", attempt.AuthorizationUrl.Host);
        var status = new GetFinanceIntegrationConnectionStatusQuery(key, company, actor);
        Assert.Null((await service.GetStatusAsync(status, default)).ConnectionId);
        var denied = new CompleteFinanceIntegrationOAuthConnectionCommand(key, company, actor, query["state"].ToString(), "", ProviderError: "access_denied");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.HandleCallbackAsync(denied, default));
        Assert.Null((await service.GetStatusAsync(status, default)).ConnectionId);
        attempt = await service.BuildAuthorizationUrlAsync(start, default);
        var state = QueryHelpers.ParseQuery(attempt.AuthorizationUrl.Query)["state"].ToString();
        var callback = new CompleteFinanceIntegrationOAuthConnectionCommand(key, Guid.Empty, actor, state, "code");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.HandleCallbackAsync(callback with { CompanyId = Guid.NewGuid() }, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.HandleCallbackAsync(callback with { UserId = Guid.NewGuid() }, default));
        Assert.Equal(0, transport.TokenCalls);
        context.SetCompanyId(null);
        var connected = await service.HandleCallbackAsync(callback, default);
        Assert.Equal(company, connected.CompanyId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.HandleCallbackAsync(callback, default));
        Assert.Equal(1, transport.TokenCalls);
        Assert.True((await service.GetStatusAsync(status, default)).IsConnected);
        var reconnect = await service.BuildAuthorizationUrlAsync(start with { Reconnect = true }, default);
        var secondState = QueryHelpers.ParseQuery(reconnect.AuthorizationUrl.Query)["state"].ToString();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.HandleCallbackAsync(
            callback with { State = secondState, ProviderError = "access_denied" }, default));
        Assert.True((await service.GetStatusAsync(status, default)).IsConnected);
        var refresh = new RefreshFinanceIntegrationAccessTokenCommand(key, company, connected.ConnectionId);
        Assert.Equal("access-1", (await service.GetValidAccessTokenAsync(refresh, default)).AccessToken);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetValidAccessTokenAsync(refresh with { CompanyId = Guid.NewGuid() }, default));
        Assert.All(await db.FinanceIntegrationTokens.AsNoTracking().ToListAsync(), token =>
            Assert.DoesNotContain("secret-refresh", token.EncryptedToken, StringComparison.Ordinal));
        clock.Advance();
        await using (var competing = await locks.TryAcquireAsync($"finance:spiris:connection:{company:N}", TimeSpan.FromMinutes(2), default))
        {
            Assert.NotNull(competing);
            var busy = await service.GetValidAccessTokenAsync(refresh, default);
            Assert.False(busy.Succeeded);
            Assert.False(busy.NeedsReconnect);
            Assert.Equal(1, transport.TokenCalls);
        }
        Assert.Equal("access-2", (await service.GetValidAccessTokenAsync(refresh, default)).AccessToken);
        clock.Advance();
        Assert.Equal("access-3", (await service.GetValidAccessTokenAsync(refresh, default)).AccessToken);
        var storedRefresh = await db.FinanceIntegrationTokens.AsNoTracking().SingleAsync(t => t.TokenType == FinanceIntegrationTokenTypes.Refresh);
        Assert.Equal("new-refresh", encryption.Decrypt(company, $"finance:spiris:{connected.ConnectionId:N}:refresh", storedRefresh.EncryptedToken));
        Assert.False(await service.MarkRejectedAccessTokenAsync(company, connected.ConnectionId, "access-1", default));
        Assert.True((await service.GetStatusAsync(status, default)).IsConnected);
        Assert.Equal(3, transport.TokenCalls);
        await service.DisconnectAsync(new(key, company, actor), default);
        Assert.False(await db.FinanceIntegrationTokens.AnyAsync());
        Assert.Equal("disconnected", (await service.GetStatusAsync(status, default)).ConnectionStatus);
        Assert.False((await service.GetValidAccessTokenAsync(refresh, default)).Succeeded);
        transport.SelectedCompany = "another-provider-company";
        var switched = await service.BuildAuthorizationUrlAsync(start, default);
        var switchedState = QueryHelpers.ParseQuery(switched.AuthorizationUrl.Query)["state"].ToString();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.HandleCallbackAsync(callback with { State = switchedState }, default));
        Assert.False(await db.FinanceIntegrationTokens.AnyAsync());
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance() => now = now.AddHours(2);
    }

    private sealed class Settings : IFinanceIntegrationRuntimeSettingsProvider
    {
        public Task<FinanceIntegrationRuntimeSettings> GetRequiredAsync(string providerKey, CancellationToken ct) =>
            Task.FromResult(new FinanceIntegrationRuntimeSettings(providerKey, true, "client", "secret",
                "https://vc.example.test/finance/integrations/spiris/callback", SpirisFinanceIntegrationApplicationDefinition.ReadScopes));
    }

    private sealed class Identity(Guid id) : ICurrentUserAccessor
    {
        public ClaimsPrincipal Principal => new();
        public bool IsAuthenticated => true;
        public Guid? UserId => id;
        public AuthenticatedUserIdentity Current => new(true, id, null);
    }

    private sealed class Transport : HttpMessageHandler, IHttpClientFactory
    {
        public int TokenCalls { get; private set; }
        public string SelectedCompany { get; set; } = "tenant1";
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string json;
            if (request.RequestUri!.AbsolutePath.EndsWith("/token", StringComparison.Ordinal))
            {
                var parameters = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
                Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("client:secret")), request.Headers.Authorization?.Parameter);
                TokenCalls++;
                if (parameters["grant_type"] == "authorization_code")
                {
                    Assert.Equal("code", parameters["code"]);
                    json = """{"token_type":"Bearer","access_token":"access-1","refresh_token":"secret-refresh","expires_in":3600}""";
                }
                else
                {
                    Assert.Equal("secret-refresh", parameters["refresh_token"]);
                    json = TokenCalls == 2
                        ? """{"token_type":"Bearer","access_token":"access-2","expires_in":3600}"""
                        : """{"token_type":"Bearer","access_token":"access-3","refresh_token":"new-refresh","expires_in":3600}""";
                }
            }
            else
            {
                Assert.Equal("/v2/companysettings", request.RequestUri.AbsolutePath);
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                json = $$"""{"Name":"My company","CompanyIdentifier":"{{SelectedCompany}}","CountryCode":"SE","CorporateIdentityNumber":"556000-0000"}""";
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
