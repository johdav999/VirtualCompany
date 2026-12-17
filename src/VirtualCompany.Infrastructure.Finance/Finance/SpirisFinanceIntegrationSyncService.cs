using System.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class SpirisFinanceIntegrationSyncService(VirtualCompanyDbContext db, IHttpClientFactory clients,
    [FromKeyedServices(FinanceIntegrationProviderKeys.Spiris)] IFinanceIntegrationOAuthService oauth,
    ISpirisRejectedTokenHandler rejectedTokens, SpirisFinanceIntegrationMapper mapper, TimeProvider clock) : IFinanceIntegrationSyncService
{
    public const string ClientName = "SpirisFinanceRead";
    private const string AuditType = "spiris_import";
    private static readonly (string Path, string Entity)[] Resources =
        [("customers", "customer"), ("suppliers", "supplier"), ("customerinvoices", "invoice"), ("supplierinvoices", "supplier_invoice")];
    public string ProviderKey => FinanceIntegrationProviderKeys.Spiris;

    public async Task<FinanceIntegrationSyncResult> SyncAsync(RunFinanceIntegrationSyncCommand command, CancellationToken ct)
    {
        Validate(command.ProviderKey, command.CompanyId);
        var connectionId = await db.FinanceIntegrationConnections.Where(x => x.CompanyId == command.CompanyId && x.ProviderKey == ProviderKey
            && x.Status == FinanceIntegrationConnectionStatuses.Connected && (!command.ConnectionId.HasValue || x.Id == command.ConnectionId))
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct) ?? throw new SpirisConnectionUnavailableException();
        var started = clock.GetUtcNow().UtcDateTime;
        var counts = new List<FinanceIntegrationEntitySyncResult>();
        var retries = 0;
        using var client = clients.CreateClient(ClientName);
        try
        {
            foreach (var resource in Resources)
            {
                var result = new FinanceIntegrationEntitySyncResult(resource.Entity, 0, 0, 0, 0);
                counts.Add(result);
                for (var page = 1; ; page++)
                {
                    var readStarted = clock.GetUtcNow().UtcDateTime;
                    using var response = await ReadAsync(client, command.CompanyId, connectionId, resource.Path, page, () => retries++, ct);
                    await using var stream = await response.Content.ReadAsStreamAsync(ct);
                    using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                    var (rows, pages) = ReadPage(document.RootElement, page);
                    foreach (var row in rows.EnumerateArray())
                    {
                        try
                        {
                            var mutation = await ApplyRowAsync(command.CompanyId, connectionId, resource.Entity, row, readStarted, ct);
                            switch (mutation)
                            {
                                case SpirisMutation.Created: result.Created++; break;
                                case SpirisMutation.Updated: result.Updated++; break;
                                case SpirisMutation.Skipped: result.Skipped++; break;
                            }
                        }
                        catch (SpirisImportException e) { RecordError(result, e.Message); }
                        catch (DbUpdateException) { RecordError(result, "spiris_storage_conflict"); }
                    }
                    if (page >= pages) break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (counts.Count > 0) RecordError(counts[^1], "spiris_import_cancelled");
            await FinishAsync(command, connectionId, started, counts, retries, CancellationToken.None);
            throw;
        }
        catch (Exception e) when (e is SpirisImportException or JsonException or HttpRequestException or OperationCanceledException or IOException)
        {
            RecordError(counts[^1], e is SpirisImportException known ? known.Message : "spiris_read_failed");
        }
        return await FinishAsync(command, connectionId, started, counts, retries, ct);
    }

    private async Task<HttpResponseMessage> ReadAsync(HttpClient client, Guid companyId, Guid connectionId, string path,
        int page, Action retried, CancellationToken ct)
    {
        var changedTokenRetried = false;
        var throttleRetries = 0;
        while (true)
        {
            FinanceIntegrationAccessTokenResult token;
            try { token = await oauth.GetValidAccessTokenAsync(new(ProviderKey, companyId, connectionId), ct); }
            catch (InvalidOperationException) { throw new SpirisImportException("spiris_configuration_unavailable"); }
            if (!token.Succeeded || string.IsNullOrWhiteSpace(token.AccessToken)) throw new SpirisImportException("spiris_token_unavailable");
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{SpirisOAuthService.ApiBaseUrl}{path}?$page={page}&$pagesize=100");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    if (await rejectedTokens.MarkRejectedAccessTokenAsync(companyId, connectionId, token.AccessToken, ct) || changedTokenRetried)
                        throw new SpirisImportException("spiris_reconnect_required");
                    changedTokenRetried = true;
                }
                else if (response.StatusCode == HttpStatusCode.TooManyRequests && throttleRetries < 2)
                {
                    var retryAfter = response.Headers.RetryAfter;
                    var delay = retryAfter?.Delta ?? retryAfter?.Date - clock.GetUtcNow() ?? TimeSpan.FromSeconds(1 << throttleRetries);
                    if (delay > TimeSpan.FromSeconds(15)) throw new SpirisImportException("spiris_rate_limited");
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, clock, ct);
                    throttleRetries++;
                }
                else throw new SpirisImportException($"spiris_http_{(int)response.StatusCode}");
            }
            retried();
        }
    }

    private async Task<SpirisMutation> ApplyRowAsync(Guid company, Guid connection, string entityType, JsonElement row, DateTime readStarted, CancellationToken ct)
    {
        // A whole row including its provenance is the commit boundary. A failed or duplicate row cannot publish a dangling reference.
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
            try
            {
                if (!await db.FinanceIntegrationConnections.AnyAsync(x => x.CompanyId == company && x.Id == connection && x.ProviderKey == ProviderKey
                    && x.Status == FinanceIntegrationConnectionStatuses.Connected, ct)) throw new SpirisImportException("spiris_connection_unavailable");
                if (row.ValueKind != JsonValueKind.Object) throw new SpirisImportException("spiris_invalid_record");
                var mutation = await mapper.ApplyAsync(company, connection, entityType, row, readStarted, ct);
                if (mutation != SpirisMutation.Skipped) await db.SaveChangesAsync(ct);
                if (tx != null) await tx.CommitAsync(ct);
                return mutation;
            }
            finally { db.ChangeTracker.Clear(); }
        });
    }

    internal static (JsonElement Data, int Pages) ReadPage(JsonElement root, int page)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Data", out var rows) || rows.ValueKind != JsonValueKind.Array
            || !root.TryGetProperty("Meta", out var meta) || meta.ValueKind != JsonValueKind.Object
            || !meta.TryGetProperty("CurrentPage", out var current) || current.ValueKind != JsonValueKind.Number || !current.TryGetInt32(out var active) || active != page
            || !meta.TryGetProperty("TotalNumberOfPages", out var total) || total.ValueKind != JsonValueKind.Number || !total.TryGetInt32(out var pages)
            || pages is < 0 or > 10000 || (pages < page && !(pages == 0 && page == 1 && rows.GetArrayLength() == 0))
            || (page < pages && rows.GetArrayLength() == 0)) throw new SpirisImportException("spiris_invalid_pagination");
        return (rows, pages);
    }

    private static void RecordError(FinanceIntegrationEntitySyncResult entity, string error)
    {
        entity.Errors++;
        entity.ErrorSummary ??= error;
    }

    private async Task<FinanceIntegrationSyncResult> FinishAsync(RunFinanceIntegrationSyncCommand command, Guid connectionId, DateTime started,
        List<FinanceIntegrationEntitySyncResult> counts, int retries, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var created = counts.Sum(x => x.Created);
        var updated = counts.Sum(x => x.Updated);
        var skipped = counts.Sum(x => x.Skipped);
        var errors = counts.Sum(x => x.Errors);
        var status = errors == 0 ? FinanceIntegrationSyncStatuses.Succeeded : created + updated + skipped == 0
            ? FinanceIntegrationSyncStatuses.Failed : FinanceIntegrationSyncStatuses.Partial;
        var reason = errors == 0 ? null : string.Join(", ", counts.Where(x => x.Errors > 0).Select(x => $"{x.EntityType}/{x.ErrorSummary}"));
        var retryOutcome = retries == 0 ? null : errors == 0 ? "succeeded" : "completed_with_errors";
        var result = new FinanceIntegrationSyncResult(ProviderKey, command.CompanyId, connectionId, started, now, status, created, updated, skipped, errors, counts, reason, retries, retryOutcome);
        var connection = await db.FinanceIntegrationConnections.SingleAsync(x => x.CompanyId == command.CompanyId && x.Id == connectionId && x.ProviderKey == ProviderKey, ct);
        if (errors == 0) connection.MarkSyncSucceeded(now);
        else connection.MarkSyncFailed(reason!, now);
        var audit = new FinanceIntegrationAuditEvent(Guid.NewGuid(), command.CompanyId, connectionId, ProviderKey, AuditType,
            errors == 0 ? FinanceIntegrationAuditOutcomes.Succeeded : FinanceIntegrationAuditOutcomes.Failed, null, null, null,
            command.CorrelationId, status, now, created, updated, skipped, errors);
        audit.Metadata["startedUtc"] = started;
        audit.Metadata["entities"] = JsonSerializer.SerializeToNode(counts);
        audit.Metadata["errorSummary"] = reason;
        audit.Metadata["retryAttempts"] = retries;
        audit.Metadata["retryOutcome"] = retryOutcome;
        audit.Metadata["actorUserId"] = command.ActorUserId;
        db.FinanceIntegrationAuditEvents.Add(audit);
        await db.SaveChangesAsync(ct);
        return result;
    }

    public async Task<FinanceIntegrationSyncHistoryResult> GetHistoryAsync(GetFinanceIntegrationSyncHistoryQuery query, CancellationToken ct)
    {
        Validate(query.ProviderKey, query.CompanyId);
        var events = await db.FinanceIntegrationAuditEvents.AsNoTracking().Where(x => x.CompanyId == query.CompanyId && x.ProviderKey == ProviderKey && x.EventType == AuditType)
            .OrderByDescending(x => x.CreatedUtc).ThenByDescending(x => x.Id).Take(Math.Clamp(query.Limit, 1, 100)).ToListAsync(ct);
        return new(ProviderKey, query.CompanyId, events.Select(x => new FinanceIntegrationSyncHistoryItem(x.Id, x.ConnectionId,
            x.Metadata["startedUtc"]!.GetValue<DateTime>(), x.CreatedUtc, x.Summary!, x.CreatedCount, x.UpdatedCount, x.SkippedCount, x.ErrorCount,
            x.Summary!, x.Metadata["errorSummary"]?.GetValue<string>(), x.Metadata["retryAttempts"]?.GetValue<int>() ?? 0,
            x.Metadata["retryOutcome"]?.GetValue<string>(), x.Metadata["entities"]?.Deserialize<List<FinanceIntegrationEntitySyncResult>>())).ToList());
    }

    private void Validate(string key, Guid companyId)
    {
        if (!string.Equals(key, ProviderKey, StringComparison.OrdinalIgnoreCase)) throw new FinanceIntegrationProviderNotFoundException(key);
        if (companyId == Guid.Empty) throw new ArgumentException("CompanyId is required.", nameof(companyId));
    }
}
