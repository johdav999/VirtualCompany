using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Security;
using VirtualCompany.Application.Workflows;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class SpirisOAuthService(VirtualCompanyDbContext db, ICompanyContextAccessor context,
    ICurrentUserAccessor user, ICompanyMembershipContextResolver memberships, ITestCompanyExternalActionGuard externalActions,
    IFinanceIntegrationRuntimeSettingsProvider applications, IFieldEncryptionService encryption,
    IDataProtectionProvider protection, IDistributedLockProvider locks, IHttpClientFactory clients,
    TimeProvider clock) : IFinanceIntegrationOAuthService, ISpirisRejectedTokenHandler
{
    public const string ClientName = "SpirisAuthorization";
    public const string ApiBaseUrl = "https://eaccountingapi.vismaonline.com/v2/";
    private const string PendingState = "spiris_authorization_hash";
    private const string LastRefresh = "spiris_last_refresh_utc";
    private readonly IDataProtector stateProtector = protection.CreateProtector("Finance.Spiris.Authorization.v1");
    private readonly SpirisAuthorizationClient provider = new(clients);
    public string ProviderKey => FinanceIntegrationProviderKeys.Spiris;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private sealed record State(Guid CompanyId, Guid UserId, string Nonce, DateTime ExpiresUtc, Uri? ReturnUri,
        string ClientId, string RedirectUri);

    public async Task<FinanceIntegrationOAuthResult> BuildAuthorizationUrlAsync(StartFinanceIntegrationOAuthConnectionCommand command,
        CancellationToken ct)
    {
        EnsureProvider(command.ProviderKey);
        await RequireAdminAsync(command.CompanyId, command.UserId, ct);
        await RequireExternalAccessAsync(command.CompanyId, ct);
        var settings = await applications.GetRequiredAsync(ProviderKey, ct);
        await using var lease = await AcquireAsync(command.CompanyId, ct);
        var connection = await ConnectionAsync(command.CompanyId, null, ct);
        if (connection is null)
        {
            connection = new FinanceIntegrationConnection(Guid.NewGuid(), command.CompanyId, ProviderKey,
                FinanceIntegrationConnectionStatuses.Pending, command.UserId, Now);
            db.Add(connection);
        }
        var expiry = Now.AddMinutes(10);
        var state = stateProtector.Protect(JsonSerializer.Serialize(new State(command.CompanyId, command.UserId,
            Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), expiry, command.ReturnUri, settings.ClientId, settings.RedirectUri)));
        connection.Metadata[PendingState] = Hash(state);
        await db.SaveChangesAsync(ct);
        return new(ProviderKey, SpirisAuthorizationClient.Authorize(settings, state), expiry);
    }

    public (Guid? CompanyId, Uri? ReturnUri) TryReadRedirectState(string state, Guid authenticatedUserId)
    {
        var value = Unprotect(state);
        return value is not null && user.UserId == value.UserId &&
            (authenticatedUserId == Guid.Empty || authenticatedUserId == value.UserId)
            ? (value.CompanyId, value.ReturnUri) : (null, null);
    }

    public async Task<FinanceIntegrationOAuthCompletionResult> HandleCallbackAsync(CompleteFinanceIntegrationOAuthConnectionCommand command,
        CancellationToken ct)
    {
        EnsureProvider(command.ProviderKey);
        var state = Unprotect(command.State);
        if (state is null || state.UserId != user.UserId ||
            (command.CompanyId != Guid.Empty && command.CompanyId != state.CompanyId) ||
            (command.UserId != Guid.Empty && command.UserId != state.UserId) ||
            (context.CompanyId.HasValue && context.CompanyId != state.CompanyId))
            throw new UnauthorizedAccessException("Invalid Spiris authorization state.");
        context.SetCompanyId(state.CompanyId);
        await RequireAdminAsync(state.CompanyId, state.UserId, ct);
        await RequireExternalAccessAsync(state.CompanyId, ct);
        await using var lease = await AcquireAsync(state.CompanyId, ct);
        var connection = await ConnectionAsync(state.CompanyId, null, ct);
        if (connection is null || connection.Metadata[PendingState]?.GetValue<string>() != Hash(command.State))
            throw new UnauthorizedAccessException("Spiris authorization was superseded or already used.");
        connection.Metadata.Remove(PendingState);
        await db.SaveChangesAsync(ct);
        if (!string.IsNullOrEmpty(command.ProviderError) || string.IsNullOrWhiteSpace(command.Code))
            throw new InvalidOperationException("Spiris authorization was cancelled or denied.");
        var settings = await applications.GetRequiredAsync(ProviderKey, ct);
        if (settings.ClientId != state.ClientId || settings.RedirectUri != state.RedirectUri)
            throw new InvalidOperationException("Spiris application settings changed during authorization.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var tokens = await provider.ExchangeAsync(settings, command.Code, refresh: false, deadline.Token);
        var company = await provider.IdentifyAsync(tokens.AccessToken, deadline.Token);
        if (connection.ProviderTenantId is { } boundId && boundId != company.CompanyIdentifier)
            throw new InvalidOperationException("Select the originally connected Spiris company.");
        var registered = await db.CompanyStatutoryProfiles.AsNoTracking().Where(p => p.CompanyId == state.CompanyId)
            .Select(p => p.SwedishOrganisationNumber).SingleOrDefaultAsync(ct);
        if (!string.IsNullOrEmpty(registered) &&
            !string.Equals(registered, string.Concat((company.CorporateIdentityNumber ?? "").Where(char.IsDigit)), StringComparison.Ordinal))
            throw new InvalidOperationException("The selected Spiris company does not match the registered organisation number.");
        connection.CompleteAuthorization(state.UserId, company.CompanyIdentifier, company.Name, settings.Scopes, Now);
        connection.Metadata.Remove(LastRefresh);
        SaveTokens(connection, tokens);
        Audit(connection, "connected");
        await db.SaveChangesAsync(ct);
        return new(ProviderKey, connection.Id, state.CompanyId, connection.Status, state.ReturnUri);
    }

    public async Task<FinanceIntegrationAccessTokenResult> GetValidAccessTokenAsync(RefreshFinanceIntegrationAccessTokenCommand command,
        CancellationToken ct)
    {
        EnsureProvider(command.ProviderKey);
        EnsureCompany(command.CompanyId);
        await RequireExternalAccessAsync(command.CompanyId, ct);
        var settings = await applications.GetRequiredAsync(ProviderKey, ct);
        await using var lease = await locks.TryAcquireAsync(LockKey(command.CompanyId), TimeSpan.FromMinutes(2), ct);
        if (lease is null)
            return Failure(false, "Spiris connection is busy. Retry shortly.");
        var connection = await ConnectionAsync(command.CompanyId, command.ConnectionId, ct);
        if (connection?.Status != FinanceIntegrationConnectionStatuses.Connected)
            return Failure(true, "Reconnect Spiris to continue.");
        var access = connection.Tokens.SingleOrDefault(t => t.TokenType == FinanceIntegrationTokenTypes.Access);
        var refresh = connection.Tokens.SingleOrDefault(t => t.TokenType == FinanceIntegrationTokenTypes.Refresh);
        if (access?.ExpiresUtc > Now.AddMinutes(2))
        {
            try { return new(ProviderKey, true, Unseal(access), access.ExpiresUtc, false, null); }
            catch (CryptographicException) { return await InvalidateAsync(connection, ct); }
        }
        if (refresh is null)
            return await InvalidateAsync(connection, ct);
        connection.Metadata[LastRefresh] = Now;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        SpirisAuthorizationClient.SpirisTokens tokens;
        try
        {
            tokens = await provider.ExchangeAsync(settings, Unseal(refresh), refresh: true, deadline.Token);
        }
        catch (SpirisInvalidGrantException) { return await InvalidateAsync(connection, ct); }
        catch (CryptographicException) { return await InvalidateAsync(connection, ct); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException ||
            (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            await db.SaveChangesAsync(ct);
            return Failure(false, "Spiris token refresh failed. Retry later.");
        }
        var expiry = SaveTokens(connection, tokens);
        await db.SaveChangesAsync(ct);
        return new(ProviderKey, true, tokens.AccessToken, expiry, false, null);
    }

    public async Task<FinanceIntegrationConnectionStatusResult> GetStatusAsync(GetFinanceIntegrationConnectionStatusQuery query,
        CancellationToken ct)
    {
        EnsureProvider(query.ProviderKey);
        if (!context.IsResolved || context.CompanyId != query.CompanyId || context.UserId != query.UserId)
            throw new UnauthorizedAccessException();
        var connection = await db.FinanceIntegrationConnections.AsNoTracking().Include(x => x.Tokens)
            .SingleOrDefaultAsync(x => x.CompanyId == query.CompanyId && x.ProviderKey == ProviderKey, ct);
        if (connection is null || connection.Status == FinanceIntegrationConnectionStatuses.Pending)
            return new(ProviderKey, false, null, null, null, null, null, null);
        var expiry = connection.Tokens.SingleOrDefault(t => t.TokenType == FinanceIntegrationTokenTypes.Access)?.ExpiresUtc;
        var status = connection.Status == FinanceIntegrationConnectionStatuses.Disabled ? "disconnected" : connection.Status;
        return new(ProviderKey, status == FinanceIntegrationConnectionStatuses.Connected, connection.Id,
            status, connection.ConnectedUtc, expiry, connection.Metadata[LastRefresh]?.GetValue<DateTime>(),
            connection.LastErrorSummary, connection.LastSyncUtc);
    }

    public async Task MarkNeedsReconnectAsync(Guid companyId, Guid connectionId, string safeReason, CancellationToken ct)
    {
        EnsureCompany(companyId);
        await using var lease = await AcquireAsync(companyId, ct);
        var connection = await ConnectionAsync(companyId, connectionId, ct);
        if (connection?.Status == FinanceIntegrationConnectionStatuses.Connected)
            await InvalidateAsync(connection, ct);
    }

    public async Task<bool> MarkRejectedAccessTokenAsync(Guid companyId, Guid connectionId, string rejectedToken, CancellationToken ct)
    {
        EnsureCompany(companyId);
        await using var lease = await AcquireAsync(companyId, ct);
        var connection = await ConnectionAsync(companyId, connectionId, ct);
        if (connection?.Status != FinanceIntegrationConnectionStatuses.Connected) return false;
        var access = connection.Tokens.SingleOrDefault(t => t.TokenType == FinanceIntegrationTokenTypes.Access);
        if (access is null || !string.Equals(Unseal(access), rejectedToken, StringComparison.Ordinal)) return false;
        await InvalidateAsync(connection, ct);
        return true;
    }

    public async Task<FinanceIntegrationConnectionDisconnectResult> DisconnectAsync(DisconnectFinanceIntegrationConnectionCommand command,
        CancellationToken ct)
    {
        EnsureProvider(command.ProviderKey);
        await RequireAdminAsync(command.CompanyId, command.UserId, ct);
        await using var lease = await AcquireAsync(command.CompanyId, ct);
        var connection = await ConnectionAsync(command.CompanyId, null, ct);
        if (connection is not null)
        {
            connection.Metadata.Remove(PendingState);
            connection.DisableAuthorization(Now);
            db.RemoveRange(connection.Tokens);
            Audit(connection, "disconnected");
            await db.SaveChangesAsync(ct);
        }
        return new(ProviderKey, command.CompanyId, connection?.Id, "disconnected", Now, "Spiris has been disconnected.");
    }

    private State? Unprotect(string state)
    {
        if (string.IsNullOrWhiteSpace(state) || state.Length > 16384) return null;
        try
        {
            var value = JsonSerializer.Deserialize<State>(stateProtector.Unprotect(state));
            return value?.ExpiresUtc > Now ? value : null;
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException or FormatException) { return null; }
    }

    private async Task<FinanceIntegrationConnection?> ConnectionAsync(Guid companyId, Guid? id, CancellationToken ct)
    {
        // A scope can request multiple access tokens; observe the latest committed rotation after taking the lease.
        var tracked = db.ChangeTracker.Entries<FinanceIntegrationConnection>()
            .SingleOrDefault(e => e.Entity.CompanyId == companyId && e.Entity.ProviderKey == ProviderKey);
        if (tracked is not null && tracked.State == EntityState.Unchanged)
        {
            await tracked.ReloadAsync(ct);
            foreach (var token in tracked.Entity.Tokens.ToArray()) await db.Entry(token).ReloadAsync(ct);
        }
        return await db.FinanceIntegrationConnections.Include(x => x.Tokens)
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.ProviderKey == ProviderKey && (!id.HasValue || x.Id == id), ct);
    }

    private DateTime SaveTokens(FinanceIntegrationConnection connection, SpirisAuthorizationClient.SpirisTokens tokens)
    {
        var expiry = Now.AddSeconds(tokens.ExpiresIn);
        Store(FinanceIntegrationTokenTypes.Access, tokens.AccessToken, expiry);
        if (!string.IsNullOrWhiteSpace(tokens.RefreshToken)) Store(FinanceIntegrationTokenTypes.Refresh, tokens.RefreshToken, null);
        return expiry;

        void Store(string type, string value, DateTime? expires)
        {
            var encrypted = encryption.Encrypt(connection.CompanyId, TokenPurpose(connection.Id, type), value);
            var existing = connection.Tokens.SingleOrDefault(t => t.TokenType == type);
            if (existing is null) db.Add(new FinanceIntegrationToken(connection, type, encrypted, expires, Now));
            else existing.Replace(encrypted, expires, Now);
        }
    }

    private async Task<FinanceIntegrationAccessTokenResult> InvalidateAsync(FinanceIntegrationConnection connection, CancellationToken ct)
    {
        const string message = "Reconnect Spiris to continue.";
        connection.RequireReauthorization(message, Now);
        db.RemoveRange(connection.Tokens);
        Audit(connection, "needs_reconnect");
        await db.SaveChangesAsync(ct);
        return Failure(true, message);
    }

    private void Audit(FinanceIntegrationConnection connection, string change) =>
        db.FinanceIntegrationAuditEvents.Add(new(Guid.NewGuid(), connection.CompanyId, connection.Id, ProviderKey,
            change, FinanceIntegrationAuditOutcomes.Succeeded, null, null, null, null, null, Now));

    private async Task RequireAdminAsync(Guid companyId, Guid actor, CancellationToken ct)
    {
        EnsureCompany(companyId);
        var membership = await memberships.ResolveAsync(companyId, ct);
        if (actor == Guid.Empty || user.UserId != actor || membership?.UserId != actor ||
            membership.MembershipRole is not (CompanyMembershipRole.Owner or CompanyMembershipRole.Admin))
            throw new UnauthorizedAccessException("Company administrator access is required.");
    }

    private async Task RequireExternalAccessAsync(Guid companyId, CancellationToken ct)
    {
        if (await externalActions.IsBlockedAsync(companyId, ct)) throw new UnauthorizedAccessException("External finance access is unavailable for this company.");
    }

    private void EnsureCompany(Guid companyId)
    {
        if (companyId == Guid.Empty || context.CompanyId != companyId) throw new UnauthorizedAccessException();
    }
    private void EnsureProvider(string key)
    {
        if (!string.Equals(key, ProviderKey, StringComparison.OrdinalIgnoreCase)) throw new FinanceIntegrationProviderNotFoundException(key);
    }
    private async Task<IDistributedLockHandle> AcquireAsync(Guid companyId, CancellationToken ct) =>
        await locks.TryAcquireAsync(LockKey(companyId), TimeSpan.FromMinutes(2), ct)
            ?? throw new InvalidOperationException("Spiris connection is busy. Retry shortly.");
    private static string LockKey(Guid companyId) => $"finance:spiris:connection:{companyId:N}";
    private static string Hash(string state) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state)));
    private static string TokenPurpose(Guid id, string type) => $"finance:spiris:{id:N}:{type}";
    private string Unseal(FinanceIntegrationToken token) => encryption.Decrypt(token.CompanyId, TokenPurpose(token.ConnectionId, token.TokenType), token.EncryptedToken);
    private FinanceIntegrationAccessTokenResult Failure(bool reconnect, string message) => new(ProviderKey, false, null, null, reconnect, message);
}
