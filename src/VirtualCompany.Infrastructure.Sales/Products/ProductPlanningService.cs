using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Products;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Products;

public sealed class ProductPlanningService(VirtualCompanyDbContext db, ICompanyContextAccessor context,
    TimeProvider clock, IProductFeedbackSourceService sources) : IProductPlanningService
{
    public async Task<ProductPlanningDto> GetAsync(Guid companyId, CancellationToken ct)
    {
        if (companyId == Guid.Empty || context.CompanyId != companyId || context.Membership?.CompanyId != companyId ||
            context.Membership.Status != CompanyMembershipStatus.Active)
        {
            throw new UnauthorizedAccessException();
        }

        var canManage = CatalogAccess.Manage(context, companyId);
        var feedback = db.Set<ProductFeedback>().AsNoTracking().Where(x => x.CompanyId == companyId);
        var items = db.Set<ProductRoadmapItem>().AsNoTracking().Where(x => x.CompanyId == companyId);

        if (!canManage)
        {
            var publishedProducts = ProductCatalogService.Published(db).Where(x => x.CompanyId == companyId).Select(x => x.ProductId);
            feedback = feedback.Where(x => publishedProducts.Contains(x.ProductId));
            items = items.Where(x => publishedProducts.Contains(x.ProductId));
        }

        var feedbackRows = await feedback.OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id).ToListAsync(ct);
        var itemRows = await items.OrderBy(x => x.IsCompleted).ThenBy(x => x.Horizon)
            .ThenByDescending(x => x.UpdatedAtUtc).ThenBy(x => x.Id)
            .Select(x => new { Item = x, OwnerName = x.Owner.User!.DisplayName }).ToListAsync(ct);
        var ownersInUse = items.Select(x => x.OwnerId);
        var owners = await db.CompanyMemberships.AsNoTracking().Where(x => x.CompanyId == companyId && x.UserId.HasValue &&
                (x.Status == CompanyMembershipStatus.Active || ownersInUse.Contains(x.Id)))
            .OrderBy(x => x.User!.DisplayName).ThenBy(x => x.Id)
            .Select(x => new ProductPlanningOwnerDto(x.Id, x.User!.DisplayName) { IsActive = x.Status == CompanyMembershipStatus.Active })
            .ToListAsync(ct);

        return new ProductPlanningDto(canManage, feedbackRows.Select(Map).ToList(),
            itemRows.Select(x => Map(x.Item, x.OwnerName)).ToList(), owners)
        {
            LinkedFeedback = await sources.ReadLinkedAsync(companyId, ct)
        };
    }

    public async Task<ProductFeedbackDto> AddFeedbackAsync(Guid companyId, AddProductFeedbackRequest request, CancellationToken ct)
    {
        var actor = CatalogAccess.RequireOwner(context, companyId);
        var summary = Required(request.Summary, ProductPlanningLimits.FeedbackLength);
        await RequireProductAsync(companyId, request.ProductId, ct);

        var feedback = new ProductFeedback
        {
            Id = Guid.NewGuid(), CompanyId = companyId, ProductId = request.ProductId,
            Summary = summary, CreatedAtUtc = clock.GetUtcNow().UtcDateTime
        };
        db.Add(feedback);
        AddAudit(companyId, actor, "catalog.feedback.created", "product_feedback", feedback.Id, feedback.ProductId);
        await db.SaveChangesAsync(ct);
        return Map(feedback);
    }

    public async Task<bool> RemoveFeedbackAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var actor = CatalogAccess.RequireOwner(context, companyId);
        var feedback = await db.Set<ProductFeedback>().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct);
        if (feedback is null) return false;

        db.Remove(feedback);
        AddAudit(companyId, actor, "catalog.feedback.removed", "product_feedback", feedback.Id, feedback.ProductId);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        return true;
    }

    public async Task<ProductRoadmapItemDto?> SaveItemAsync(Guid companyId, SaveProductRoadmapItemRequest request, CancellationToken ct)
    {
        var actor = CatalogAccess.RequireOwner(context, companyId);
        var item = request.Id is Guid id
            ? await db.Set<ProductRoadmapItem>().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct)
            : null;
        if (item is null && request.Id.HasValue) return null;
        if (item is not null && request.ExpectedUpdatedAtUtc != item.UpdatedAtUtc) throw new ProductPlanningConflictException();

        var title = Required(request.Title, ProductPlanningLimits.TitleLength);
        var action = Required(request.NextAction, ProductPlanningLimits.NextActionLength);
        var trackerUrl = TrackerUrl(request.TrackerUrl);
        if (!Enum.IsDefined(request.Horizon)) throw new ArgumentException();
        await RequireProductAsync(companyId, request.ProductId, ct);

        var owner = await db.CompanyMemberships.AsNoTracking().Where(x => x.CompanyId == companyId &&
                x.Id == request.OwnerId && x.UserId.HasValue)
            .Select(x => new { x.Status, Name = x.User!.DisplayName }).SingleOrDefaultAsync(ct);
        if (owner is null || owner.Status != CompanyMembershipStatus.Active && item?.OwnerId != request.OwnerId)
        {
            throw new ArgumentException();
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var auditAction = item is null ? "catalog.roadmap.created" : "catalog.roadmap.updated";
        if (item is null)
        {
            item = new ProductRoadmapItem { Id = Guid.NewGuid(), CompanyId = companyId };
            db.Add(item);
        }
        item.ProductId = request.ProductId;
        item.Title = title;
        item.NextAction = action;
        item.OwnerId = request.OwnerId;
        item.Horizon = (RoadmapHorizon)request.Horizon;
        item.IsCompleted = request.IsCompleted;
        item.TrackerUrl = trackerUrl;
        item.UpdatedAtUtc = item.UpdatedAtUtc >= now ? item.UpdatedAtUtc.AddTicks(1) : now;

        AddAudit(companyId, actor, auditAction, "product_roadmap_item", item.Id, item.ProductId, item);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ProductPlanningConflictException();
        }
        return Map(item, owner.Name);
    }

    private async Task RequireProductAsync(Guid companyId, Guid productId, CancellationToken ct)
    {
        if (!await db.Set<CatalogProduct>().AnyAsync(x => x.CompanyId == companyId && x.Id == productId, ct))
        {
            throw new ArgumentException();
        }
    }

    private void AddAudit(Guid companyId, Guid actor, string action, string target, Guid id, Guid productId,
        ProductRoadmapItem? item = null)
    {
        var metadata = new Dictionary<string, string?> { ["productId"] = productId.ToString("D") };
        if (item is not null)
        {
            metadata["ownerId"] = item.OwnerId.ToString("D");
            metadata["horizon"] = item.Horizon.ToString();
            metadata["isCompleted"] = item.IsCompleted ? "true" : "false";
            metadata["hasTrackerLink"] = item.TrackerUrl is null ? "false" : "true";
        }
        db.AuditEvents.Add(new AuditEvent(Guid.NewGuid(), companyId, AuditActorTypes.Human, actor, action, target,
            id.ToString("D"), AuditEventOutcomes.Succeeded, metadata: metadata, occurredUtc: clock.GetUtcNow().UtcDateTime));
    }

    private static string Required(string? text, int limit)
    {
        var value = text?.Trim();
        return value is { Length: > 0 } && value.Length <= limit ? value : throw new ArgumentException();
    }

    private static string? TrackerUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim();
        if (value.Length > ProductPlanningLimits.TrackerUrlLength || !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
            uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ArgumentException();
        }
        return value;
    }

    private static ProductFeedbackDto Map(ProductFeedback row) =>
        new(row.Id, row.ProductId, row.Summary, DateTime.SpecifyKind(row.CreatedAtUtc, DateTimeKind.Utc));

    private static ProductRoadmapItemDto Map(ProductRoadmapItem row, string ownerName) =>
        new(row.Id, row.ProductId, row.Title, row.NextAction, row.OwnerId, ownerName, (ProductRoadmapHorizon)row.Horizon,
            row.IsCompleted, row.TrackerUrl, DateTime.SpecifyKind(row.UpdatedAtUtc, DateTimeKind.Utc));
}
