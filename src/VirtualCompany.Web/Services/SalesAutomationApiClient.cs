using System.Net;
using System.Net.Http.Json;

namespace VirtualCompany.Web.Services;

public sealed class SalesAutomationApiClient(ICompanyApiTransport transport, bool offlineMode)
{
    private const string PolicyPath = "api/automation/outbound-policy";
    private const string QueuePath = "api/review-queue/outbound";

    public async Task<OutboundAutomationPolicyViewModel> GetPolicyAsync(Guid companyId, CancellationToken cancellationToken = default)
    {
        if (offlineMode)
        {
            return new OutboundAutomationPolicyViewModel();
        }

        return await SendAsync<OutboundAutomationPolicyViewModel>(companyId, HttpMethod.Get, PolicyPath, null, cancellationToken)
            ?? new OutboundAutomationPolicyViewModel();
    }

    public async Task<OutboundAutomationPolicyViewModel> UpdatePolicyAsync(Guid companyId, UpdateOutboundAutomationPolicyRequest request, CancellationToken cancellationToken = default)
    {
        return await SendAsync<OutboundAutomationPolicyViewModel>(companyId, HttpMethod.Put, PolicyPath, JsonContent.Create(request), cancellationToken)
            ?? new OutboundAutomationPolicyViewModel();
    }

    public async Task<IReadOnlyList<OutboundReviewQueueItemViewModel>> ListReviewQueueAsync(Guid companyId, CancellationToken cancellationToken = default)
    {
        if (offlineMode)
        {
            return [];
        }

        return await SendAsync<IReadOnlyList<OutboundReviewQueueItemViewModel>>(companyId, HttpMethod.Get, QueuePath, null, cancellationToken)
            ?? [];
    }

    public async Task<OutboundReviewQueueDetailViewModel?> GetReviewAsync(Guid companyId, Guid id, CancellationToken cancellationToken = default)
    {
        if (offlineMode)
        {
            return null;
        }

        return await SendAsync<OutboundReviewQueueDetailViewModel>(companyId, HttpMethod.Get, $"{QueuePath}/{id:D}", null, cancellationToken, allowNotFound: true);
    }

    public Task<OutboundReviewQueueDetailViewModel?> ApproveAsync(Guid companyId, Guid id, string? comment, CancellationToken cancellationToken = default) =>
        SendAsync<OutboundReviewQueueDetailViewModel>(companyId, HttpMethod.Post, $"{QueuePath}/{id:D}/approve", JsonContent.Create(new OutboundReviewDecisionRequest(comment)), cancellationToken);

    public Task<OutboundReviewQueueDetailViewModel?> RejectAsync(Guid companyId, Guid id, string? comment, CancellationToken cancellationToken = default) =>
        SendAsync<OutboundReviewQueueDetailViewModel>(companyId, HttpMethod.Post, $"{QueuePath}/{id:D}/reject", JsonContent.Create(new OutboundReviewDecisionRequest(comment)), cancellationToken);

    public Task<OutboundReviewQueueDetailViewModel?> EditAndApproveAsync(Guid companyId, Guid id, OutboundEditAndApproveRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<OutboundReviewQueueDetailViewModel>(companyId, HttpMethod.Post, $"{QueuePath}/{id:D}/edit-and-approve", JsonContent.Create(request), cancellationToken);

    private async Task<T?> SendAsync<T>(Guid companyId, HttpMethod method, string path, HttpContent? content,
        CancellationToken cancellationToken, bool allowNotFound = false)
    {
        using var requestContent = content;
        using var response = await transport.SendAsync(companyId, method, path, requestContent, cancellationToken);
        if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
        {
            return default;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: cancellationToken);
    }
}

public sealed class OutboundAutomationPolicyViewModel
{
    public Guid Id { get; set; }
    public bool OutboundEnabled { get; set; }
    public int MaxEmailsPerDay { get; set; } = 25;
    public bool RequireApprovalFirstContact { get; set; } = true;
    public bool RequireApprovalPricingDiscussion { get; set; } = true;
    public bool RequireApprovalFollowUps { get; set; } = true;
    public bool RequireApprovalReEngagement { get; set; } = true;
    public int WebsiteLeadDeduplicationWindowMinutes { get; set; } = 10080;
    public string WebsiteLeadFormKey { get; set; } = string.Empty;
    public Guid? WebsiteLeadFollowUpSequenceId { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed record OutboundReviewQueueItemViewModel(Guid Id, Guid SequenceExecutionStepId, Guid CampaignId, Guid ContactId, string ContactName, string ContactEmail, string Category, string Status, string Reason, DateTime RequestedUtc);

public sealed record OutboundReviewQueueDetailViewModel(
    Guid Id, Guid SequenceExecutionStepId, Guid CampaignId, Guid ContactId, string ContactName, string ContactEmail,
    string Category, string Status, string ReasonCode, string Reason, string Subject, string Body, string? EditedSubject,
    string? EditedBody, Guid? DecidedByUserId, DateTime? DecidedUtc, string? DecisionComment, DateTime RequestedUtc);
