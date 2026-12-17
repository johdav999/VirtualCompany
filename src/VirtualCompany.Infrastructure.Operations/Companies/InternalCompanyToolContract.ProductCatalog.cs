using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Products;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class InternalCompanyToolContract
{
    private readonly IProductCatalogQuery? _productCatalog;

    private async Task<InternalToolExecutionResponse> ExecuteCatalogReadAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        if (!EnsureAction(request, ToolActionType.Read, out var failure))
            return failure;
        if (_productCatalog is null)
            return Failed("catalog_unavailable", "The product catalog could not be read.");

        var company = request.CompanyId;
        var market = ReadString(request.Payload, "market");
        var channel = ReadString(request.Payload, "channel");
        IReadOnlyList<OfferingRevisionDto> rows;
        if (ReadGuid(request.Payload, "revisionId") is Guid revision)
        {
            var exact = await _productCatalog.GetAsync(company, revision, ct, market, channel);
            rows = exact is null ? [] : [exact];
        }
        else
        {
            var query = ReadString(request.Payload, "query")?.Trim();
            var available = await _productCatalog.ListAsync(company, ct, market, channel);
            rows = available.Where(x => string.IsNullOrEmpty(query) ||
                x.ProductName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.ProductCode.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.OfferingCode.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(20).ToArray();
        }

        var evidence = rows.Select(x => new
        {
            x.ProductName, x.ProductCode, x.Description, x.Capabilities, x.Limitations,
            x.OfferingCode, x.Name, x.Summary, x.Conditions, x.Unit, x.PriceType, x.Amount, x.Currency, x.TaxBasis,
            x.Market, x.Channel, x.ValidFromUtc, x.ValidToUtc, x.RevisionId, x.Revision, x.Status, x.IsAvailable,
            recordUrl = $"/products?companyId={company:D}&revisionId={x.RevisionId:D}"
        }).ToArray();
        return InternalToolExecutionResponse.Succeeded(rows.Count == 0 ? "No approved catalog evidence matched." : "Catalog evidence retrieved.",
            new Dictionary<string, JsonNode?> { ["offerings"] = Serialize(evidence) }, Metadata(request, "product_catalog"));
    }
}
