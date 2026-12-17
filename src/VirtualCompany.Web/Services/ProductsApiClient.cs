using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.WebUtilities;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Web.Services;

public sealed class ProductsApiClient(ICompanyApiTransport transport, bool offline)
{
    public Task<CatalogDto> GetCatalogAsync(Guid companyId, CancellationToken ct) =>
        ReadAsync<CatalogDto>(companyId, "", ct);

    public Task<ProductPlanningDto> GetPlanningAsync(Guid companyId, CancellationToken ct) =>
        ReadAsync<ProductPlanningDto>(companyId, "/planning", ct);

    public Task<ProductFeedbackLinkDto> GetFeedbackLinkAsync(Guid companyId, ProductFeedbackSourceKind kind, Guid sourceId, CancellationToken ct) =>
        ReadAsync<ProductFeedbackLinkDto>(companyId, $"/planning/feedback-sources/{kind}/{sourceId:D}", ct);

    public async Task SetFeedbackLinkAsync(Guid companyId, ProductFeedbackSourceKind kind, Guid sourceId,
        SetProductFeedbackLinkRequest request, CancellationToken ct)
    {
        using var response = await SendAsync(companyId, HttpMethod.Put, $"/planning/feedback-sources/{kind}/{sourceId:D}",
            JsonContent.Create(request), ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<ProductFeedbackDto> AddFeedbackAsync(Guid companyId, AddProductFeedbackRequest request, CancellationToken ct)
    {
        using var response = await SendAsync(companyId, HttpMethod.Post, "/planning/feedback", JsonContent.Create(request), ct);
        return await ReadBodyAsync<ProductFeedbackDto>(response, ct);
    }

    public async Task RemoveFeedbackAsync(Guid companyId, Guid feedbackId, CancellationToken ct)
    {
        using var response = await SendAsync(companyId, HttpMethod.Delete, $"/planning/feedback/{feedbackId:D}", null, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<ProductRoadmapItemDto> SaveRoadmapItemAsync(Guid companyId, SaveProductRoadmapItemRequest request, CancellationToken ct)
    {
        using var response = await SendAsync(companyId, HttpMethod.Post, "/planning/items", JsonContent.Create(request), ct);
        return await ReadBodyAsync<ProductRoadmapItemDto>(response, ct);
    }

    public Task<IReadOnlyList<OfferingRevisionDto>> ListAsync(Guid companyId, CancellationToken ct,
        string? market = null, string? channel = null) =>
        ReadAsync<IReadOnlyList<OfferingRevisionDto>>(companyId,
            QueryHelpers.AddQueryString("/offerings", new Dictionary<string, string?> { ["market"] = market, ["channel"] = channel }), ct);

    public async Task<OfferingRevisionDto?> GetAsync(Guid companyId, Guid revisionId, CancellationToken ct)
    {
        using var response = await SendAsync(companyId, HttpMethod.Get, $"/offerings/{revisionId:D}", null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        return await ReadBodyAsync<OfferingRevisionDto>(response, ct);
    }

    public Task<IReadOnlyList<CatalogImportDto>> GetImportsAsync(Guid companyId, CancellationToken ct) =>
        ReadAsync<IReadOnlyList<CatalogImportDto>>(companyId, "/imports", ct);

    public Task<CatalogFileImportPreview> PreviewFileImportAsync(Guid companyId, Stream file, string fileName,
        CatalogFileImportOptions options, CancellationToken ct) =>
        SendFileImportAsync<CatalogFileImportPreview>(companyId, "/file-imports/preview", file, fileName, options, null, ct);

    public Task<CatalogFileImportResult> CommitFileImportAsync(Guid companyId, Stream file, string fileName,
        CatalogFileImportOptions options, string previewToken, CancellationToken ct) =>
        SendFileImportAsync<CatalogFileImportResult>(companyId, "/file-imports/commit", file, fileName, options, previewToken, ct);

    public async Task<OfferingRevisionDto> SaveDraftAsync(Guid companyId, SaveCatalogDraftRequest request, CancellationToken ct)
    {
        using var response = await SendAsync(companyId, HttpMethod.Post, "/drafts", JsonContent.Create(request), ct);
        return await ReadBodyAsync<OfferingRevisionDto>(response, ct);
    }

    public async Task<CatalogReviewDto> SubmitAsync(Guid companyId, Guid revisionId, CancellationToken ct)
    {
        using var response = await SendAsync(companyId, HttpMethod.Post, $"/{revisionId:D}/submit", null, ct);
        return await ReadBodyAsync<CatalogReviewDto>(response, ct);
    }

    public async Task RetireAsync(Guid companyId, Guid revisionId, CancellationToken ct)
    {
        using var response = await SendAsync(companyId, HttpMethod.Post, $"/{revisionId:D}/retire", null, ct);
        response.EnsureSuccessStatusCode();
    }

    private async Task<T> ReadAsync<T>(Guid companyId, string path, CancellationToken ct)
    {
        using var response = await SendAsync(companyId, HttpMethod.Get, path, null, ct);
        return await ReadBodyAsync<T>(response, ct);
    }

    private async Task<T> SendFileImportAsync<T>(Guid companyId, string path, Stream file, string fileName,
        CatalogFileImportOptions options, string? previewToken, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StreamContent(file), "file", fileName);
        form.Add(JsonContent.Create(options), "options");
        if (previewToken is not null)
            form.Add(new StringContent(previewToken), "previewToken");
        using var response = await SendAsync(companyId, HttpMethod.Post, path, form, ct);
        return await ReadBodyAsync<T>(response, ct);
    }

    private Task<HttpResponseMessage> SendAsync(Guid companyId, HttpMethod method, string path, HttpContent? body, CancellationToken ct)
    {
        if (offline) throw new InvalidOperationException("The product catalog requires a connected company.");
        return transport.SendAsync(companyId, method, $"api/companies/{companyId:D}/products{path}", body, ct);
    }

    private static async Task<T> ReadBodyAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new InvalidDataException("The product catalog response was empty.");
    }
}
