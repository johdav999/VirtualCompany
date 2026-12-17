using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

// Only the four documented list resources below are accepted. Provider identifiers are scoped to a connection.
public sealed class SpirisFinanceIntegrationMapper(VirtualCompanyDbContext db, ICustomerBillingProviderSyncGuard billingGuard) : IFinanceIntegrationMapper
{
    public string ProviderKey => FinanceIntegrationProviderKeys.Spiris;

    internal async Task<SpirisMutation> ApplyAsync(Guid companyId, Guid connectionId, string entityType, JsonElement row,
        DateTime readStartedUtc, CancellationToken ct)
    {
        var id = RequiredGuid(row, "Id");
        var externalId = id.ToString("D");
        var reference = await db.FinanceExternalReferences.SingleOrDefaultAsync(x => x.CompanyId == companyId &&
            x.ConnectionId == connectionId && x.ProviderKey == ProviderKey && x.EntityType == entityType && x.ExternalId == externalId, ct);
        var version = ReadDate(row, entityType == "customer" ? "ChangedUtc" : "ModifiedUtc");
        if (reference != null && (version < reference.ExternalUpdatedUtc ||
            ((version == null || version == reference.ExternalUpdatedUtc) && reference.UpdatedUtc > readStartedUtc)))
            return SpirisMutation.Skipped;

        var isContact = entityType is "customer" or "supplier";
        // Deleted and draft suppliers' documents can be sparse. They must never become outstanding bills.
        if (entityType == "supplier_invoice" && row.TryGetProperty("Status", out var state)
            && state.ValueKind == JsonValueKind.Number && state.TryGetInt32(out var statusCode) && statusCode is 0 or 2)
        {
            if (reference == null) return SpirisMutation.Skipped;
            var old = await db.FinanceBills.SingleAsync(x => x.CompanyId == companyId && x.Id == reference.InternalRecordId, ct);
            var posting = statusCode == 0 ? FinanceDocumentPostingStatuses.Draft : FinanceDocumentPostingStatuses.Cancelled;
            if (old.PostingStatus == posting && reference.ExternalUpdatedUtc == version) return SpirisMutation.Skipped;
            old.ApplySyncedSnapshot(old.CounterpartyId, old.ReceivedUtc, old.DueUtc, old.Amount, old.Currency,
                statusCode == 0 ? "draft" : "void", old.SettlementStatus, posting, FinanceDocumentDueStatuses.NotDue,
                old.DocumentKind, paidAmount: old.PaidAmount);
            reference.Refresh(reference.ExternalNumber, version, readStartedUtc);
            return SpirisMutation.Updated;
        }
        var numberField = entityType switch { "customer" => "CustomerNumber", "supplier" => "SupplierNumber", _ => "InvoiceNumber" };
        var number = RequiredNumber(row, numberField);
        var internalId = reference?.InternalRecordId ?? Guid.NewGuid();
        object entity;
        if (isContact)
        {
            var name = RequiredText(row, "Name", 200);
            var email = OptionalText(row, "EmailAddress", 256);
            var taxId = OptionalText(row, "CorporateIdentityNumber", 64);
            var party = reference == null ? null : await db.FinanceCounterparties.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == internalId, ct);
            if (party == null)
            {
                party = new FinanceCounterparty(internalId, companyId, name, entityType, email, taxId: taxId);
                db.FinanceCounterparties.Add(party);
            }
            else if (party.Name != name || party.Email != email || party.TaxId != taxId)
            {
                if (entityType == "customer")
                    await CustomerInvoiceSnapshotWriter.CaptureBeforeLegacyMasterChangeAsync(db, companyId, party, ct);
                if (entityType == "supplier" || await billingGuard.ApplyOrDetectConflictAsync(companyId, party, name, email, taxId,
                    $"spiris:{connectionId:D}:{externalId}", readStartedUtc, ct))
                    party.UpdateMasterData(name, entityType, email, party.PaymentTerms, taxId, party.CreditLimit,
                        party.PreferredPaymentMethod, party.DefaultAccountMapping);
            }
            entity = party;
        }
        else
        {
            var purchase = entityType == "supplier_invoice";
            var snapshot = SpirisDocumentSnapshot.Read(row, purchase, readStartedUtc.Date);
            var contactType = purchase ? "supplier" : "customer";
            var partyExternalId = RequiredGuid(row, purchase ? "SupplierId" : "CustomerId").ToString("D");
            var partyId = await db.FinanceExternalReferences.Where(x => x.CompanyId == companyId && x.ConnectionId == connectionId
                && x.ProviderKey == ProviderKey && x.EntityType == contactType && x.ExternalId == partyExternalId)
                .Select(x => (Guid?)x.InternalRecordId).SingleOrDefaultAsync(ct) ?? throw Invalid("missing_counterparty");
            if (reference != null && reference.ExternalNumber != number) throw Invalid("changed_invoice_number");
            entity = purchase
                ? await ApplyBillAsync(companyId, internalId, partyId, number, id, snapshot, ct)
                : await ApplyInvoiceAsync(companyId, internalId, partyId, number, snapshot, ct);
        }
        var created = db.Entry(entity).State == EntityState.Added;
        if (reference == null)
        {
            reference = new FinanceExternalReference(Guid.NewGuid(), companyId, connectionId, ProviderKey, entityType, internalId,
                externalId, number, version, readStartedUtc);
            db.FinanceExternalReferences.Add(reference);
        }
        else if (!created && !db.ChangeTracker.HasChanges() && reference.ExternalNumber == number && reference.ExternalUpdatedUtc == version)
            return SpirisMutation.Skipped;
        else
            reference.Refresh(number, version, readStartedUtc);

