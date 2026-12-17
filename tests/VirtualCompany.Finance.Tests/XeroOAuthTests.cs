using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Platform;
using VirtualCompany.Infrastructure.Security;

namespace VirtualCompany.Finance.Tests;

public sealed class XeroOAuthTests
{
    [Fact]
    public async Task State_membership_and_tokens_remain_bound_to_one_company_and_organisation()
    {
        await using var f = await Fixture.CreateAsync();
        var state = await f.StartAsync();
        var callback = new CompleteFinanceIntegrationOAuthConnectionCommand("xero", f.Company, f.User, state, "code");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.HandleCallbackAsync(callback with { CompanyId = Guid.NewGuid() }, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.HandleCallbackAsync(callback with { UserId = Guid.NewGuid() }, default));
        var result = await f.Service.HandleCallbackAsync(callback, default);
        await Assert.ThrowsAsync<XeroConnectionException>(() => f.Service.HandleCallbackAsync(callback, default));
        Assert.Equal(1, f.Provider.TokenRequests);
        var session = await f.Service.GetSessionAsync(f.Company, result.ConnectionId, default);
        Assert.Equal(f.Provider.Tenant, session.TenantId);
        Assert.DoesNotContain(session.AccessToken, session.ToString());
        var stored = await f.Db.FinanceIntegrationTokens.AsNoTracking().ToListAsync();
        Assert.Equal(2, stored.Count);
        Assert.DoesNotContain(stored, t => t.EncryptedToken == session.AccessToken || t.EncryptedToken == "refresh-1");
        await Assert.ThrowsAsync<XeroConnectionException>(() => f.Service.GetSessionAsync(f.Company, Guid.NewGuid(), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.GetSessionAsync(Guid.NewGuid(), null, default));

        f.Clock.Advance(29);
        var refreshed = await f.Service.GetSessionAsync(f.Company, result.ConnectionId, default);
        Assert.NotEqual(session.AccessToken, refreshed.AccessToken);
        Assert.Equal(2, f.Provider.TokenRequests);
        Assert.True(f.Provider.UsedRefresh);
        var originalTenant = f.Provider.Tenant;
        var reconnect = await f.StartAsync();
        f.Provider.Tenant = Guid.NewGuid();
        await Assert.ThrowsAsync<XeroConnectionException>(() => f.Service.HandleCallbackAsync(callback with { State = reconnect }, default));
        Assert.Equal(originalTenant, (await f.Service.GetSessionAsync(f.Company, null, default)).TenantId);
        await f.Service.DisconnectAsync(new("xero", f.Company, f.User), default);
        Assert.Empty(await f.Db.FinanceIntegrationTokens.AsNoTracking().ToListAsync());
        await Assert.ThrowsAsync<XeroConnectionException>(() => f.Service.GetSessionAsync(f.Company, result.ConnectionId, default));
    }

    [Fact]
    public async Task Expired_state_and_view_only_members_are_rejected_before_provider_access()
    {
        await using var f = await Fixture.CreateAsync();
        var state = await f.StartAsync();
        f.Clock.Advance(11);
        await Assert.ThrowsAsync<XeroConnectionException>(() =>
            f.Service.HandleCallbackAsync(new("xero", f.Company, f.User, state, "code"), default));
        await f.Db.CompanyMemberships.ExecuteUpdateAsync(s => s.SetProperty(x => x.Role, CompanyMembershipRole.Employee));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(f.StartAsync);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.DisconnectAsync(new("xero", f.Company, f.User), default));
        Assert.Equal(0, f.Provider.TokenRequests);
    }

