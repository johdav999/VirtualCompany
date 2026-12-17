using System.Data;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class XeroSyncService(VirtualCompanyDbContext db, XeroOAuthService oauth, XeroAccountingReadClient client,
    TimeProvider clock, ICompanyContextAccessor context, IAccountingAuthorityPolicy authority) : IFinanceIntegrationSyncService, IFinanceIntegrationMapper
{
    public string ProviderKey => FinanceIntegrationProviderKeys.Xero;
    internal const string Observation = "xero_receivable_observed";
    private const string SyncEvent = "sync_completed";

    public async Task<FinanceIntegrationSyncResult> SyncAsync(RunFinanceIntegrationSyncCommand command, CancellationToken ct)
    {
        Validate(command.ProviderKey, command.CompanyId);
        var started = clock.GetUtcNow().UtcDateTime;
        var session = await oauth.GetSessionAsync(command.CompanyId, command.ConnectionId, ct);
        try
        {
            var london = TimeZoneInfo.ConvertTimeFromUtc(started, TimeZoneInfo.FindSystemTimeZoneById("Europe/London"));
            var reportDay = DateOnly.FromDateTime(london);
            var permitted = await authority.EvaluateAsync(new(command.CompanyId, reportDay, AccountingAuthorityOperationValues.ImportProjection, ProviderKey), ct);
            if (!permitted.IsAllowed) throw new XeroAuthorityException();
            var snapshot = await client.ReadAsync(session, reportDay, ct);
            return await StoreAsync(command, session, started, london.Date, snapshot, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or JsonException or InvalidDataException
            or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or OverflowException
            or DbUpdateException or OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            var summary = SafeError(ex);
            var connection = await Connection(command.CompanyId, session).SingleOrDefaultAsync(ct);
            var completed = clock.GetUtcNow().UtcDateTime;
            if (connection is not null && !(connection.LastSyncUtc >= started)) connection.MarkSyncFailed(summary, completed);
            AddAudit(command, session.ConnectionId, started, completed, FinanceIntegrationAuditOutcomes.Failed, summary, [], 1);
            await db.SaveChangesAsync(ct);
            return new(ProviderKey, command.CompanyId, session.ConnectionId, started, completed, FinanceIntegrationSyncStatuses.Failed,
                0, 0, 0, 1, [], summary);
        }
    }

    internal async Task<FinanceIntegrationSyncResult> StoreAsync(RunFinanceIntegrationSyncCommand command, XeroSession session,
        DateTime started, DateTime localDay, XeroAccountingSnapshot snapshot, CancellationToken ct)
    {
        var auditId = Guid.NewGuid();
        FinanceIntegrationSyncResult? saved = null;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            if (saved is not null && await db.FinanceIntegrationAuditEvents.IgnoreQueryFilters().AnyAsync(x =>
                x.Id == auditId && x.CompanyId == command.CompanyId && x.ConnectionId == session.ConnectionId &&
                x.ProviderKey == ProviderKey && x.Outcome == FinanceIntegrationAuditOutcomes.Succeeded, ct)) return saved;
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            saved = await ApplySnapshotAsync(command, session, started, localDay, snapshot, auditId, ct);
            await tx.CommitAsync(ct);
            return saved;
        });
    }

    private async Task<FinanceIntegrationSyncResult> ApplySnapshotAsync(RunFinanceIntegrationSyncCommand command, XeroSession session,
        DateTime started, DateTime localDay, XeroAccountingSnapshot snapshot, Guid auditId, CancellationToken ct)
    {
        var company = command.CompanyId;
        // Check the binding after the network round trip, under the same lock as the import.
        var connection = await Connection(company, session).SingleOrDefaultAsync(ct)
            ?? throw new InvalidDataException("The Xero connection changed during sync.");
        if (connection.LastSyncUtc >= started) throw new InvalidDataException("A newer Xero sync already completed.");
        var reportDay = DateOnly.FromDateTime(localDay);
        var importDates = await AllowedDatesAsync(company, snapshot.Invoices.Select(x => DateOnly.FromDateTime(x.Issued)).Append(reportDay), ct);
        if (!importDates.Contains(reportDay)) throw new XeroAuthorityException();
        var refs = await db.FinanceExternalReferences.IgnoreQueryFilters()
            .Where(x => x.CompanyId == company && x.ConnectionId == session.ConnectionId && x.ProviderKey == ProviderKey &&
                (x.EntityType == "invoice" || x.EntityType == "customer" || x.EntityType == "account"))
            .ToDictionaryAsync(x => (x.EntityType, x.ExternalId), ct);
        var importedInvoiceIds = refs.Values.Where(x => x.EntityType == "invoice").Select(x => x.InternalRecordId).ToArray();
        var invoiceRows = await db.FinanceInvoices.IgnoreQueryFilters().Where(x => x.CompanyId == company && importedInvoiceIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var sourceNumbers = snapshot.Invoices.Select(x => x.Number).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var existingNumbers = await db.FinanceInvoices.IgnoreQueryFilters().Where(x => x.CompanyId == company && sourceNumbers.Contains(x.InvoiceNumber))
            .Select(x => new { x.InvoiceNumber, x.Id }).ToListAsync(ct);
        var occupied = existingNumbers.ToDictionary(x => x.InvoiceNumber, StringComparer.OrdinalIgnoreCase);
        var exported = await db.FinanceIntegrationWriteCommands.IgnoreQueryFilters().Where(x => x.CompanyId == company &&
                x.ConnectionId == session.ConnectionId && x.CommandType == FinanceIntegrationWriteCommandTypes.InvoiceExport &&
                x.Path == "/Invoices" && x.AuthorityOperation == AccountingAuthorityOperationValues.DownstreamExport &&
                x.ExternalId != null && x.Status == FinanceIntegrationWriteCommandStatuses.Executed)
            .Select(x => x.ExternalId!).ToListAsync(ct);
        var exportedIds = exported.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var imported = new Counts("invoice", snapshot.ExcludedInvoices);
        var observed = new HashSet<string>();
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var row in snapshot.Invoices)
        {
            var key = row.Id.ToString("D");
            observed.Add(key);
            if (!importDates.Contains(DateOnly.FromDateTime(row.Issued)) || exportedIds.Contains(key)) { imported.Skipped++; continue; }
            var reference = refs.GetValueOrDefault(("invoice", key));
            if (occupied.TryGetValue(row.Number, out var other) && other.Id != reference?.InternalRecordId)
                throw new XeroImportConflictException();
            var contactKey = ("customer", row.ContactId.ToString("D"));
            if (!refs.TryGetValue(contactKey, out var contactRef))
            {
                var contact = new FinanceCounterparty(Guid.NewGuid(), company, row.Contact, "customer", createdUtc: now);
                db.FinanceCounterparties.Add(contact);
                contactRef = AddReference(company, session, contact, contact.Id, contactKey.Item1, contactKey.Item2, null, now);
                refs.Add(contactKey, contactRef);
            }
            var facts = InvoiceFacts(row, localDay);
            FinanceInvoice invoice;
            if (reference is null)
            {
                invoice = new FinanceInvoice(Guid.NewGuid(), company, contactRef.InternalRecordId, row.Number, row.Issued, row.Due, row.Total,
                    "GBP", facts.Status, createdUtc: now, updatedUtc: now, settlementStatus: facts.Settlement, postingStatus: facts.Posting,
                    dueStatus: facts.DueStatus, providerStatus: row.Status, paidAmount: facts.Settled, authority: "provider");
                db.FinanceInvoices.Add(invoice);
                AddReference(company, session, invoice, invoice.Id, "invoice", key, row.Number, now);
                imported.Created++;
            }
            else
            {
                if (!invoiceRows.TryGetValue(reference.InternalRecordId, out invoice!) || invoice.Authority != "provider")
                    throw new XeroImportConflictException();
                if (invoice.PaidAmount == facts.Settled && invoice.Amount == row.Total && invoice.IssuedUtc == row.Issued &&
                    invoice.DueUtc == row.Due && invoice.CounterpartyId == contactRef.InternalRecordId &&
                    invoice.ProviderStatus == row.Status && invoice.DueStatus == facts.DueStatus && invoice.InvoiceNumber == row.Number &&
                    invoice.SettlementStatus == facts.Settlement)
                {
                    imported.Skipped++;
                    continue;
                }
                invoice.ApplySyncedSnapshot(contactRef.InternalRecordId, row.Issued, row.Due, row.Total, "GBP", facts.Status,
                    facts.Settlement, facts.Posting, facts.DueStatus, providerStatus: row.Status, paidAmount: facts.Settled);
                db.Entry(invoice).Property(x => x.InvoiceNumber).CurrentValue = row.Number;
                reference.Refresh(row.Number, null, now);
                imported.Updated++;
            }
            // These are observations of balances, never synthetic payments or allocations.
            var evidence = new FinanceIntegrationAuditEvent(Guid.NewGuid(), company, session.ConnectionId, ProviderKey, Observation,
                FinanceIntegrationAuditOutcomes.Succeeded, "invoice", invoice.Id, key, command.CorrelationId, null, now);
            evidence.Metadata["total"] = row.Total;
            evidence.Metadata["open"] = row.Status == "VOIDED" ? 0m : row.AmountDue;
            db.FinanceIntegrationAuditEvents.Add(evidence);
        }
        if (refs.Values.Any(x => x.EntityType == "invoice" && !observed.Contains(x.ExternalId))) throw new XeroImportConflictException();
        var cash = await StoreBalancesAsync(company, session, snapshot, refs, now, ct);
        var results = new[] { imported.Result(), cash.Result() };
        connection.MarkSyncSucceeded(now);
        AddAudit(command, session.ConnectionId, started, now, FinanceIntegrationAuditOutcomes.Succeeded, null, results, 0, auditId);
        await db.SaveChangesAsync(ct);
        return new(ProviderKey, company, session.ConnectionId, started, now, FinanceIntegrationSyncStatuses.Succeeded,
            results.Sum(x => x.Created), results.Sum(x => x.Updated), results.Sum(x => x.Skipped), 0, results);
    }

    private async Task<Counts> StoreBalancesAsync(Guid company, XeroSession session, XeroAccountingSnapshot snapshot,
        Dictionary<(string, string), FinanceExternalReference> refs, DateTime now, CancellationToken ct)
    {
        var rows = new Counts("bank_balance", snapshot.ExcludedBanks);
        var accounts = refs.Values.Where(x => x.EntityType == "account").ToList();
        if (accounts.Any(x => !snapshot.Balances.Any(y => y.Id.ToString("D") == x.ExternalId))) throw new XeroImportConflictException();
        var ids = accounts.Select(x => x.InternalRecordId).ToArray();
        if (snapshot.Balances.Count > 0 && await db.FinanceAccounts.IgnoreQueryFilters()
            .AnyAsync(x => x.CompanyId == company && !ids.Contains(x.Id), ct))
        {
            var balances = await CompanyFinanceReadService.BuildAccountBalancesAsync(db, company, now, ct);
            if (balances.Any(x => !ids.Contains(x.AccountId) && x.Amount != 0m &&
                CompanyFinanceReadService.IsCashAccount(x.AccountName, x.AccountCode, x.AccountType))) throw new XeroCashOverlapException();
        }
        var existingAccounts = await db.FinanceAccounts.IgnoreQueryFilters().Where(x => x.CompanyId == company && ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var latest = await db.FinanceBalances.IgnoreQueryFilters().Where(x => x.CompanyId == company && ids.Contains(x.AccountId))
            .GroupBy(x => x.AccountId).Select(g => g.OrderByDescending(x => x.AsOfUtc).First()).ToListAsync(ct);
        var amounts = latest.ToDictionary(x => x.AccountId, x => x.Amount);
        foreach (var bank in snapshot.Balances)
        {
            var external = bank.Id.ToString("D");
            var name = $"Xero Bank · {bank.Name}";
            if (name.Length > 160) name = name[..160];
            var reference = refs.GetValueOrDefault(("account", external));
            FinanceAccount account;
            if (reference is null)
            {
                account = new FinanceAccount(Guid.NewGuid(), company, bank.Id.ToString("N"), name, "cash", "GBP", 0m, now);
                db.FinanceAccounts.Add(account);
                reference = AddReference(company, session, account, account.Id, "account", external, null, now);
                rows.Created++;
            }
            else
            {
                if (!existingAccounts.TryGetValue(reference.InternalRecordId, out account!)) throw new XeroImportConflictException();
                if (account.Name == name && amounts.TryGetValue(account.Id, out var previous) && previous == bank.Amount)
                {
                    rows.Skipped++;
                    continue;
                }
                account.Rename(name, now);
                rows.Updated++;
            }
            var balance = new FinanceBalance(Guid.NewGuid(), company, account.Id, now, bank.Amount, "GBP", now);
            db.FinanceBalances.Add(balance);
            TrackSource(balance, external, reference.Id);
        }
        return rows;
    }

    private async Task<HashSet<DateOnly>> AllowedDatesAsync(Guid company, IEnumerable<DateOnly> dates, CancellationToken ct)
    {
        var periods = await db.AccountingAuthorityPeriods.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == company)
            .OrderByDescending(x => x.EffectiveFrom).Select(x => new { x.Id, x.EffectiveFrom, x.EffectiveTo }).ToListAsync(ct);
        var allowed = new HashSet<DateOnly>();
        // The policy is constant within an authority period, including the unconfigured fallback.
        foreach (var group in dates.Distinct().GroupBy(date => periods.FirstOrDefault(p =>
                     p.EffectiveFrom <= date && (p.EffectiveTo == null || p.EffectiveTo >= date))?.Id))
        {
            var decision = await authority.EvaluateAsync(new(company, group.First(), AccountingAuthorityOperationValues.ImportProjection, ProviderKey), ct);
            if (decision.IsAllowed) allowed.UnionWith(group);
        }
        return allowed;
    }

    private IQueryable<FinanceIntegrationConnection> Connection(Guid company, XeroSession session) =>
        db.FinanceIntegrationConnections.IgnoreQueryFilters().Where(x => x.CompanyId == company && x.ProviderKey == ProviderKey &&
            x.Id == session.ConnectionId && x.Status == FinanceIntegrationConnectionStatuses.Connected &&
            x.ProviderTenantId == session.TenantId.ToString());

    private FinanceExternalReference AddReference(Guid company, XeroSession session, object record, Guid id, string type,
        string external, string? number, DateTime now)
    {
        var reference = new FinanceExternalReference(Guid.NewGuid(), company, session.ConnectionId, ProviderKey, type,
            id, external, number, null, now);
        db.FinanceExternalReferences.Add(reference);
        TrackSource(record, external, reference.Id);
        return reference;
    }

    private void TrackSource(object record, string external, Guid reference)
    {
        var entry = db.Entry(record);
        entry.Property("SourceType").CurrentValue = FinanceRecordSourceTypes.Integration;
        entry.Property("ProviderKey").CurrentValue = ProviderKey;
        entry.Property("ProviderExternalId").CurrentValue = external;
        entry.Property("FinanceExternalReferenceId").CurrentValue = reference;
    }

    private void AddAudit(RunFinanceIntegrationSyncCommand command, Guid connection, DateTime start, DateTime finish,
        string outcome, string? error, IReadOnlyList<FinanceIntegrationEntitySyncResult> entities, int errors, Guid? id = null)
    {
        var audit = new FinanceIntegrationAuditEvent(id ?? Guid.NewGuid(), command.CompanyId, connection, ProviderKey, SyncEvent,
            outcome, null, null, null, command.CorrelationId, error, finish, entities.Sum(x => x.Created),
            entities.Sum(x => x.Updated), entities.Sum(x => x.Skipped), errors);
        audit.Metadata["startedUtc"] = start;
        audit.Metadata["actorUserId"] = command.ActorUserId?.ToString();
        db.FinanceIntegrationAuditEvents.Add(audit);
    }

    public async Task<FinanceIntegrationSyncHistoryResult> GetHistoryAsync(GetFinanceIntegrationSyncHistoryQuery query, CancellationToken ct)
    {
        Validate(query.ProviderKey, query.CompanyId);
        var events = await db.FinanceIntegrationAuditEvents.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == query.CompanyId && x.ProviderKey == ProviderKey && x.EventType == SyncEvent)
            .OrderByDescending(x => x.CreatedUtc).Take(Math.Clamp(query.Limit, 1, 100)).ToListAsync(ct);
        return new(ProviderKey, query.CompanyId, events.Select(x => new FinanceIntegrationSyncHistoryItem(x.Id, x.ConnectionId,
            x.Metadata["startedUtc"]?.GetValue<DateTime>() ?? x.CreatedUtc, x.CreatedUtc, x.Outcome, x.CreatedCount, x.UpdatedCount,
            x.SkippedCount, x.ErrorCount, x.Summary ?? "Xero", x.Summary)).ToList());
    }

    internal static (string Status, string Settlement, string Posting, string DueStatus, decimal Settled) InvoiceFacts(XeroReceivable row, DateTime localDay)
    {
        var cancelled = row.Status == "VOIDED";
        var settled = cancelled ? 0m : row.Total - row.AmountDue;
        var status = cancelled ? "void" : row.AmountDue == 0m ? "paid" : "open";
        var settlement = row.Credited > 0m && row.Credited == row.Total ? FinanceSettlementStatuses.Credited :
            !cancelled && row.AmountDue == 0m ? FinanceSettlementStatuses.Paid :
            settled > 0m ? FinanceSettlementStatuses.PartiallyPaid : FinanceSettlementStatuses.Unpaid;
        var due = cancelled || row.AmountDue == 0m ? FinanceDocumentDueStatuses.NotDue :
            row.Due.Date < localDay.Date ? FinanceDocumentDueStatuses.Overdue :
            row.Due.Date <= localDay.Date.AddDays(7) ? FinanceDocumentDueStatuses.DueSoon : FinanceDocumentDueStatuses.NotDue;
        return (status, settlement, cancelled ? FinanceDocumentPostingStatuses.Cancelled : FinanceDocumentPostingStatuses.Booked, due, settled);
    }

    private static string SafeError(Exception ex) => (ex, System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) switch
    {
        (HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests }, "sv") => "Xeros anropsgräns har nåtts. Försök synkronisera senare.",
        (HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests }, _) => "Xero rate limit reached. Retry the sync later.",
        (HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }, "sv") => "Kontrollera anslutningen till Xero och dess behörigheter.",
        (HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }, _) => "Review the Xero connection and its permissions.",
        (HttpRequestException or OperationCanceledException, "sv") => "Xero är inte tillgängligt. Försök synkronisera senare.",
        (HttpRequestException or OperationCanceledException, _) => "Xero is unavailable. Retry the sync later.",
        (XeroAuthorityException, "sv") => "Välj Xero som extern redovisningskälla eller migreringskälla för bankrapportens datum innan synkronisering.",
        (XeroAuthorityException, _) => "Select Xero as the external accounting or migration provider for the bank report date before syncing.",
        (XeroCashOverlapException, "sv") => "Stäm av befintliga kassasaldon från andra källor innan du importerar Xeros bankkonton.",
        (XeroCashOverlapException, _) => "Reconcile existing cash balances from other sources before importing Xero bank accounts.",
        (XeroImportConflictException or DbUpdateException, "sv") => "Kontrollera krockande fakturanummer, saknade poster och bankkonton innan du synkroniserar med Xero igen.",
        (XeroImportConflictException or DbUpdateException, _) => "Review conflicting invoice numbers, missing records or bank accounts before retrying the Xero sync.",
        (_, "sv") => "Xero returnerade ofullständiga eller motstridiga uppgifter. Kontrollera anslutningen och försök igen.",
        _ => "Xero returned incomplete or inconsistent accounting data. Refresh the connection and retry."
    };

    private void Validate(string key, Guid company)
    {
        if (!string.Equals(key, ProviderKey, StringComparison.OrdinalIgnoreCase)) throw new FinanceIntegrationProviderNotFoundException(key);
        if (company == Guid.Empty || context.CompanyId != company) throw new UnauthorizedAccessException();
    }

    private sealed class Counts(string type, int skipped)
    {
        public int Created { get; set; }
        public int Updated { get; set; }
        public int Skipped { get; set; } = skipped;
        public FinanceIntegrationEntitySyncResult Result() => new(type, Created, Updated, Skipped, 0);
    }
    private sealed class XeroImportConflictException : InvalidOperationException;
    private sealed class XeroAuthorityException : InvalidOperationException;
    private sealed class XeroCashOverlapException : InvalidOperationException;
}