        var entry = db.Entry(entity);
        entry.Property("SourceType").CurrentValue = FinanceRecordSourceTypes.Integration;
        entry.Property("ProviderKey").CurrentValue = ProviderKey;
        entry.Property("ProviderExternalId").CurrentValue = externalId;
        entry.Property("FinanceExternalReferenceId").CurrentValue = reference.Id;
        return created ? SpirisMutation.Created : SpirisMutation.Updated;
    }

    private async Task<FinanceInvoice> ApplyInvoiceAsync(Guid company, Guid id, Guid party, string number, SpirisDocumentSnapshot s, CancellationToken ct)
    {
        var invoice = await db.FinanceInvoices.SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == id, ct);
        if (invoice == null)
        {
            if (await db.FinanceInvoices.AnyAsync(x => x.CompanyId == company && x.InvoiceNumber == number, ct)) throw Invalid("invoice_number_conflict");
            invoice = new FinanceInvoice(id, company, party, number, s.Issued, s.Due, s.Amount, s.Currency, s.Status,
                settlementStatus: s.Settlement, postingStatus: s.Posting, dueStatus: s.DueStatus, documentKind: s.Kind,
                paidAmount: s.Settled, authority: "provider");
            db.FinanceInvoices.Add(invoice);
        }
        else if (invoice.InvoiceNumber != number) throw Invalid("changed_invoice_number");
        else if ((invoice.CounterpartyId, invoice.IssuedUtc, invoice.DueUtc, invoice.Amount, invoice.Currency, invoice.Status,
            invoice.SettlementStatus, invoice.PostingStatus, invoice.DueStatus, invoice.DocumentKind, invoice.PaidAmount) !=
            (party, s.Issued, s.Due, s.Amount, s.Currency, s.Status, s.Settlement, s.Posting, s.DueStatus, s.Kind, s.Settled))
            invoice.ApplySyncedSnapshot(party, s.Issued, s.Due, s.Amount, s.Currency, s.Status, s.Settlement, s.Posting, s.DueStatus, s.Kind, paidAmount: s.Settled);
        return invoice;
    }

    private async Task<FinanceBill> ApplyBillAsync(Guid company, Guid id, Guid party, string number, Guid providerId, SpirisDocumentSnapshot s, CancellationToken ct)
    {
        var bill = await db.FinanceBills.SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == id, ct);
        if (bill == null)
        {
            var collision = await db.FinanceBills.Where(x => x.CompanyId == company && x.BillNumber == number)
                .Select(x => new { x.CounterpartyId, Provider = EF.Property<string?>(x, "ProviderKey") }).SingleOrDefaultAsync(ct);
            var display = number;
            if (collision != null)
            {
                if (collision.Provider != ProviderKey || collision.CounterpartyId == party) throw Invalid("bill_number_conflict");
                // Company-wide uniqueness in VC is stricter than supplier numbering. Preserve the actual number on the reference.
                display = $"{number[..Math.Min(number.Length, 28)]} [{providerId:N}]";
            }
            bill = new FinanceBill(id, company, party, display, s.Issued, s.Due, s.Amount, s.Currency, s.Status,
                settlementStatus: s.Settlement, postingStatus: s.Posting, dueStatus: s.DueStatus, documentKind: s.Kind, paidAmount: s.Settled);
            db.FinanceBills.Add(bill);
        }
        else if ((bill.CounterpartyId, bill.ReceivedUtc, bill.DueUtc, bill.Amount, bill.Currency, bill.Status,
            bill.SettlementStatus, bill.PostingStatus, bill.DueStatus, bill.DocumentKind, bill.PaidAmount) !=
            (party, s.Issued, s.Due, s.Amount, s.Currency, s.Status, s.Settlement, s.Posting, s.DueStatus, s.Kind, s.Settled))
            bill.ApplySyncedSnapshot(party, s.Issued, s.Due, s.Amount, s.Currency, s.Status, s.Settlement, s.Posting, s.DueStatus, s.Kind, paidAmount: s.Settled);
        return bill;
    }

    internal static SpirisImportException Invalid(string reason) => new(reason);
    internal static Guid RequiredGuid(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) && id != Guid.Empty ? id : throw Invalid("invalid_" + key);
    internal static DateTime? ReadDate(JsonElement row, string key)
    {
        var text = OptionalText(row, key, 64);
        if (text == null) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)
            ? value.UtcDateTime : throw Invalid("invalid_" + key);
    }
    private static string RequiredNumber(JsonElement row, string key) =>
        row.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var number)
            ? number.ToString(CultureInfo.InvariantCulture) : RequiredText(row, key, 64);
    internal static string RequiredText(JsonElement row, string key, int maxLength) => OptionalText(row, key, maxLength) ?? throw Invalid("missing_" + key);
    private static string? OptionalText(JsonElement row, string key, int maxLength)
    {
        if (!row.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String) throw Invalid("invalid_" + key);
        var text = value.GetString()?.Trim();
        if (text?.Length > maxLength) throw Invalid("invalid_" + key);
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

internal enum SpirisMutation { Created, Updated, Skipped }
internal sealed class SpirisImportException(string reason) : Exception(reason);
