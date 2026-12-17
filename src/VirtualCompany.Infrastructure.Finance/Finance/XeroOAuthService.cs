using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Security;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

public sealed record XeroSession(Guid ConnectionId, Guid TenantId, string AccessToken)
{
    public override string ToString() => $"Xero session {ConnectionId:D}";
}

public sealed class XeroOAuthService(
    DbContextOptions<VirtualCompanyDbContext> databaseOptions,
    ICompanyContextAccessor context,
    IFinanceIntegrationRuntimeSettingsProvider configuration,
    IFieldEncryptionService encryption,
    XeroOAuthClient client,
    TimeProvider clock) : IFinanceIntegrationOAuthService
{
    public string ProviderKey => FinanceIntegrationProviderKeys.Xero;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private VirtualCompanyDbContext OpenDatabase() => new(databaseOptions, context);

    public async Task<FinanceIntegrationOAuthResult> BuildAuthorizationUrlAsync(
        StartFinanceIntegrationOAuthConnectionCommand command, CancellationToken ct)
    {
        RequireActor(command.ProviderKey, command.CompanyId, command.UserId);
        var settings = await configuration.GetRequiredAsync(ProviderKey, ct);
        var handle = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expiry = Now.AddMinutes(10);
        return await LockedAsync(command.CompanyId, async db =>
        {
            await RequireAdminAsync(db, command.CompanyId, command.UserId, ct);
            await RequireEligibleCompanyAsync(db, command.CompanyId, ct);
            var connection = await ConnectionAsync(db, command.CompanyId, null, ct);
            if (connection is null)
            {
                connection = new(Guid.NewGuid(), command.CompanyId, ProviderKey, FinanceIntegrationConnectionStatuses.Pending,
                    command.UserId, Now);
                db.FinanceIntegrationConnections.Add(connection);
            }
            connection.Metadata.Remove("authorizing");
            connection.Metadata["pending"] = Digest(handle);
            connection.Metadata["actor"] = command.UserId.ToString("D");
            connection.Metadata["expiry"] = new DateTimeOffset(expiry).ToUnixTimeSeconds();
            connection.Metadata["return"] = command.ReturnUri?.AbsoluteUri;
            Audit(db, connection, command.UserId, "oauth_started");
            return new FinanceIntegrationOAuthResult(ProviderKey, XeroOAuthClient.AuthorizationUri(settings, handle), expiry);
        }, ct);
    }

    public async Task<FinanceIntegrationOAuthCompletionResult> HandleCallbackAsync(
        CompleteFinanceIntegrationOAuthConnectionCommand command, CancellationToken ct)
    {
        RequireActor(command.ProviderKey, command.CompanyId, command.UserId);
        if (command.State?.Length != 64) throw InvalidState();
        var hash = Digest(command.State);
        var returnUri = await LockedAsync(command.CompanyId, async db =>
        {
            await RequireAdminAsync(db, command.CompanyId, command.UserId, ct);
            await RequireEligibleCompanyAsync(db, command.CompanyId, ct);
            var connection = await ConnectionAsync(db, command.CompanyId, null, ct) ?? throw InvalidState();
            if ((string?)connection.Metadata["pending"] != hash ||
                (string?)connection.Metadata["actor"] != command.UserId.ToString("D") ||
                ((long?)connection.Metadata["expiry"] ?? 0) <= clock.GetUtcNow().ToUnixTimeSeconds()) throw InvalidState();
            var target = (string?)connection.Metadata["return"];
            ClearState(connection);
            connection.Metadata["authorizing"] = hash;
            return target is null ? null : new Uri(target);
        }, ct);
        if (!string.IsNullOrEmpty(command.ProviderError) || string.IsNullOrWhiteSpace(command.Code))
            throw new XeroConnectionException("Xero authorisation was cancelled or denied.", "Xero-behörigheten avbröts eller nekades.");

        var settings = await configuration.GetRequiredAsync(ProviderKey, ct);
        var tokens = await client.ExchangeAsync(settings, command.Code, ct);
        var granted = tokens.Scopes;
        if (!XeroApplicationDefinition.Scopes.All(s => granted.Contains(s, StringComparer.Ordinal)))
            throw new XeroConnectionException("Grant the required Xero permissions and connect again.",
                "Godkänn de nödvändiga Xero-behörigheterna och anslut igen.");
        var org = await client.ReadOrganisationAsync(tokens, ct);
        return await LockedAsync(command.CompanyId, async db =>
        {
            await RequireAdminAsync(db, command.CompanyId, command.UserId, ct);
            await RequireEligibleCompanyAsync(db, command.CompanyId, ct);
            var connection = await ConnectionAsync(db, command.CompanyId, null, ct) ?? throw InvalidState();
            if ((string?)connection.Metadata["authorizing"] != hash) throw InvalidState();
            if (connection.ProviderTenantId is { } existing && existing != org.TenantId.ToString("D"))
                throw new XeroConnectionException("Reconnect the original Xero organisation for this company.",
                    "Återanslut företagets ursprungliga Xero-organisation.");
            // This indexed, serializable existence check also prevents two companies binding
            // the same provider organisation concurrently. It exposes no other company's data.
            if (await db.FinanceIntegrationConnections.IgnoreQueryFilters().AnyAsync(x =>
                x.CompanyId != command.CompanyId && x.ProviderKey == ProviderKey && x.ProviderTenantId == org.TenantId.ToString("D"), ct))
                throw new XeroConnectionException("This Xero organisation is already linked to a different company.",
                    "Xero-organisationen är redan kopplad till ett annat företag.");
            ClearState(connection);
            connection.CompleteAuthorization(command.UserId, org.TenantId.ToString("D"), org.Name, granted, Now);
            StoreTokens(db, connection, tokens);
            Audit(db, connection, command.UserId, "oauth_connected");
            return new FinanceIntegrationOAuthCompletionResult(ProviderKey, connection.Id, command.CompanyId, connection.Status, returnUri);
        }, ct);
    }

    public async Task<XeroSession> GetSessionAsync(Guid companyId, Guid? connectionId, CancellationToken ct)
    {
        RequireCompany(companyId);
        var result = await ReadCredentialsAsync(companyId, connectionId, ct);
        return result.Session ?? throw Reconnect();
    }

    public async Task<FinanceIntegrationAccessTokenResult> GetValidAccessTokenAsync(RefreshFinanceIntegrationAccessTokenCommand command, CancellationToken ct)
    {
        RequireProvider(command.ProviderKey);
        RequireCompany(command.CompanyId);
        try
        {
            var result = await ReadCredentialsAsync(command.CompanyId, command.ConnectionId, ct);
            return new(ProviderKey, result.Session is not null, result.Session?.AccessToken, result.ExpiresUtc, result.Session is null,
                result.Session is null ? Reconnect().Message : null);
        }
        catch (XeroConnectionException ex)
        {
            return new(ProviderKey, false, null, null, ex.RequiresReconnect, ex.Message);
        }
    }

    private async Task<(XeroSession? Session, DateTime? ExpiresUtc)> ReadCredentialsAsync(Guid companyId, Guid? connectionId, CancellationToken ct)
    {
        // Check platform enablement even if a cached access token is still valid.
        var settings = await configuration.GetRequiredAsync(ProviderKey, ct);
        // SQL Server can replay the whole transaction after a deadlock or an unknown commit.
        // Reuse a successful exchange only when the exact original stored grant is still current.
        string? exchangedGrant = null;
        XeroTokens? exchangedTokens = null;
        return await LockedAsync<(XeroSession?, DateTime?)>(companyId, async db =>
        {
            await RequireEligibleCompanyAsync(db, companyId, ct);
            var connection = await ConnectionAsync(db, companyId, connectionId, ct);
            if (connection?.Status != FinanceIntegrationConnectionStatuses.Connected ||
                !Guid.TryParse(connection.ProviderTenantId, out var tenant)) throw Reconnect();
            try
            {
                var access = connection.Tokens.SingleOrDefault(x => x.TokenType == FinanceIntegrationTokenTypes.Access);
                if (access?.ExpiresUtc > Now.AddMinutes(2))
                    return (new(connection.Id, tenant, Decrypt(access)), access.ExpiresUtc);
                var refresh = connection.Tokens.SingleOrDefault(x => x.TokenType == FinanceIntegrationTokenTypes.Refresh);
                if (refresh is null) throw Reconnect();
                if (exchangedGrant != refresh.EncryptedToken || exchangedTokens is null)
                {
                    exchangedTokens = await client.RefreshAsync(settings, Decrypt(refresh), ct);
                    exchangedGrant = refresh.EncryptedToken;
                }
                var tokens = exchangedTokens;
                if (!XeroApplicationDefinition.Scopes.All(s => tokens.Scopes.Contains(s, StringComparer.Ordinal)))
                    throw Reconnect();
                StoreTokens(db, connection, tokens);
                return (new(connection.Id, tenant, tokens.AccessToken), Now + tokens.Lifetime);
            }
            catch (Exception ex) when (ex is CryptographicException or XeroConnectionException { RequiresReconnect: true })
            {
                connection.RequireReauthorization(Reconnect().Message, Now);
                Audit(db, connection, null, "oauth_needs_reconnect");
                return (null, null);
            }
        }, ct);
    }

    public async Task<FinanceIntegrationConnectionStatusResult> GetStatusAsync(GetFinanceIntegrationConnectionStatusQuery query, CancellationToken ct)
    {
        RequireActor(query.ProviderKey, query.CompanyId, query.UserId);
        await using var db = OpenDatabase();
        var item = await db.FinanceIntegrationConnections.AsNoTracking().Where(x => x.CompanyId == query.CompanyId && x.ProviderKey == ProviderKey)
            .Select(x => new { x.Id, x.Status, x.ConnectedUtc, x.LastSyncUtc, x.LastErrorSummary,
                Expires = x.Tokens.Where(t => t.TokenType == FinanceIntegrationTokenTypes.Access).Select(t => t.ExpiresUtc).FirstOrDefault() })
            .SingleOrDefaultAsync(ct);
        return new(ProviderKey, item?.Status == FinanceIntegrationConnectionStatuses.Connected, item?.Id, item?.Status,
            item?.ConnectedUtc, item?.Expires, null, item?.LastErrorSummary, item?.LastSyncUtc);
    }

    public async Task MarkNeedsReconnectAsync(Guid companyId, Guid connectionId, string safeReason, CancellationToken ct)
    {
        RequireCompany(companyId);
        await LockedAsync(companyId, async db =>
        {
            var connection = await ConnectionAsync(db, companyId, connectionId, ct);
            if (connection?.Status == FinanceIntegrationConnectionStatuses.Connected)
            {
                connection.RequireReauthorization(Reconnect().Message, Now);
                Audit(db, connection, null, "oauth_needs_reconnect");
            }
            return true;
        }, ct);
    }

    public async Task<FinanceIntegrationConnectionDisconnectResult> DisconnectAsync(DisconnectFinanceIntegrationConnectionCommand command, CancellationToken ct)
    {
        RequireActor(command.ProviderKey, command.CompanyId, command.UserId);
        return await LockedAsync(command.CompanyId, async db =>
        {
            await RequireAdminAsync(db, command.CompanyId, command.UserId, ct);
            var connection = await ConnectionAsync(db, command.CompanyId, null, ct);
            if (connection is not null)
            {
                ClearState(connection);
                db.FinanceIntegrationTokens.RemoveRange(connection.Tokens);
                connection.DisableAuthorization(Now);
                Audit(db, connection, command.UserId, "oauth_disconnected");
            }
            return new FinanceIntegrationConnectionDisconnectResult(ProviderKey, command.CompanyId, connection?.Id, "disabled", Now,
                XeroConnectionException.MessageFor("Xero was disconnected locally.", "Xero kopplades från lokalt."));
        }, ct);
    }

    // A separate context prevents an unrelated request's tracked changes from being committed
    // with an OAuth operation. SQL Server serializes starts, callbacks, disconnects and rotated refresh tokens.
    private async Task<T> LockedAsync<T>(Guid companyId, Func<VirtualCompanyDbContext, Task<T>> action, CancellationToken ct)
    {
        await using var strategyDb = OpenDatabase();
        return await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = OpenDatabase();
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            if (db.Database.IsSqlServer())
            {
                await db.Database.ExecuteSqlRawAsync(
                    """
                    DECLARE @result int;
                    EXEC @result = sp_getapplock @Resource = {0}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
                    IF @result < 0 THROW 51000, 'Xero connection is busy.', 1;
                    """, [$"xero-connection:{companyId:N}"], ct);
            }
            var result = await action(db);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return result;
        });
    }

    private Task<FinanceIntegrationConnection?> ConnectionAsync(VirtualCompanyDbContext db, Guid companyId, Guid? id, CancellationToken ct) =>
        db.FinanceIntegrationConnections.Include(x => x.Tokens).SingleOrDefaultAsync(x =>
            x.CompanyId == companyId && x.ProviderKey == ProviderKey && (id == null || x.Id == id), ct);

    private void StoreTokens(VirtualCompanyDbContext db, FinanceIntegrationConnection connection, XeroTokens tokens)
    {
        Store(FinanceIntegrationTokenTypes.Access, tokens.AccessToken, Now + tokens.Lifetime);
        Store(FinanceIntegrationTokenTypes.Refresh, tokens.RefreshToken, null);
        void Store(string type, string value, DateTime? expiry)
        {
            var encrypted = encryption.Encrypt(connection.CompanyId, Purpose(connection.Id, type), value);
            var token = connection.Tokens.SingleOrDefault(x => x.TokenType == type);
            if (token is null) db.FinanceIntegrationTokens.Add(new(connection, type, encrypted, expiry, Now));
            else token.Replace(encrypted, expiry, Now);
        }
    }

    private string Decrypt(FinanceIntegrationToken token) =>
        encryption.Decrypt(token.CompanyId, Purpose(token.ConnectionId, token.TokenType), token.EncryptedToken);
    private static string Purpose(Guid connectionId, string type) => $"xero:{connectionId:D}:{type}";
    private static string Digest(string state) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(state)));
    private static void ClearState(FinanceIntegrationConnection connection)
    {
        foreach (var key in new[] { "pending", "actor", "expiry", "return", "authorizing" }) connection.Metadata.Remove(key);
    }

    private void Audit(VirtualCompanyDbContext db, FinanceIntegrationConnection connection, Guid? actor, string action) =>
        db.FinanceIntegrationAuditEvents.Add(new(Guid.NewGuid(), connection.CompanyId, connection.Id, ProviderKey, action,
            FinanceIntegrationAuditOutcomes.Succeeded, actor.HasValue ? "user" : null, actor, connection.ProviderTenantId,
            System.Diagnostics.Activity.Current?.TraceId.ToString(), null, Now));

    private void RequireProvider(string key)
    {
        if (!string.Equals(key, ProviderKey, StringComparison.OrdinalIgnoreCase)) throw new FinanceIntegrationProviderNotFoundException(key);
    }
    private void RequireCompany(Guid companyId)
    {
        if (companyId == Guid.Empty || context.CompanyId != companyId) throw new UnauthorizedAccessException();
    }
    private void RequireActor(string key, Guid companyId, Guid actor)
    {
        RequireProvider(key);
        RequireCompany(companyId);
        if (actor == Guid.Empty || !context.IsResolved || context.UserId != actor) throw new UnauthorizedAccessException();
    }
    private static async Task RequireAdminAsync(VirtualCompanyDbContext db, Guid companyId, Guid userId, CancellationToken ct)
    {
        if (!await db.CompanyMemberships.AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.UserId == userId &&
            x.Status == CompanyMembershipStatus.Active && (x.Role == CompanyMembershipRole.Admin || x.Role == CompanyMembershipRole.Owner), ct))
            throw new UnauthorizedAccessException();
    }
    private static async Task RequireEligibleCompanyAsync(VirtualCompanyDbContext db, Guid companyId, CancellationToken ct)
    {
        if (!await db.Companies.AsNoTracking().AnyAsync(x => x.Id == companyId && !x.IsTestCompany && !x.IsDemoTenant &&
                (x.Currency == null || x.Currency == "GBP"), ct) ||
            await db.AccountingConfigurations.AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.BaseCurrency != "GBP", ct) ||
            await db.CompanyStatutoryProfiles.AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.CountryCode != "GB", ct))
            throw new XeroConnectionException("Use a regular UK company with GBP accounting for Xero.",
                "Använd ett vanligt brittiskt företag med bokföring i GBP för Xero.");
    }
    private static XeroConnectionException InvalidState() => new("Xero authorisation has expired or changed. Start the connection again.",
        "Xero-behörigheten har upphört eller ändrats. Starta anslutningen igen.");
    private static XeroConnectionException Reconnect() => new("Reconnect Xero before continuing.", "Återanslut Xero innan du fortsätter.", reconnect: true);
}
