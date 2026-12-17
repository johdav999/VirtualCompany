using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Net.Http.Headers;
using MediaTypeHeaderValue = System.Net.Http.Headers.MediaTypeHeaderValue;
using RangeHeaderValue = System.Net.Http.Headers.RangeHeaderValue;

namespace VirtualCompany.Web.Services;

public static class MarketingRecordingProcessingProxy
{
    private const string Api = "api/marketing/recording-processing";
    private const string CsrfResponse = "X-Recording-CSRF";
    private const int RequestMaxBytes = 512 * 1024;
    private const int ChunkMaxBytes = 4 * 1024 * 1024;

    public static void MapMarketingRecordingProcessing(this WebApplication app)
    {
        var routes = app.MapGroup("/marketing/recording-processing/{company:guid}");
        routes.MapGet("/configuration", (Guid company, HttpContext context, ICompanyApiTransport transport,
            IAntiforgery antiforgery, CancellationToken ct) =>
            ForwardAsync(company, HttpMethod.Get, "configuration", context, transport, ct, issueToken: antiforgery));

        routes.MapGet("/jobs/{id:guid}", (Guid company, Guid id, HttpContext context, ICompanyApiTransport transport,
            CancellationToken ct) => ForwardAsync(company, HttpMethod.Get, $"jobs/{id:D}", context, transport, ct));
        routes.MapGet("/jobs/{id:guid}/video", (Guid company, Guid id, HttpContext context, ICompanyApiTransport transport,
            CancellationToken ct) => ForwardAsync(company, HttpMethod.Get, $"jobs/{id:D}/video", context, transport, ct, video: true));

        routes.MapPost("/jobs", (Guid company, HttpContext context, ICompanyApiTransport transport,
            IAntiforgery antiforgery, CancellationToken ct) =>
            ForwardAsync(company, HttpMethod.Post, "jobs", context, transport, ct, validateToken: antiforgery,
                requestMediaType: "application/json", maxRequestBytes: RequestMaxBytes));
        routes.MapPost("/jobs/{id:guid}/start", (Guid company, Guid id, HttpContext context, ICompanyApiTransport transport,
            IAntiforgery antiforgery, CancellationToken ct) =>
            ForwardAsync(company, HttpMethod.Post, $"jobs/{id:D}/start", context, transport, ct, validateToken: antiforgery));
        routes.MapDelete("/jobs/{id:guid}", (Guid company, Guid id, HttpContext context, ICompanyApiTransport transport,
            IAntiforgery antiforgery, CancellationToken ct) =>
            ForwardAsync(company, HttpMethod.Delete, $"jobs/{id:D}", context, transport, ct, validateToken: antiforgery));
        routes.MapPut("/jobs/{id:guid}/tracks/{trackId}", (Guid company, Guid id, string trackId, long offset, HttpContext context,
            ICompanyApiTransport transport, IAntiforgery antiforgery, CancellationToken ct) =>
            {
                if (offset < 0 || trackId.Length is < 1 or > 70 ||
                    !trackId.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return Task.CompletedTask;
                }
                return ForwardAsync(company, HttpMethod.Put,
                    $"jobs/{id:D}/tracks/{trackId}?offset={offset.ToString(CultureInfo.InvariantCulture)}", context, transport, ct,
                    validateToken: antiforgery, requestMediaType: "application/octet-stream", maxRequestBytes: ChunkMaxBytes);
            });
    }

    private static async Task ForwardAsync(Guid company, HttpMethod method, string route, HttpContext context,
        ICompanyApiTransport transport, CancellationToken ct, IAntiforgery? validateToken = null, IAntiforgery? issueToken = null,
        string? requestMediaType = null, int maxRequestBytes = 0, bool video = false)
    {
        var browser = context.Response;
        var request = context.Request;
        browser.Headers.CacheControl = "no-store";
        browser.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        browser.Headers["Referrer-Policy"] = "no-referrer";
        if (company == Guid.Empty)
        {
            browser.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (validateToken is not null)
        {
            if (!request.Headers.ContainsKey("RequestVerificationToken"))
            {
                browser.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            try { await validateToken.ValidateRequestAsync(context); }
            catch (AntiforgeryValidationException)
            {
                browser.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
        }

        using var content = requestMediaType is null ? null : new StreamContent(request.Body);
        if (content is not null && requestMediaType is not null)
        {
            if (request.ContentLength is not > 0 || request.ContentLength > maxRequestBytes)
            {
                browser.StatusCode = request.ContentLength > maxRequestBytes
                    ? StatusCodes.Status413PayloadTooLarge : StatusCodes.Status411LengthRequired;
                return;
            }
            if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) ||
                !string.Equals(type.MediaType, requestMediaType, StringComparison.OrdinalIgnoreCase))
            {
                browser.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                return;
            }
            content.Headers.ContentLength = request.ContentLength;
            content.Headers.ContentType = new MediaTypeHeaderValue(requestMediaType);
        }

        RangeHeaderValue? range = null;
        if (video && request.Headers.TryGetValue(HeaderNames.Range, out var rangeText) &&
            (!RangeHeaderValue.TryParse(rangeText.ToString(), out range) || range.Ranges.Count != 1 || range.Unit != "bytes"))
        {
            browser.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
            return;
        }

        using var upstream = await transport.SendStreamingAsync(company, method, $"{Api}/{route}", content, range, ct);
        browser.StatusCode = (int)upstream.StatusCode;
        if (issueToken is not null && upstream.IsSuccessStatusCode)
            browser.Headers[CsrfResponse] = issueToken.GetAndStoreTokens(context).RequestToken;
        var upstreamType = upstream.Content.Headers.ContentType?.MediaType;
        if (video)
        {
            if (upstream.Headers.AcceptRanges.Contains("bytes")) browser.Headers.AcceptRanges = "bytes";
            if (upstream.Content.Headers.ContentRange is { } contentRange) browser.Headers.ContentRange = contentRange.ToString();
            if (upstreamType == "video/mp4") browser.Headers.ContentDisposition = "attachment; filename=recording.mp4";
        }
        if (upstreamType is not ("application/json" or "application/problem+json" or "video/mp4")) return;
        if (upstreamType == "video/mp4" && !video) return;
        browser.ContentType = upstreamType;
        browser.ContentLength = upstream.Content.Headers.ContentLength;
        await upstream.Content.CopyToAsync(browser.Body, ct);
    }
}
