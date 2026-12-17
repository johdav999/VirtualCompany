using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Products;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Products;

internal sealed class CatalogApprovalHandler(VirtualCompanyDbContext db, ICompanyContextAccessor context) : IApprovalTargetHandler
{
    internal const string Purpose = "catalog_publication";

    public Task<bool> ExistsAsync(Guid companyId, Guid targetEntityId, CancellationToken ct) =>
        db.Set<CatalogOfferingRevision>().AnyAsync(x => x.CompanyId == companyId && x.Id == targetEntityId, ct);

    public async Task ValidateCreationAsync(Guid companyId, CreateApprovalRequestCommand command, Guid actorUserId, CancellationToken ct)
    {
        if (CatalogAccess.RequireOwner(context, companyId) != actorUserId || command.RequestedByActorType != "user" ||
            command.RequestedByActorId != actorUserId || command.ApprovalType != Purpose || command.RequiredRole != "manager" ||
            command.RequiredUserId != null || command.Steps is { Count: > 0 } || command.ThresholdContext is not { Count: 1 } ||
            command.ThresholdContext.GetValueOrDefault("revisionId")?.ToString() != command.TargetEntityId.ToString("D") ||
            !await db.Set<CatalogOfferingRevision>().AnyAsync(x => x.CompanyId == companyId &&
                x.Id == command.TargetEntityId && x.Status == "draft", ct))
            throw new InvalidOperationException("catalog_stale");
    }

    private Task<CatalogOfferingRevision> Row(ApprovalRequest approval, CancellationToken ct) =>
        db.Set<CatalogOfferingRevision>().SingleAsync(x => x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId, ct);

    public async Task BindCreatedAsync(ApprovalRequest approval, CancellationToken ct) =>
        (await Row(approval, ct)).Submit(approval.Id);

    private Task<OfferingRevisionDto> Read(ApprovalRequest approval, CancellationToken ct) =>
        ProductCatalogService.ReadAsync(db, approval.CompanyId, approval.TargetEntityId, ct);

    public async Task<object?> GetReviewMaterialAsync(ApprovalRequest approval, CancellationToken ct)
    {
        // The coordinator binds before SaveChanges. Exclude lifecycle and clock-derived fields.
        var revision = await Read(approval, ct);
        return revision with { Status = "", ApprovalId = null, IsAvailable = false };
    }

    public async Task<ApprovalTargetReviewDetails> GetReviewDetailsAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var row = await Read(approval, ct);
        var previousId = await db.Set<CatalogOfferingRevision>().AsNoTracking()
            .Where(x => x.CompanyId == approval.CompanyId && x.OfferingId == row.OfferingId &&
                x.Revision < row.Revision && (x.Status == "approved" || x.Status == "superseded" || x.Status == "retired"))
            .OrderByDescending(x => x.Revision).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        var previous = previousId is Guid id
            ? await ProductCatalogService.ReadAsync(db, approval.CompanyId, id, ct) : null;
        var culture = CultureInfo.CurrentUICulture;
        var sv = culture.TwoLetterISOLanguageName == "sv";
        string Text(string en, string swedish) => sv ? swedish : en;
        string Price(OfferingRevisionDto item) => item.PriceType switch
        {
            "free" => Text("Free", "Gratis"),
            "quote" => Text("Quote required", "Offert krävs"),
            _ => $"{item.Amount?.ToString("0.00##", culture)} {item.Currency} per {item.Unit}, " +
                (item.TaxBasis == "inclusive" ? Text("including tax", "inkl. moms") : Text("excluding tax", "exkl. moms"))
        };
        string Offering(OfferingRevisionDto item) => $"{item.Name} · Version {item.Revision}";
        string Market(OfferingRevisionDto item) => $"{item.Market ?? Text("All markets", "Alla marknader")} · " +
            (item.Channel ?? Text("All channels", "Alla kanaler"));
        string Validity(OfferingRevisionDto item) => item.ValidFromUtc is null && item.ValidToUtc is null
            ? Text("No date limits", "Ingen tidsgräns")
            : $"{item.ValidFromUtc?.ToString("u") ?? Text("No start date", "Inget startdatum")} – " +
                (item.ValidToUtc?.ToString("u") ?? Text("No end date", "Inget slutdatum"));

        ApprovalComparisonDto Field(string key, string en, string swedish, Func<OfferingRevisionDto, string?> read) =>
            new(Text(en, swedish), previous is null ? null : read(previous), read(row), key);
        return new([
            Field("offering", "Version", "Version", Offering),
            Field("price", "Price", "Pris", Price),
            Field("product", "Product", "Produkt", x => $"{x.ProductName} · {x.ProductCode}"),
            Field("type", "Type", "Typ", x => x.ProductType == "service" ? Text("Service", "Tjänst") : Text("Product", "Produkt")),
            Field("description", "Description", "Beskrivning", x => x.Description),
            Field("capabilities", "Capabilities", "Funktioner", x => x.Capabilities),
            Field("limitations", "Limitations", "Begränsningar", x => x.Limitations),
            Field("artwork", "Image URL", "Bildlänk", x => x.ArtworkUrl),
            Field("summary", "Offering summary", "Sammanfattning av erbjudandet", x => x.Summary),
            Field("conditions", "Conditions", "Villkor", x => x.Conditions),
            Field("market", "Market and channel", "Marknad och kanal", Market),
            Field("validity", "Validity (UTC)", "Giltighet (UTC)", Validity)
        ], [new(row.Name, $"/products?companyId={approval.CompanyId:D}&revisionId={row.RevisionId:D}")], null);
    }

    public async Task<ApprovalTargetStateTransition?> ApplyDecisionAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var revision = await Row(approval, ct);
        var publish = approval.Status == ApprovalRequestStatus.Approved;
        if (publish)
        {
            if (revision.ValidToUtc <= DateTime.UtcNow) throw new InvalidOperationException("catalog_stale");
            var previous = await db.Set<CatalogOfferingRevision>().SingleOrDefaultAsync(x =>
                x.CompanyId == approval.CompanyId && x.OfferingId == revision.OfferingId && x.Status == "approved", ct);
            previous?.Close(false);
        }
        revision.Decide(approval.Id, publish);
        return new("catalog_offering_revision", revision.Id.ToString("N"), "review", revision.Status, "catalog_offering_revisions");
    }
}
