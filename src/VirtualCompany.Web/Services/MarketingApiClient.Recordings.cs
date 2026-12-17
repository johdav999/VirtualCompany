using System.Net.Http.Json;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Localization.Marketing;

namespace VirtualCompany.Web.Services;

public sealed partial class MarketingApiClient
{
    public Task<MarketingRenderCritique> CritiqueRenderAsync(Guid companyId, Guid agentId,
        MarketingRenderCritiqueRequest request, CancellationToken ct = default) =>
        SendAsync<MarketingRenderCritiqueRequest, MarketingRenderCritique>(companyId, HttpMethod.Post,
            $"api/marketing/recordings/agents/{agentId:D}/critique", request, ct);

    public Task<MarketingRecordingPlan> PlanRecordingAsync(Guid companyId, Guid agentId,
        MarketingRecordingPlanRequest request, CancellationToken ct = default) =>
        SendAsync<MarketingRecordingPlanRequest, MarketingRecordingPlan>(companyId, HttpMethod.Post,
            $"api/marketing/recordings/agents/{agentId:D}/plan", request, ct);

    public Task<MarketingRecordingCut> RecommendRecordingCutAsync(Guid companyId, Guid agentId,
        MarketingRecordingCutRequest request, CancellationToken ct = default) =>
        SendAsync<MarketingRecordingCutRequest, MarketingRecordingCut>(companyId, HttpMethod.Post,
            $"api/marketing/recordings/agents/{agentId:D}/cut", request, ct);

    public Task<MarketingRecordingNarrationConfiguration> GetRecordingNarrationConfigurationAsync(Guid companyId,
        Guid agentId, CancellationToken ct = default) =>
        GetAsync<MarketingRecordingNarrationConfiguration>(companyId, $"api/marketing/recordings/agents/{agentId:D}/narration", ct);

    public async Task<byte[]> GenerateRecordingNarrationAsync(Guid companyId, Guid agentId,
        MarketingRecordingNarrationRequest request, CancellationToken ct = default)
    {
        EnsureOnline();
        using var response = await transport.SendAsync(companyId, HttpMethod.Post,
            $"api/marketing/recordings/agents/{agentId:D}/narration", JsonContent.Create(request, options: JsonOptions), ct);
        if (!response.IsSuccessStatusCode)
            throw new MarketingApiException(await ReadProblemAsync(response, ct));

        if (response.Content.Headers.ContentType?.MediaType != "audio/wav" ||
            response.Content.Headers.ContentLength is not (> 44 and <= 2_880_044))
            throw new MarketingApiException(MarketingResources.Get("ApiEmptyResponse"));
        return await response.Content.ReadAsByteArrayAsync(ct);
    }
}