    [Fact]
    public async Task Revoked_refresh_grant_blocks_future_access_until_reconnect()
    {
        await using var f = await Fixture.CreateAsync();
        var state = await f.StartAsync();
        var result = await f.Service.HandleCallbackAsync(new("xero", f.Company, f.User, state, "code"), default);
        f.Clock.Advance(29);
        f.Provider.Fault = "revoked";
        var tokens = await f.Service.GetValidAccessTokenAsync(new("xero", f.Company, result.ConnectionId), default);
        Assert.False(tokens.Succeeded);
        Assert.True(tokens.NeedsReconnect);
        Assert.Null(tokens.AccessToken);
        var status = await f.Service.GetStatusAsync(new("xero", f.Company, f.User), default);
        Assert.Equal("needs_reconnect", status.ConnectionStatus);
        Assert.False(status.IsConnected);
        await Assert.ThrowsAsync<XeroConnectionException>(() => f.Service.GetSessionAsync(f.Company, null, default));
    }

    [Fact]
    public async Task Database_transaction_replay_after_refresh_reuses_the_exchanged_grant()
    {
        var fault = new FailNextSave();
        await using var f = await Fixture.CreateAsync(fault);
        var state = await f.StartAsync();
        var result = await f.Service.HandleCallbackAsync(new("xero", f.Company, f.User, state, "code"), default);
        f.Clock.Advance(29);
        fault.Armed = true;
        var session = await f.Service.GetSessionAsync(f.Company, result.ConnectionId, default);
        Assert.False(fault.Armed);
        Assert.Equal(2, f.Provider.TokenRequests);
        Assert.Equal(session.AccessToken, (await f.Service.GetSessionAsync(f.Company, result.ConnectionId, default)).AccessToken);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Sql_server_serializes_two_refreshes_for_the_same_organisation()
    {
        await using var f = await Fixture.CreateSqlServerAsync();
        var state = await f.StartAsync();
        var result = await f.Service.HandleCallbackAsync(new("xero", f.Company, f.User, state, "code"), default);
        f.Clock.Advance(29);
        var sessions = await Task.WhenAll(f.Service.GetSessionAsync(f.Company, result.ConnectionId, default),
            f.Service.GetSessionAsync(f.Company, result.ConnectionId, default));
        Assert.Equal(sessions[0].AccessToken, sessions[1].AccessToken);
        Assert.Equal(2, f.Provider.TokenRequests);
        Assert.Equal(2, await f.Db.FinanceIntegrationTokens.AsNoTracking().CountAsync());
    }

    internal sealed class FailNextSave : SaveChangesInterceptor
    {
        public bool Armed { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed)
            {
                Armed = false;
                throw new TimeoutException("Injected transient database failure before local token persistence.");
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class RetryOnce(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, 1, TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is TimeoutException;
    }

    [Theory]
    [InlineData("multiple")]
    [InlineData("event")]
    [InlineData("currency")]
    [InlineData("country")]
    public async Task Ambiguous_or_ineligible_organisations_never_persist_tokens(string fault)
    {
        await using var f = await Fixture.CreateAsync();
        f.Provider.Fault = fault;
        var state = await f.StartAsync();
        await Assert.ThrowsAsync<XeroConnectionException>(() =>
            f.Service.HandleCallbackAsync(new("xero", f.Company, f.User, state, "code"), default));
        Assert.Empty(await f.Db.FinanceIntegrationTokens.AsNoTracking().ToListAsync());
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection? connection;
        private readonly ServiceProvider? sqlServices;
        private readonly HttpClient http;
        public Guid Company { get; } = Guid.NewGuid();
        public Guid User { get; } = Guid.NewGuid();
        public Provider Provider { get; } = new();
        public Clock Clock { get; } = new();
        public VirtualCompanyDbContext Db { get; }
        public AccountingPostingServiceTests.TestCompanyContextAccessor Context { get; }
        public XeroOAuthService Service { get; }

        private Fixture(FailNextSave? fault, string? server = null)
        {
            http = new HttpClient(Provider);
            Context = new AccountingPostingServiceTests.TestCompanyContextAccessor(Company, User);
            DbContextOptions<VirtualCompanyDbContext> options;
            if (server is not null)
            {
                var fresh = new SqlConnectionStringBuilder(server)
                {
                    InitialCatalog = $"virtualcompany_xero_test_{Guid.NewGuid():N}",
                    MultipleActiveResultSets = false
                };
                var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:VirtualCompanyDb"] = fresh.ConnectionString,
                    ["Database:Provider"] = "sqlserver"
                }).Build();
                sqlServices = new ServiceCollection().AddLogging().AddPlatformInfrastructure(config).BuildServiceProvider();
                options = sqlServices.GetRequiredService<DbContextOptions<VirtualCompanyDbContext>>();
            }
            else
            {
                connection = new("Data Source=:memory:;Foreign Keys=False");
                var builder = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlite(connection);
                if (fault is not null)
                    builder.UseSqlite(connection, sqlite => sqlite.ExecutionStrategy(deps => new RetryOnce(deps))).AddInterceptors(fault);
                options = builder.Options;
            }
            Db = new(options, Context);
            Service = new(options, Context, new Settings(),
                new DataProtectionFieldEncryptionService(new EphemeralDataProtectionProvider()), new XeroOAuthClient(http), Clock);
        }

        public static async Task<Fixture> CreateAsync(FailNextSave? fault = null)
        {
            var f = new Fixture(fault);
            await f.connection!.OpenAsync();
            await f.Db.Database.EnsureCreatedAsync();
            await f.SeedAsync();
            return f;
        }

        internal static async Task<Fixture> CreateSqlServerAsync()
        {
            var f = new Fixture(null, Environment.GetEnvironmentVariable(SqlServerFactAttribute.ConnectionVariable)!);
            try
            {
                await f.CreateSqlServerFixtureSchemaAsync();
                await f.SeedAsync();
                return f;
            }
            catch
            {
                await f.DisposeAsync();
                throw;
            }
        }

        private async Task CreateSqlServerFixtureSchemaAsync()
        {
            // Exercise the real SQL Server locks, indexes and constraints for this use case.
            // Historical schema upgrades have their own migration suites.
            await Db.GetService<IRelationalDatabaseCreator>().CreateAsync();
            var model = Db.GetService<IDesignTimeModel>().Model;
            var operations = Db.GetService<IMigrationsModelDiffer>().GetDifferences(null, model.GetRelationalModel());
            var tables = operations.OfType<CreateTableOperation>().ToDictionary(t => t.Name);
            Type[] entities = [typeof(Company), typeof(User), typeof(CompanyMembership), typeof(CompanyStatutoryProfile),
                typeof(AccountingConfiguration), typeof(FinanceIntegrationConnection), typeof(FinanceIntegrationToken), typeof(FinanceIntegrationAuditEvent)];
            var required = new HashSet<string>();
            foreach (var entity in entities) IncludeTable(model.FindEntityType(entity)!.GetTableName()!);
            var selected = operations.Where(operation => operation switch
            {
                CreateTableOperation t => required.Contains(t.Name),
                CreateIndexOperation i => required.Contains(i.Table),
                AddForeignKeyOperation fk => required.Contains(fk.Table) && required.Contains(fk.PrincipalTable),
                EnsureSchemaOperation or CreateSequenceOperation => true,
                _ => false
            }).ToList();
            await Db.Database.OpenConnectionAsync();
            try
            {
                foreach (var migrationCommand in Db.GetService<IMigrationsSqlGenerator>().Generate(selected, model))
                {
                    await using var command = Db.Database.GetDbConnection().CreateCommand();
                    command.CommandText = migrationCommand.CommandText;
                    await command.ExecuteNonQueryAsync();
                }
            }
            finally { await Db.Database.CloseConnectionAsync(); }

            void IncludeTable(string name)
            {
                if (!required.Add(name)) return;
                foreach (var foreignKey in tables[name].ForeignKeys) IncludeTable(foreignKey.PrincipalTable);
                foreach (var foreignKey in operations.OfType<AddForeignKeyOperation>().Where(fk => fk.Table == name))
                    IncludeTable(foreignKey.PrincipalTable);
            }
        }

        private async Task SeedAsync()
        {
            Db.Companies.Add(new(Company, "UK accounting"));
            Db.Users.Add(new(User, "admin@example.test", "Administrator", "fixture", "subject"));
            Db.CompanyMemberships.Add(new(Guid.NewGuid(), Company, User, CompanyMembershipRole.Admin, CompanyMembershipStatus.Active));
            await Db.SaveChangesAsync();
        }

        public async Task<string> StartAsync()
        {
            var start = await Service.BuildAuthorizationUrlAsync(new("xero", Company, User), default);
            Assert.Equal("https://login.xero.com/identity/connect/authorize", start.AuthorizationUrl.GetLeftPart(UriPartial.Path));
            Assert.DoesNotContain("app-secret", start.AuthorizationUrl.ToString());
            return QueryHelpers.ParseQuery(start.AuthorizationUrl.Query)["state"].Single()!;
        }

        public async ValueTask DisposeAsync()
        {
            http.Dispose();
            if (sqlServices is not null) await Db.Database.EnsureDeletedAsync();
            await Db.DisposeAsync();
            if (connection is not null) await connection.DisposeAsync();
            if (sqlServices is not null) await sqlServices.DisposeAsync();
        }
    }

    internal sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int minutes) => now = now.AddMinutes(minutes);
    }

    private sealed class Settings : IFinanceIntegrationRuntimeSettingsProvider
    {
        public Task<FinanceIntegrationRuntimeSettings> GetRequiredAsync(string provider, CancellationToken ct) =>
            Task.FromResult(new FinanceIntegrationRuntimeSettings(provider, true, "app-id", "app-secret",
                "https://example.test/finance/integrations/xero/callback", XeroApplicationDefinition.Scopes));
    }

    internal sealed class Provider : HttpMessageHandler
    {
        private readonly Guid authEvent = Guid.NewGuid();
        public Guid Tenant { get; set; } = Guid.NewGuid();
        public string? Fault { get; set; }
        public int TokenRequests { get; private set; }
        public bool UsedRefresh { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (uri.AbsoluteUri == "https://identity.xero.com/connect/token")
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
                if (form["grant_type"] == "refresh_token")
                {
                    Assert.Equal("refresh-1", form["refresh_token"].ToString());
                    UsedRefresh = true;
                    if (Fault == "revoked")
                        return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":\"invalid_grant\"}") };
                }
                TokenRequests++;
                var claims = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new { authentication_event_id = authEvent }));
                return Json(new { access_token = $"header.{claims}.signature{TokenRequests}", refresh_token = $"refresh-{TokenRequests}",
                    expires_in = 1800, token_type = "Bearer", scope = string.Join(' ', XeroApplicationDefinition.Scopes) });
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            if (uri.AbsolutePath == "/connections")
            {
                Assert.Equal($"https://api.xero.com/connections?authEventId={authEvent:D}", uri.AbsoluteUri);
                var binding = new { tenantType = "ORGANISATION", tenantId = Tenant, authEventId = Fault == "event" ? Guid.NewGuid() : authEvent };
                return Json(Fault == "multiple" ? new[] { binding, binding } : [binding]);
            }
            Assert.Equal("https://api.xero.com/api.xro/2.0/Organisation", uri.AbsoluteUri);
            Assert.Equal(Tenant.ToString("D"), request.Headers.GetValues("xero-tenant-id").Single());
            return Json(new { Organisations = new[] { new { OrganisationID = Tenant, CountryCode = Fault == "country" ? "AU" : "GB",
                BaseCurrency = Fault == "currency" ? "EUR" : "GBP", Name = "London" } } });
        }

        private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json")
        };
    }
}
