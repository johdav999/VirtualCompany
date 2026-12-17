using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Products;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Products;

internal sealed class CatalogFileImportService(
    VirtualCompanyDbContext db, ICompanyContextAccessor context, ProductCatalogCommands commands,
    IDataProtectionProvider protection) : ICatalogFileImportService
{
    private const string FileHashPrefix = "FILE-";
    private readonly ITimeLimitedDataProtector _protector =
        protection.CreateProtector("VirtualCompany.Products.FileImportPreview.v1").ToTimeLimitedDataProtector();

    public async Task<CatalogFileImportPreview> PreviewAsync(Guid companyId, string fileName, Stream stream,
        CatalogFileImportOptions options, CancellationToken ct)
    {
        var actor = CatalogAccess.RequireOwner(context, companyId);
        var input = await ReadInputAsync(fileName, stream, options, ct);
        var plan = await PlanAsync(companyId, input.Source, trackChanges: false, ct);
        var token = plan.CanCommit && plan.ChangeCount > 0
            ? _protector.Protect(JsonSerializer.Serialize(new PreviewBinding(companyId, actor, input.Identity,
                plan.Fingerprint(), plan.ChangeCount, plan.Rows.Count(x => x.Row.Action == "unchanged"))), TimeSpan.FromMinutes(30))
            : null;
        return new(input.Source.Sheets, input.Source.Sheet, input.Source.Columns, input.Source.Mapping,
            plan.Rows.Select(x => x.Row).ToArray(), input.Source.Issues, token);
    }

    public async Task<CatalogFileImportResult> CommitAsync(Guid companyId, string fileName, Stream stream,
        CatalogFileImportOptions options, string previewToken, CancellationToken ct)
    {
        var actor = CatalogAccess.RequireOwner(context, companyId);
        var binding = ReadBinding(previewToken);
        var input = await ReadInputAsync(fileName, stream, options, ct);
        if (binding.CompanyId != companyId || binding.ActorId != actor || binding.InputIdentity != input.Identity)
            throw new InvalidOperationException("catalog_import_preview_stale");

        // The preview identifies a snapshot, and the transaction keeps concurrent edits or approvals from
        // invalidating that snapshot between the final check and creation of all its drafts.
        var importHashes = Enumerable.Range(0, binding.ChangeCount)
            .Select(i => FileHashPrefix + Hash(previewToken + "/" + i.ToString(CultureInfo.InvariantCulture))).ToArray();
        var attempt = 0;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (importHashes.Length > 0 && await FindReplayAsync(companyId, importHashes, ct) is { } replay)
                return new CatalogFileImportResult(replay.Length, binding.Unchanged, replay);

            var plan = await PlanAsync(companyId, input.Source, trackChanges: true, ct);
            if (!plan.CanCommit || binding.PlanFingerprint != plan.Fingerprint())
                throw new InvalidOperationException("catalog_import_preview_stale");

            var created = new List<Guid>(plan.ChangeCount);
            foreach (var change in plan.Rows.Where(x => x.Draft is not null))
            {
                var draft = change.Draft!;
                plan.Products.TryGetValue(draft.ProductCode, out var existingProduct);
                var product = commands.StageProduct(companyId, actor, draft, existingProduct);
                plan.Products[draft.ProductCode] = product;
                var terms = commands.StageDraft(companyId, actor, draft, product,
                    change.Offering, change.Previous, importHashes[created.Count],
                    new(options.Preset, input.FileHash, change.Row.RowNumber));
                created.Add(terms.Id);
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new CatalogFileImportResult(created.Count, binding.Unchanged, created);
        });
    }

    private async Task<Guid[]?> FindReplayAsync(Guid companyId, string[] importHashes, CancellationToken ct)
    {
        var saved = await db.Set<CatalogOfferingRevision>().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.ImportHash != null && importHashes.Contains(x.ImportHash))
            .ToDictionaryAsync(x => x.ImportHash!, x => x.Id, ct);
        return saved.Count == importHashes.Length ? importHashes.Select(hash => saved[hash]).ToArray() : null;
    }

    private PreviewBinding ReadBinding(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 4096)
            throw new ArgumentException("catalog_import_preview_required");

        try
        {
            return JsonSerializer.Deserialize<PreviewBinding>(_protector.Unprotect(token))
                ?? throw new InvalidOperationException("catalog_import_preview_stale");
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            throw new InvalidOperationException("catalog_import_preview_stale", ex);
        }
    }

    private static async Task<ImportInput> ReadInputAsync(string fileName, Stream stream,
        CatalogFileImportOptions options, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var block = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(block.AsMemory(), ct)) != 0)
        {
            if (buffer.Length + read > CatalogFileImportLimits.FileBytes)
                return new(new([], null, [], new Dictionary<string, int>(), [], [new("file_too_large")]), "", "");
            buffer.Write(block, 0, read);
        }

        var fileHash = Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
        var identity = Hash(JsonSerializer.Serialize(new
        {
            FileHash = fileHash, Extension = Path.GetExtension(fileName).ToLowerInvariant(),
            options.Preset, options.Sheet, options.NumberCulture, options.Currency, options.TaxBasis,
            Mapping = options.Mapping?.OrderBy(x => x.Key, StringComparer.Ordinal).ToArray()
        }));
        buffer.Position = 0;
        return new(CatalogFileReader.Read(buffer, fileName, options, ct), fileHash, identity);
    }

    private async Task<ImportPlan> PlanAsync(Guid companyId, CatalogFileReadResult data, bool trackChanges, CancellationToken ct)
    {
        if (data.Rows.Count == 0)
            return new(data, [], new(StringComparer.OrdinalIgnoreCase));

        var productCodes = data.Rows.Select(x => Code(x.ProductCode)).OfType<string>().Distinct().ToArray();
        var offeringCodes = data.Rows.Select(x => Code(x.OfferingCode)).OfType<string>().Distinct().ToArray();
        var products = await db.Set<CatalogProduct>().AsNoTracking()
            .Where(x => x.CompanyId == companyId && productCodes.Contains(x.Code))
            .ToDictionaryAsync(x => x.Code, StringComparer.OrdinalIgnoreCase, ct);
        var offerings = await db.Set<CatalogOffering>().AsNoTracking()
            .Where(x => x.CompanyId == companyId && offeringCodes.Contains(x.Code))
            .ToDictionaryAsync(x => x.Code, StringComparer.OrdinalIgnoreCase, ct);
        var offeringIds = offerings.Values.Select(x => x.Id).ToArray();
        var revisions = db.Set<CatalogOfferingRevision>().Where(x => x.CompanyId == companyId);
        var latestQuery = from terms in revisions
                          join facts in db.Set<CatalogProductRevision>().AsNoTracking() on terms.ProductRevisionId equals facts.Id
                          where facts.CompanyId == companyId && offeringIds.Contains(terms.OfferingId)
                              && !revisions.Any(other => other.OfferingId == terms.OfferingId && other.Revision > terms.Revision)
                          select new CatalogRevision(terms, facts);
        var latest = await (trackChanges ? latestQuery.AsTracking() : latestQuery.AsNoTracking())
            .ToDictionaryAsync(x => x.Terms.OfferingId, ct);
        var duplicates = data.Rows.Select(x => Code(x.OfferingCode)).OfType<string>()
            .GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var rows = new List<PlannedRow>(data.Rows.Count);
        foreach (var row in data.Rows)
        {
            var productCode = Code(row.ProductCode);
            var offeringCode = Code(row.OfferingCode);
            CatalogProduct? product = productCode is null ? null : products.GetValueOrDefault(productCode);
            CatalogOffering? offer = offeringCode is null ? null : offerings.GetValueOrDefault(offeringCode);
            CatalogRevision? previous = offer is null ? null : latest.GetValueOrDefault(offer.Id);
            rows.Add(PlanRow(row, productCode, offeringCode, product, offer, previous,
                offeringCode is not null && duplicates.Contains(offeringCode)));
        }

        return new(data, rows, products);
    }

    private static PlannedRow PlanRow(CatalogFileRow source, string? productCode, string? offeringCode,
        CatalogProduct? product, CatalogOffering? offering, CatalogRevision? previous, bool duplicate)
    {
        PlannedRow Result(string action, IReadOnlyList<CatalogFileImportIssue> issues, SaveCatalogDraftRequest? shape = null) =>
            new(new(source.RowNumber, productCode, offeringCode, shape?.Name ?? source.Name, shape?.ProductType ?? source.ProductType,
                    shape?.PriceType ?? source.PriceType, shape?.Amount ?? source.Amount, shape?.Currency ?? source.Currency,
                    shape?.TaxBasis ?? source.TaxBasis, action, issues, previous?.Terms.Id, shape?.Description ?? source.Description,
                    shape?.Unit ?? source.Unit, shape?.ProductName ?? source.ProductName ?? source.Name),
                action is "new" or "update" ? shape : null, offering, previous?.Terms);

        var issues = source.Issues.ToList();
        if (duplicate && !issues.Any(x => x.Code == "duplicate_code")) issues.Add(new("duplicate_code", "offeringCode"));
        if (productCode is null && !issues.Any(x => x.Field == "productCode")) issues.Add(new("required", "productCode"));
        if (offeringCode is null && !issues.Any(x => x.Field == "offeringCode")) issues.Add(new("required", "offeringCode"));
        if (issues.Count > 0) return Result("blocked", issues);
        if (offering is not null && (previous is null || offering.ProductId != product?.Id))
            return Result("blocked", [new("catalog_conflict", "offeringCode")]);

        var existing = previous?.AsDraft(productCode!, offeringCode!);
        var draft = BuildDraft(source, productCode!, offeringCode!, existing);
        if (draft.PriceType == "fixed")
        {
            if (draft.Currency is null) issues.Add(new("missing_price_settings", "currency"));
            if (draft.TaxBasis is null) issues.Add(new("missing_price_settings", "taxBasis"));
            if (issues.Count > 0) return Result("blocked", issues, draft);
        }
        try
        {
            draft = ProductCatalogCommands.NormalizeDraft(draft);
        }
        catch (ArgumentException ex)
        {
            return Result("blocked", [ex.Message == "catalog_price" ? new("invalid_price", "amount") : new("invalid_value")], draft);
        }

        if (previous?.Terms.Status is "retired" or "superseded")
            return Result("blocked", [new("retired_offering", "offeringCode")], draft);
        if (existing == draft)
            return Result("unchanged", [], draft);
        if (previous?.Terms.Status == "review")
            return Result("blocked", [new("pending_review", "offeringCode")], draft);
        if (previous?.Terms.Status == "draft")
            return previous.Terms.ImportHash?.StartsWith(FileHashPrefix, StringComparison.Ordinal) == true
                ? Result("update", [new("replaces_draft")], draft)
                : Result("blocked", [new("existing_draft", "offeringCode")], draft);
        return Result(previous is null ? "new" : "update", [], draft);
    }

    private static SaveCatalogDraftRequest BuildDraft(CatalogFileRow source, string productCode, string offeringCode,
        SaveCatalogDraftRequest? previous)
    {
        var sv = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        var notSupplied = sv ? "Ingen uppgift" : "Unspecified";
        var productType = source.ProductType ?? previous?.ProductType ?? "product";
        var productName = source.ProductName ?? source.Name ?? previous?.ProductName ?? "";
        var offeringName = source.ProductName is null && previous is not null && previous.Name != previous.ProductName
            ? previous.Name
            : source.Name ?? previous?.Name ?? productName;
        var priceType = source.PriceType ?? previous?.PriceType ?? "quote";
        var amount = source.PriceType is null ? previous?.Amount : source.Amount;
        var currency = priceType == "fixed" ? source.Currency ?? previous?.Currency : null;
        var taxBasis = priceType == "fixed" ? source.TaxBasis ?? previous?.TaxBasis : null;
        var unit = source.Unit ?? previous?.Unit ?? (productType == "service"
            ? sv ? "tjänst" : "service"
            : sv ? "st" : "item");

        return new(productCode, productName, productType, source.Description ?? previous?.Description ?? notSupplied,
            previous?.Capabilities ?? notSupplied, previous?.Limitations ?? notSupplied,
            source.ArtworkUrl ?? previous?.ArtworkUrl, offeringCode, offeringName,
            previous?.Summary ?? source.Description ?? offeringName, previous?.Conditions ?? notSupplied, unit,
            priceType, amount, currency, taxBasis, previous?.Market, previous?.Channel, previous?.ValidFromUtc,
            previous?.ValidToUtc, previous?.PreviousRevisionId);
    }

    private static string? Code(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed record CatalogRevision(CatalogOfferingRevision Terms, CatalogProductRevision Facts)
    {
        internal SaveCatalogDraftRequest AsDraft(string productCode, string offeringCode) =>
            new(productCode, Facts.Name, Facts.ProductType, Facts.Description, Facts.Capabilities, Facts.Limitations,
                Facts.ArtworkUrl, offeringCode, Terms.Name, Terms.Summary, Terms.Conditions, Terms.Unit, Terms.PriceType,
                Terms.Amount, Terms.Currency, Terms.TaxBasis, Terms.Market, Terms.Channel, Terms.ValidFromUtc,
                Terms.ValidToUtc, Terms.Id);
    }

    private sealed record ImportInput(CatalogFileReadResult Source, string FileHash, string Identity);
    private sealed record PreviewBinding(Guid CompanyId, Guid ActorId, string InputIdentity, string PlanFingerprint,
        int ChangeCount, int Unchanged);
    private sealed record PlannedRow(CatalogFileImportRow Row, SaveCatalogDraftRequest? Draft,
        CatalogOffering? Offering, CatalogOfferingRevision? Previous);
    private sealed record ImportPlan(CatalogFileReadResult Source, IReadOnlyList<PlannedRow> Rows,
        Dictionary<string, CatalogProduct> Products)
    {
        internal int ChangeCount => Rows.Count(x => x.Draft is not null);
        internal bool CanCommit => Source.Issues.Count == 0 && Rows.Count > 0 && Rows.All(x => x.Row.Action != "blocked");
        internal string Fingerprint() => Hash(JsonSerializer.Serialize(
            Rows.Select(x => new { x.Row, x.Draft, PriorStatus = x.Previous?.Status })));
    }
}
