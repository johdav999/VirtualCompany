using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

internal static class SupplierCreditIntake
{
    public static bool IsCredit(DetectedBill bill) => bill.Fields.Any(x => x.FieldName == "documentKind" && string.Equals(x.NormalizedValue, "CREDIT NOTE", StringComparison.OrdinalIgnoreCase));

    public static async Task<Guid?> OriginalAsync(VirtualCompanyDbContext db, DetectedBill bill, CancellationToken ct)
    {
        if (!IsCredit(bill)) return null;
        var number = bill.Fields.SingleOrDefault(x => x.FieldName == "originalInvoiceNumber")?.NormalizedValue;
        var original = await db.FinanceBills.IgnoreQueryFilters().AsNoTracking().Include(x => x.Counterparty)
            .SingleOrDefaultAsync(x => x.CompanyId == bill.CompanyId && x.BillNumber == number, ct);
        if (original is null || original.DocumentKind != FinanceDocumentKinds.SupplierInvoice || original.Status != "approved" ||
            original.Currency != bill.Currency || original.Counterparty.Name != bill.SupplierName ||
            bill.TotalAmount is not < 0 || -bill.TotalAmount > original.Amount)
            throw new InvalidOperationException("Credit review requires a matching approved original supplier invoice and coherent signed amounts.");
        return original.Id;
    }

    public static async Task<Guid?> OriginalAsync(VirtualCompanyDbContext db, FinanceBill bill, CancellationToken ct)
    {
        if (bill.DocumentKind != FinanceDocumentKinds.SupplierCreditNote || bill.SourceDetectedBillId is null) return null;
        var detected = await db.DetectedBills.IgnoreQueryFilters().AsNoTracking().Include(x => x.Fields)
            .SingleAsync(x => x.CompanyId == bill.CompanyId && x.Id == bill.SourceDetectedBillId, ct);
        return await OriginalAsync(db, detected, ct);
    }
}
