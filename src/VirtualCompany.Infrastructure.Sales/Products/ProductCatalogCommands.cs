using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Products;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Products;

internal sealed class ProductCatalogCommands(VirtualCompanyDbContext db, ICompanyContextAccessor context,
    IProductCatalogQuery query, IApprovalRequestService approvals) : IProductCatalogCommands
{
    private static string Required(string? value, int max = 4000) =>
        Optional(value, max) ?? throw new ArgumentException("catalog_required");

    private static string? Optional(string? value, int max = 80) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Length <= max ? value.Trim() : throw new ArgumentException("catalog_length");

    private static DateTime? Utc(DateTime? date) => date.HasValue
        ? date.Value.Kind == DateTimeKind.Local ? date.Value.ToUniversalTime() : DateTime.SpecifyKind(date.Value, DateTimeKind.Utc)
        : null;

    internal static SaveCatalogDraftRequest NormalizeDraft(SaveCatalogDraftRequest request)
    {
        var productCode = Required(request.ProductCode, 64).ToUpperInvariant();
        var offeringCode = Required(request.OfferingCode, 64).ToUpperInvariant();
        var artwork = Optional(request.ArtworkUrl, 2048);
        var currency = Optional(request.Currency, 3)?.ToUpperInvariant();
        var tax = Optional(request.TaxBasis);
        var start = Utc(request.ValidFromUtc);
        var end = Utc(request.ValidToUtc);
        if (request.ProductType is not ("product" or "service") || start >= end ||
            artwork != null && (!Uri.TryCreate(artwork, UriKind.Absolute, out var url) || url.Scheme != "https" || url.UserInfo.Length != 0))
            throw new ArgumentException("catalog_invalid");

        if (request.PriceType == "fixed")
        {
            if (request.Amount is not (> 0 and < 100000000000000m) || decimal.Round(request.Amount.Value, 4) != request.Amount.Value ||
                currency is not { Length: 3 } || !currency.All(char.IsAsciiLetter) || tax is not ("inclusive" or "exclusive"))
                throw new ArgumentException("catalog_price");
        }
        else if (request.PriceType is not ("free" or "quote") || request.Amount != null || currency != null || tax != null)
            throw new ArgumentException("catalog_price");

        return request with
        {
            ProductCode = productCode, OfferingCode = offeringCode, ArtworkUrl = artwork,
            Currency = currency, TaxBasis = tax, ValidFromUtc = start, ValidToUtc = end,
            ProductName = Required(request.ProductName, 200), Description = Required(request.Description),
            Capabilities = Required(request.Capabilities), Limitations = Required(request.Limitations),
            Name = Required(request.Name, 200), Summary = Required(request.Summary),
            Conditions = Required(request.Conditions), Unit = Required(request.Unit, 80),
            Market = Optional(request.Market), Channel = Optional(request.Channel)
        };
    }

    public async Task<OfferingRevisionDto> DraftAsync(Guid companyId, SaveCatalogDraftRequest request, CancellationToken ct)
    {
        var actor = CatalogAccess.RequireOwner(context, companyId);
        var normalized = NormalizeDraft(request);
        var productCode = normalized.ProductCode;
        var revisions = db.Set<CatalogOfferingRevision>().Where(x => x.CompanyId == companyId);
        string? importHash = null;
        if (request.SourceDocumentId is Guid document)
        {
            var source = (await query.ImportsAsync(companyId, ct)).SingleOrDefault(x => x.DocumentId == document && x.ProductCode == productCode)
                ?? throw new ArgumentException("catalog_source");
            importHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                document, productCode, source.Title, source.Preview, Draft = request with { PreviousRevisionId = null }
            })));
            var prior = await revisions.SingleOrDefaultAsync(x => x.ImportHash == importHash, ct);
            if (prior != null) return await ProductCatalogService.ReadAsync(db, companyId, prior.Id, ct);
        }

        var existingProduct = await db.Set<CatalogProduct>().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Code == productCode, ct);
        var product = StageProduct(companyId, actor, normalized, existingProduct);
        var offering = await db.Set<CatalogOffering>().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Code == normalized.OfferingCode, ct);
        var latest = offering is null ? null : await revisions.Where(x => x.OfferingId == offering.Id)
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        var terms = StageDraft(companyId, actor, normalized, product, offering, latest, importHash);
        await db.SaveChangesAsync(ct);
        return await ProductCatalogService.ReadAsync(db, companyId, terms.Id, ct);
    }

    internal CatalogProduct StageProduct(Guid companyId, Guid actor, SaveCatalogDraftRequest request, CatalogProduct? product)
    {
        if (product is null)
        {
            product = new() { Id = Guid.NewGuid(), CompanyId = companyId, Code = request.ProductCode, OwnerId = actor, SourceDocumentId = request.SourceDocumentId };
            db.Add(product);
        }
        else if (request.SourceDocumentId.HasValue && product.SourceDocumentId != request.SourceDocumentId)
            throw new InvalidOperationException("catalog_conflict");

        return product;
    }

    internal CatalogOfferingRevision StageDraft(Guid companyId, Guid actor, SaveCatalogDraftRequest request,
        CatalogProduct product, CatalogOffering? offering, CatalogOfferingRevision? latest, string? importHash,
        CatalogFileDraftOrigin? fileOrigin = null)
    {
        if (offering is not null && offering.ProductId != product.Id ||
            latest?.Id != request.PreviousRevisionId || latest?.Status == "review")
            throw new InvalidOperationException("catalog_stale");
        if (offering is null)
        {
            offering = new() { Id = Guid.NewGuid(), CompanyId = companyId, ProductId = product.Id, Code = request.OfferingCode };
            db.Add(offering);
        }

        if (latest?.Status == "draft") latest.Close(false);
        var facts = new CatalogProductRevision
        {
            Id = Guid.NewGuid(), CompanyId = companyId, ProductId = product.Id, ProductType = request.ProductType,
            Name = request.ProductName, Description = request.Description,
            Capabilities = request.Capabilities, Limitations = request.Limitations, ArtworkUrl = request.ArtworkUrl
        };
        var terms = new CatalogOfferingRevision
        {
            Id = Guid.NewGuid(), CompanyId = companyId, ProductId = product.Id, ProductRevisionId = facts.Id,
            OfferingId = offering.Id, Revision = (latest?.Revision ?? 0) + 1, Name = request.Name,
            Summary = request.Summary, Conditions = request.Conditions, Unit = request.Unit,
            PriceType = request.PriceType, Amount = request.Amount, Currency = request.Currency, TaxBasis = request.TaxBasis,
            Market = request.Market, Channel = request.Channel, ValidFromUtc = request.ValidFromUtc, ValidToUtc = request.ValidToUtc,
            CreatedBy = actor, CreatedUtc = DateTime.UtcNow, ImportHash = importHash
        };
        db.Add(facts);
        db.Add(terms);
        var metadata = new Dictionary<string, string?>
        {
            ["offeringId"] = offering.Id.ToString("D"),
            ["previousRevisionId"] = latest?.Id.ToString("D"),
            ["sourceDocumentId"] = request.SourceDocumentId?.ToString("D")
        };
        if (fileOrigin is not null)
        {
            metadata["sourcePreset"] = fileOrigin.Preset;
            metadata["sourceFileHash"] = fileOrigin.FileHash;
            metadata["sourceRow"] = fileOrigin.RowNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        db.AuditEvents.Add(new AuditEvent(Guid.NewGuid(), companyId, AuditActorTypes.Human, actor,
            "catalog.offering.draft_saved", "catalog_offering_revision", terms.Id.ToString("D"),
            AuditEventOutcomes.Succeeded, metadata: metadata));
        return terms;
    }

    public async Task<CatalogReviewDto> SubmitAsync(Guid companyId, Guid revisionId, CancellationToken ct)
    {
        var actor = CatalogAccess.RequireOwner(context, companyId);
        var result = await approvals.CreateAsync(companyId, new("catalog_offering_revision", revisionId, "user", actor,
            CatalogApprovalHandler.Purpose, new() { ["revisionId"] = revisionId.ToString("D") }, "manager"), ct);
        return new(result.Id);
    }

    public async Task RetireAsync(Guid companyId, Guid revisionId, CancellationToken ct)
    {
        var actor = CatalogAccess.RequireOwner(context, companyId);
        var revision = await db.Set<CatalogOfferingRevision>().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == revisionId, ct)
            ?? throw new InvalidOperationException("catalog_stale");
        if (revision.Status == "retired") return;
        revision.Close(true);
        db.AuditEvents.Add(new AuditEvent(Guid.NewGuid(), companyId, AuditActorTypes.Human, actor,
            "catalog.offering.retired", "catalog_offering_revision", revision.Id.ToString("D"),
            AuditEventOutcomes.Succeeded, metadata: new Dictionary<string, string?>
            {
                ["offeringId"] = revision.OfferingId.ToString("D"),
                ["status"] = revision.Status
            }));
        await db.SaveChangesAsync(ct);
    }
}

internal sealed record CatalogFileDraftOrigin(string Preset, string FileHash, int RowNumber);
