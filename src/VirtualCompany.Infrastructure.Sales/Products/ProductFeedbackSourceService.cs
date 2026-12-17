using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Application.Products;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Products;

public sealed class ProductFeedbackSourceService(VirtualCompanyDbContext db, ICompanyContextAccessor context,
    IProductCatalogQuery catalog, ITodayWorkspaceLensResolver lenses, TimeProvider clock) : IProductFeedbackSourceService
{
    public async Task<ProductFeedbackLinkDto?> GetAsync(Guid companyId, ProductFeedbackSourceKind kind, Guid sourceId, CancellationToken ct)
    {
        RequireMember(companyId);
        await RequireSourceAccessAsync(companyId, kind, ct);
        var source = kind switch
        {
            ProductFeedbackSourceKind.SalesNote => await SalesNotes(db, companyId).Where(x => x.Id == sourceId)
                .Select(x => new { x.FeedbackProductId }).SingleOrDefaultAsync(ct),
            ProductFeedbackSourceKind.SupportCase => await db.SupportCases.Where(x => x.CompanyId == companyId && x.Id == sourceId)
                .Select(x => new { x.FeedbackProductId }).SingleOrDefaultAsync(ct),
            _ => throw new ArgumentException(nameof(kind))
        };
        if (source is null) return null;

        var entries = await catalog.WorkspaceAsync(companyId, ct);
        var products = entries.Revisions.GroupBy(x => x.ProductId)
            .Select(group => group.OrderByDescending(row => row.IsAvailable).ThenByDescending(row => row.Revision).First())
            .Select(row => new ProductFeedbackProductDto(row.ProductId, row.ProductName))
            .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (source.FeedbackProductId is Guid linked && !products.Any(x => x.Id == linked))
            throw new UnauthorizedAccessException();
        return new(source.FeedbackProductId, products);
    }

    public async Task<bool> SetAsync(Guid companyId, ProductFeedbackSourceKind kind, Guid sourceId,
        SetProductFeedbackLinkRequest request, CancellationToken ct)
    {
        var actor = RequireMember(companyId);
        await RequireSourceAccessAsync(companyId, kind, ct);
        var note = kind == ProductFeedbackSourceKind.SalesNote
            ? await SalesNotes(db, companyId).SingleOrDefaultAsync(x => x.Id == sourceId, ct) : null;
        var supportCase = kind == ProductFeedbackSourceKind.SupportCase
            ? await db.SupportCases.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == sourceId, ct) : null;
        if (note is null && supportCase is null) return false;

        var previous = note?.FeedbackProductId ?? supportCase?.FeedbackProductId;
        var visible = VisibleProducts(db, companyId, CatalogAccess.Manage(context, companyId));
        if (previous is Guid existing && !await visible.ContainsAsync(existing, ct))
            throw new UnauthorizedAccessException();
        if (previous == request.ProductId) return true;
        if (previous != request.ExpectedProductId) throw new ProductPlanningConflictException();
        if (request.ProductId is Guid product && !await visible.ContainsAsync(product, ct))
            throw new ArgumentException(nameof(request.ProductId));

        if (note is not null) note.LinkProductFeedback(request.ProductId);
        else supportCase!.LinkProductFeedback(request.ProductId);
        db.AuditEvents.Add(new AuditEvent(Guid.NewGuid(), companyId, AuditActorTypes.Human, actor,
            "catalog.feedback.source_link_changed", note is not null ? "sales_activity" : "support_case", sourceId.ToString("D"),
            AuditEventOutcomes.Succeeded, metadata: new Dictionary<string, string?>
            {
                ["previousProductId"] = previous?.ToString("D"), ["productId"] = request.ProductId?.ToString("D")
            }, occurredUtc: clock.GetUtcNow().UtcDateTime));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ProductPlanningConflictException(); }
        return true;
    }

    public async Task<IReadOnlyList<LinkedProductFeedbackDto>> ReadLinkedAsync(Guid companyId, CancellationToken ct)
    {
        RequireMember(companyId);
        var visible = VisibleProducts(db, companyId, CatalogAccess.Manage(context, companyId));
        var sales = await SalesNotes(db, companyId).AsNoTracking()
            .Where(x => x.FeedbackProductId.HasValue && visible.Contains(x.FeedbackProductId.Value))
            .Select(x => new LinkedProductFeedbackDto(x.Id, x.FeedbackProductId!.Value, ProductFeedbackSourceKind.SalesNote,
                x.RecordedReason ?? x.Summary, x.OccurredUtc, null, x.Deal != null ? x.DealId : null,
                x.Lead != null ? x.LeadId : null)).ToListAsync(ct);
        var support = await CanReadSupportAsync(companyId, ct)
            ? await db.SupportCases.AsNoTracking().Where(x => x.CompanyId == companyId &&
                x.FeedbackProductId.HasValue && visible.Contains(x.FeedbackProductId.Value))
            .Select(x => new LinkedProductFeedbackDto(x.Id, x.FeedbackProductId!.Value, ProductFeedbackSourceKind.SupportCase,
                x.Summary == x.Subject ? "" : x.Summary, x.CreatedUtc, x.CaseNumber + " · " + x.Subject, null, null))
            .ToListAsync(ct) : [];
        return sales.Concat(support).OrderByDescending(x => x.OccurredAtUtc).ThenBy(x => x.Id)
            .Select(x => x with { OccurredAtUtc = DateTime.SpecifyKind(x.OccurredAtUtc, DateTimeKind.Utc) }).ToArray();
    }

    private static IQueryable<Guid> VisibleProducts(VirtualCompanyDbContext db, Guid companyId, bool canManage) =>
        (canManage ? db.Set<CatalogOfferingRevision>().Where(x => x.Status != "discarded") : ProductCatalogService.Published(db))
        .Where(x => x.CompanyId == companyId).Select(x => x.ProductId);

    private static IQueryable<SalesActivity> SalesNotes(VirtualCompanyDbContext db, Guid companyId) =>
        db.SalesActivities.Where(x => x.CompanyId == companyId && (x.Deal != null || x.Lead != null));

    private async Task RequireSourceAccessAsync(Guid companyId, ProductFeedbackSourceKind kind, CancellationToken ct)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentException(nameof(kind));
        if (kind == ProductFeedbackSourceKind.SupportCase && !await CanReadSupportAsync(companyId, ct))
            throw new UnauthorizedAccessException();
    }

    private async Task<bool> CanReadSupportAsync(Guid companyId, CancellationToken ct)
    {
        var scope = await lenses.ResolveAsync(companyId, TodayWorkspaceLenses.Customers, ct);
        return scope.AvailableLenses.Any(x => x.Lens == TodayWorkspaceLenses.Customers);
    }

    private Guid RequireMember(Guid companyId) => context.CompanyId == companyId &&
        context.Membership is { Status: CompanyMembershipStatus.Active } member && member.CompanyId == companyId
            ? member.UserId : throw new UnauthorizedAccessException();
}
