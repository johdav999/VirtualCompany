using System.Net.Http.Json;
using System.Globalization;
using Microsoft.Extensions.Localization;
using VirtualCompany.Web.Localization.Marketing;

namespace VirtualCompany.Web.Services;

public sealed class MarketingOperationalApiClient(ICompanyApiTransport transport, bool offline, IStringLocalizer<MarketingResources>? text = null)
{
    public Task<IReadOnlyList<VirtualCompany.Shared.Contracts.Marketing.MarketingCampaignCard>> ListCampaignsAsync(Guid companyId, CancellationToken ct = default) =>
        Get<IReadOnlyList<VirtualCompany.Shared.Contracts.Marketing.MarketingCampaignCard>>(companyId, "campaigns", ct);

    public Task<MarketingOperationalReportViewModel> ReportAsync(Guid companyId, MarketingOperationalFilterViewModel filter, CancellationToken ct = default) =>
        Get<MarketingOperationalReportViewModel>(companyId, $"report?fromUtc={Uri.EscapeDataString(filter.FromUtc.ToString("O", CultureInfo.InvariantCulture))}&toUtc={Uri.EscapeDataString(filter.ToUtc.ToString("O", CultureInfo.InvariantCulture))}&campaignId={filter.CampaignId}&offeringId={filter.OfferingId}&currency={Uri.EscapeDataString(filter.Currency ?? "")}&state={Uri.EscapeDataString(filter.State ?? "")}", ct);
    public Task<MarketingCampaignReviewViewModel> ReviewAsync(Guid companyId, Guid? campaignId, Guid? briefId, CancellationToken ct = default) =>
        Get<MarketingCampaignReviewViewModel>(companyId, $"review?campaignId={campaignId}&briefId={briefId}", ct);
    private async Task<T> Get<T>(Guid companyId, string path, CancellationToken ct)
    {
        if (companyId == Guid.Empty) throw new ArgumentException(Text("ChooseCompanyShort", "Choose a company."));
        if (offline) throw new MarketingApiException(Text("ReportsNeedApi", "Marketing reports require the connected API."));
        try
        {
            using var response = await transport.SendAsync(companyId, HttpMethod.Get, "api/marketing/operational/" + path, null, ct);
            if (!response.IsSuccessStatusCode) throw new MarketingApiException(response.StatusCode switch
            {
                System.Net.HttpStatusCode.Forbidden => Text("AccessRestricted", "Marketing access is restricted. Check your company and responsibility."),
                System.Net.HttpStatusCode.NotFound => Text("CampaignUnavailable", "The selected campaign or content is unavailable in this company."),
                System.Net.HttpStatusCode.BadRequest => Text("CheckReportFilters", "Check the UTC period, campaign, currency and delivery state."),
                _ => Text("ReportRefreshFailed", "Marketing data could not be refreshed. Retry to reload current evidence.")
            });
            return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new MarketingApiException(Text("NoReportData", "Marketing returned no data. Retry."));
        }
        catch (HttpRequestException) { throw new MarketingApiException(Text("MarketingUnreachable", "Marketing is unreachable. Retry to reload current evidence.")); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new MarketingApiException(Text("MarketingTimeout", "Marketing timed out. Retry to reload current evidence.")); }
        catch (System.Text.Json.JsonException) { throw new MarketingApiException(Text("ReportIncomplete", "Marketing returned incomplete evidence. Retry to reload it.")); }
    }

    private string Text(string key, string fallback) => text?[key].Value ?? fallback;
}
