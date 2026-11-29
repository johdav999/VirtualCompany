using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

internal static class UnitedKingdomVatDocumentGuard
{
    public static async Task<string?> ValidateAsync(VirtualCompanyDbContext db, Guid companyId, Guid sourceId,
        DateOnly postingDate, decimal net, decimal tax, decimal gross, CancellationToken ct)
    {
        var issued = await db.IssuedStatutoryDocuments.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.SourceRecordId == sourceId, ct);
        if (issued?.PolicyPackKey != UnitedKingdomDomesticVatPolicyPack.PackKey)
            return "Register an immutable UK VAT document before posting.";
        try
        {
            using var json = JsonDocument.Parse(issued.SnapshotJson);
            if (!json.RootElement.TryGetProperty("document", out var document))
                return "This posting route requires the registered document snapshot. Native issued drafts are posted through their approved issue workflow.";
            var input = document.Deserialize<StatutoryDocumentInput>();
            if (input is null || input.Currency != "GBP" || input.IssueDate != postingDate || input.AccountingDate != postingDate ||
                input.NetTotal != net || input.VatTotal != tax || input.GrossTotal != gross)
                return "Posting date, currency and VAT totals must match the immutable invoice. Register a credit note to correct an issued document.";
        }
        catch (JsonException) { return "The immutable UK VAT document snapshot is invalid."; }
        return null;
    }
}
