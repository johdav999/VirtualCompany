using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ApproveAndSendSupportReplyDraftRequest = VirtualCompany.Application.Support.ApproveAndSendSupportReplyDraftRequest;

namespace VirtualCompany.Web.Services;

public sealed partial class SupportApiClient
{
    private readonly ICompanyApiTransport _transport;
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    private readonly HttpClient _httpClient;
    private readonly bool _useOfflineMode;
    private readonly IApiProblemMessageResolver? _problemResolver;

    public SupportApiClient(HttpClient httpClient, bool useOfflineMode = false, IApiProblemMessageResolver? problemResolver = null, ICompanyApiTransport? transport = null)
    {
        _httpClient = httpClient;
        _transport = transport ?? new CompanyApiTransport(httpClient);
        _useOfflineMode = useOfflineMode;
        _problemResolver = problemResolver;
    }

    public Task<SupportCaseListResponse> ListCasesAsync(Guid companyId, SupportCaseListQuery query, CancellationToken cancellationToken = default)
    {
        var parameters = new List<string>();
        Add(parameters, "status", query.Status);
        Add(parameters, "priority", query.Priority);
        Add(parameters, "category", query.Category);
        Add(parameters, "search", query.Search);
        Add(parameters, "slaRisk", query.SlaRisk?.ToString());
        Add(parameters, "openOnly", query.OpenOnly.ToString());
        Add(parameters, "resolvedToday", query.ResolvedToday.ToString());
        Add(parameters, "unassigned", query.Unassigned?.ToString());
        Add(parameters, "assignedToMe", query.AssignedToMe.ToString());
        Add(parameters, "slaBreached", query.SlaBreached?.ToString());
        Add(parameters, "waitingTooLong", query.WaitingTooLong.ToString());
        Add(parameters, "failedReply", query.FailedReply.ToString());
        Add(parameters, "sortBy", query.SortBy);
        Add(parameters, "sortDirection", query.SortDirection);
        Add(parameters, "skip", query.Skip.ToString());
        Add(parameters, "take", query.Take.ToString());
        var uri = parameters.Count == 0 ? "api/support/cases" : $"api/support/cases?{string.Join('&', parameters)}";
        return GetAsync<SupportCaseListResponse>(companyId, uri, allowNotFound: false, cancellationToken)!;
    }

    public Task<SupportAnalyticsDashboardResponse> GetAnalyticsAsync(Guid companyId, CancellationToken cancellationToken = default) =>
        GetAsync<SupportAnalyticsDashboardResponse>(companyId, "api/support/analytics", allowNotFound: false, cancellationToken)!;

    public Task<SupportCaseDetailResponse?> GetCaseAsync(Guid companyId, Guid supportCaseId, CancellationToken cancellationToken = default) =>
        GetAsync<SupportCaseDetailResponse>(companyId, $"api/support/cases/{supportCaseId:D}", allowNotFound: true, cancellationToken);

    public Task<SupportCaseDetailResponse> CreateCaseAsync(Guid companyId, CreateSupportCaseRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<CreateSupportCaseRequest, SupportCaseDetailResponse>(companyId, HttpMethod.Post, "api/support/cases", request, cancellationToken);

    public Task<SupportCaseDetailResponse> AddNoteAsync(Guid companyId, Guid supportCaseId, string body, CancellationToken cancellationToken = default) =>
        SendAsync<AddSupportInternalNoteRequest, SupportCaseDetailResponse>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/notes", new(body), cancellationToken);

    public Task<SupportCaseDetailResponse> ChangeStatusAsync(Guid companyId, Guid supportCaseId, string status, string? note = null, CancellationToken cancellationToken = default) =>
        SendAsync<ChangeSupportStatusRequest, SupportCaseDetailResponse>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/status", new(status, note), cancellationToken);

    public Task<SupportCaseDetailResponse> ChangePriorityAsync(Guid companyId, Guid supportCaseId, string priority, string? note = null, CancellationToken cancellationToken = default) =>
        SendAsync<ChangeSupportPriorityRequest, SupportCaseDetailResponse>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/priority", new(priority, note), cancellationToken);

    public Task<SupportCaseDetailResponse> ChangeCategoryAsync(Guid companyId, Guid supportCaseId, string category, string? note = null, CancellationToken cancellationToken = default) =>
        SendAsync<ChangeSupportCategoryRequest, SupportCaseDetailResponse>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/category", new(category, note), cancellationToken);

    public Task<IReadOnlyList<SupportAssigneeOptionDto>> ListAssigneesAsync(Guid companyId, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<SupportAssigneeOptionDto>>(companyId, "api/support/assignees", allowNotFound: false, cancellationToken)!;

    public Task<SupportCaseDetailResponse> AssignAsync(Guid companyId, Guid supportCaseId, AssignSupportCaseRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<AssignSupportCaseRequest, SupportCaseDetailResponse>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/assign", request, cancellationToken);

    public Task<SupportCaseDetailResponse> ResolveAsync(Guid companyId, Guid supportCaseId, ResolveSupportCaseRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<ResolveSupportCaseRequest, SupportCaseDetailResponse>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/resolve", request, cancellationToken);

    public Task<SupportCaseDetailResponse> ReopenAsync(Guid companyId, Guid supportCaseId, string note, CancellationToken cancellationToken = default) =>
        SendAsync<SupportActionRequest, SupportCaseDetailResponse>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/reopen", new(note), cancellationToken);

    public Task<SupportCaseDetailResponse> CloseAsync(Guid companyId, Guid supportCaseId, string note, CancellationToken cancellationToken = default) =>
        SendAsync<SupportActionRequest, SupportCaseDetailResponse>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/close", new(note), cancellationToken);

    public Task<SupportTriageResult> TriageAsync(Guid companyId, Guid supportCaseId, CancellationToken cancellationToken = default) =>
        SendAsync<object, SupportTriageResult>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/triage", new { }, cancellationToken);

    public Task<SupportAgentExecutionDto> RunSupportAgentAsync(Guid companyId, Guid supportCaseId, bool forceReview = false, CancellationToken cancellationToken = default) =>
        SendAsync<RunSupportAgentRequest, SupportAgentExecutionDto>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/agent/run", new(null, forceReview), cancellationToken);

    public Task<IReadOnlyList<SupportKnowledgeDocumentDto>> ListSupportKnowledgeAsync(Guid companyId, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<SupportKnowledgeDocumentDto>>(companyId, $"api/companies/{companyId:D}/documents", allowNotFound: false, cancellationToken)!;

    public Task<ImportDefaultSupportKnowledgeResponse> ImportDefaultSupportKnowledgeAsync(Guid companyId, CancellationToken cancellationToken = default) =>
        SendAsync<object, ImportDefaultSupportKnowledgeResponse>(companyId, HttpMethod.Post, $"api/companies/{companyId:D}/documents/import-default-support-knowledge", new { }, cancellationToken);

    public Task<SupportReplyDraftDto> GenerateDraftAsync(Guid companyId, Guid supportCaseId, string? tone = null, CancellationToken cancellationToken = default) =>
        SendAsync<GenerateSupportReplyDraftRequest, SupportReplyDraftDto>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/reply-drafts/generate", new(tone), cancellationToken);

    public Task<SupportReplyDraftDto> ApproveDraftAsync(Guid companyId, Guid draftId, string? note = null, CancellationToken cancellationToken = default) =>
        SendAsync<SupportActionRequest, SupportReplyDraftDto>(companyId, HttpMethod.Post, $"api/support/reply-drafts/{draftId:D}/approve", new(note), cancellationToken);

    public Task<SupportReplyDraftDto> EditDraftAsync(Guid companyId, Guid draftId, string body, string tone, CancellationToken cancellationToken = default) =>
        SendAsync<EditSupportReplyDraftRequest, SupportReplyDraftDto>(companyId, HttpMethod.Put, $"api/support/reply-drafts/{draftId:D}", new(body, tone), cancellationToken);

    public Task<SupportReplyDraftDto> RejectDraftAsync(Guid companyId, Guid draftId, string note, CancellationToken cancellationToken = default) =>
        SendAsync<SupportActionRequest, SupportReplyDraftDto>(companyId, HttpMethod.Post, $"api/support/reply-drafts/{draftId:D}/reject", new(note), cancellationToken);

    public Task<SupportCaseDetailResponse> SendDraftAsync(
        Guid companyId,
        Guid draftId,
        bool resolveAfterSend = false,
        Guid? mailboxConnectionId = null,
        string? toEmail = null,
        string? toDisplayName = null,
        string? subject = null,
        string? originalMessageId = null,
        string? providerThreadId = null,
        string? internetMessageId = null,
        CancellationToken cancellationToken = default,
        DateTime? reviewedDraftUpdatedUtc = null)
    {
        var delivery = new SendSupportReplyDraftRequest(resolveAfterSend, false, mailboxConnectionId, toEmail,
            toDisplayName, subject, originalMessageId, providerThreadId, internetMessageId);
        var draftPath = $"api/support/reply-drafts/{draftId:D}";
        return reviewedDraftUpdatedUtc is DateTime reviewed
            ? SendAsync<ApproveAndSendSupportReplyDraftRequest, SupportCaseDetailResponse>(companyId, HttpMethod.Post,
                $"{draftPath}/approve-and-send", new(reviewed, delivery), cancellationToken)
            : SendAsync<SendSupportReplyDraftRequest, SupportCaseDetailResponse>(companyId, HttpMethod.Post,
                $"{draftPath}/send", delivery, cancellationToken);
    }

    public Task<SupportRefundRequestDto> RequestRefundAsync(Guid companyId, Guid supportCaseId, CreateSupportRefundRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<CreateSupportRefundRequest, SupportRefundRequestDto>(companyId, HttpMethod.Post, $"api/support/cases/{supportCaseId:D}/refund-requests", request, cancellationToken);

    public Task<SupportRefundRequestDto> RequestRefundExecutionAsync(Guid companyId, Guid refundRequestId, CancellationToken cancellationToken = default) =>
        SendAsync<object, SupportRefundRequestDto>(companyId, HttpMethod.Post, $"api/support/refund-requests/{refundRequestId:D}/execute", new { }, cancellationToken);

    public Task<SupportRefundRequestDto> CancelRefundAsync(Guid companyId, Guid refundRequestId, string reason, CancellationToken cancellationToken = default) =>
        SendAsync<SupportActionRequest, SupportRefundRequestDto>(companyId, HttpMethod.Post, $"api/support/refund-requests/{refundRequestId:D}/cancel", new(reason), cancellationToken);

    public Task<SupportRefundRequestDto> ReconcileRefundAsync(Guid companyId, Guid refundRequestId, CancellationToken cancellationToken = default) =>
        SendAsync<object, SupportRefundRequestDto>(companyId, HttpMethod.Post, $"api/support/refund-requests/{refundRequestId:D}/reconcile", new { }, cancellationToken);

    public Task<IReadOnlyList<SupportKnowledgeGapDto>> ListKnowledgeGapsAsync(Guid companyId, string? status = null, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<SupportKnowledgeGapDto>>(companyId, string.IsNullOrWhiteSpace(status) ? "api/support/knowledge-gaps" : $"api/support/knowledge-gaps?status={Uri.EscapeDataString(status)}", allowNotFound: false, cancellationToken)!;

    public Task<SupportKnowledgeGapDto> CreateKnowledgeDocumentationTaskAsync(Guid companyId, Guid gapId, CancellationToken cancellationToken = default) =>
        SendAsync<object, SupportKnowledgeGapDto>(companyId, HttpMethod.Post, $"api/support/knowledge-gaps/{gapId:D}/documentation-task", new { }, cancellationToken);

    public Task<SupportKnowledgeGapDto> ResolveKnowledgeGapAsync(Guid companyId, Guid gapId, Guid knowledgeDocumentId, CancellationToken cancellationToken = default) =>
        SendAsync<ResolveSupportKnowledgeGapRequest, SupportKnowledgeGapDto>(companyId, HttpMethod.Post, $"api/support/knowledge-gaps/{gapId:D}/resolve", new(knowledgeDocumentId), cancellationToken);

    public Task<SupportKnowledgeGapDto> ReopenKnowledgeGapAsync(Guid companyId, Guid gapId, CancellationToken cancellationToken = default) =>
        SendAsync<object, SupportKnowledgeGapDto>(companyId, HttpMethod.Post, $"api/support/knowledge-gaps/{gapId:D}/reopen", new { }, cancellationToken);

    public Task<IReadOnlyList<SupportSlaPolicyDto>> ListSlaPoliciesAsync(Guid companyId, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<SupportSlaPolicyDto>>(companyId, "api/support/sla/policies", allowNotFound: false, cancellationToken)!;

    public Task<SupportSlaPolicyDto> SaveSlaPolicyAsync(Guid companyId, UpsertSupportSlaPolicyRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<UpsertSupportSlaPolicyRequest, SupportSlaPolicyDto>(companyId, HttpMethod.Post, "api/support/sla/policies", request, cancellationToken);

    public Task<SupportSlaPolicyDto> DeactivateSlaPolicyAsync(Guid companyId, Guid policyId, CancellationToken cancellationToken = default) =>
        SendAsync<object, SupportSlaPolicyDto>(companyId, HttpMethod.Post, $"api/support/sla/policies/{policyId:D}/deactivate", new { }, cancellationToken);

    public Task<SupportBusinessCalendarDto> GetSlaCalendarAsync(Guid companyId, CancellationToken cancellationToken = default) =>
        GetAsync<SupportBusinessCalendarDto>(companyId, "api/support/sla/calendar", allowNotFound: false, cancellationToken)!;

    public Task<SupportBusinessCalendarDto> SaveSlaCalendarAsync(Guid companyId, SaveSupportBusinessCalendarRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<SaveSupportBusinessCalendarRequest, SupportBusinessCalendarDto>(companyId, HttpMethod.Post, "api/support/sla/calendar", request, cancellationToken);

    public Task<IReadOnlyList<VirtualCompany.Application.Support.SupportCustomerTierDto>> FindSlaCustomersAsync(Guid companyId, string? search, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<VirtualCompany.Application.Support.SupportCustomerTierDto>>(companyId,
            $"api/support/sla/customers?search={Uri.EscapeDataString(search ?? string.Empty)}", allowNotFound: false, cancellationToken)!;

    public Task<VirtualCompany.Application.Support.SupportCustomerTierDto> SetCustomerTierAsync(Guid companyId, Guid customerId, string? tier, CancellationToken cancellationToken = default) =>
        SendAsync<VirtualCompany.Application.Support.SetSupportCustomerTierRequest, VirtualCompany.Application.Support.SupportCustomerTierDto>(
            companyId, HttpMethod.Put, $"api/support/sla/customers/{customerId:D}/tier", new(tier), cancellationToken);

    public Task<SupportSlaResolutionDto> PreviewSlaPolicyAsync(Guid companyId, string category, string priority, string? customerTier, CancellationToken cancellationToken = default)
    {
        var uri = $"api/support/sla/preview?category={Uri.EscapeDataString(category)}&priority={Uri.EscapeDataString(priority)}";
        if (!string.IsNullOrWhiteSpace(customerTier)) uri += $"&customerTier={Uri.EscapeDataString(customerTier)}";
        return GetAsync<SupportSlaResolutionDto>(companyId, uri, allowNotFound: false, cancellationToken)!;
    }

    public Task<IReadOnlyList<SupportMemoryObservationDto>> ListMemoryObservationsAsync(Guid companyId, string? status = null, Guid? contactId = null, CancellationToken cancellationToken = default)
    {
        var parameters = new List<string>();
        Add(parameters, "status", status);
        Add(parameters, "contactId", contactId?.ToString("D"));
        var uri = parameters.Count == 0 ? "api/support/memory/observations" : $"api/support/memory/observations?{string.Join('&', parameters)}";
        return GetAsync<IReadOnlyList<SupportMemoryObservationDto>>(companyId, uri, allowNotFound: false, cancellationToken)!;
    }

    public Task<SupportMemoryObservationDto> ApproveMemoryObservationAsync(Guid companyId, Guid observationId, string? note = null, CancellationToken cancellationToken = default) =>
        SendAsync<SupportActionRequest, SupportMemoryObservationDto>(companyId, HttpMethod.Post, $"api/support/memory/observations/{observationId:D}/approve", new(note), cancellationToken);

    public Task<SupportMemoryObservationDto> RejectMemoryObservationAsync(Guid companyId, Guid observationId, string? note = null, CancellationToken cancellationToken = default) =>
        SendAsync<SupportActionRequest, SupportMemoryObservationDto>(companyId, HttpMethod.Post, $"api/support/memory/observations/{observationId:D}/reject", new(note), cancellationToken);

    public Task<SupportMemoryObservationDto> ExpireMemoryObservationAsync(Guid companyId, Guid observationId, string? note = null, CancellationToken cancellationToken = default) =>
        SendAsync<SupportActionRequest, SupportMemoryObservationDto>(companyId, HttpMethod.Post, $"api/support/memory/observations/{observationId:D}/expire", new(note), cancellationToken);

    public Task<SupportMemoryObservationDto> DeleteMemoryObservationAsync(Guid companyId, Guid observationId, string? note = null, CancellationToken cancellationToken = default) =>
        SendAsync<SupportActionRequest, SupportMemoryObservationDto>(companyId, HttpMethod.Post, $"api/support/memory/observations/{observationId:D}/delete", new(note), cancellationToken);

    private async Task<T?> GetAsync<T>(Guid companyId, string uri, bool allowNotFound, CancellationToken cancellationToken)
    {
        if (_useOfflineMode)
        {
            throw new SupportApiException("Support needs the backend API. Start the API project to review live support work.");
        }

        try
        {
            using var response = await _transport.SendAsync(companyId, HttpMethod.Get, uri, null, cancellationToken);
            if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
            {
                return default;
            }

            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<T>(SerializerOptions, cancellationToken);
            }

            throw await CreateExceptionAsync(response, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SupportApiException("Support evidence could not be loaded. Retry the current scope.");
        }
    }

    private async Task<TResponse> SendAsync<TRequest, TResponse>(Guid companyId, HttpMethod method, string uri, TRequest payload, CancellationToken cancellationToken)
    {
        if (_useOfflineMode)
        {
            throw new SupportApiException("Support actions need the backend API. Start the API project before changing live tenant data.");
        }

        try
        {
            using var response = await _transport.SendAsync(companyId, method, uri, JsonContent.Create(payload, options: SerializerOptions), cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<TResponse>(SerializerOptions, cancellationToken)
                    ?? throw new SupportApiException("The support API returned an empty response.");
            }

            throw await CreateExceptionAsync(response, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SupportApiException("The action outcome could not be confirmed. Reload current history before retrying.");
        }
    }

    private static void Add(ICollection<string> parameters, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            parameters.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}");
        }
    }

    private async Task<SupportApiException> CreateExceptionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType is not ("application/json" or "application/problem+json"))
        {
            return new SupportApiException($"The support request failed with status code {(int)response.StatusCode}.");
        }

        var problem = await response.Content.ReadFromJsonAsync<ApiProblemResponse>(SerializerOptions, cancellationToken);
        return problem?.Errors is { Count: > 0 }
            ? new SupportApiException(_problemResolver?.Resolve(problem, FormatProblem(problem)) ?? FormatProblem(problem), problem.Errors, problem.Code)
            : new SupportApiException(_problemResolver?.Resolve(problem, "The support request failed.") ?? problem?.Detail ?? problem?.Title ?? "The support request failed.", code: problem?.Code);
    }

    private static string FormatProblem(ApiProblemResponse problem)
    {
        var firstError = problem.Errors?.SelectMany(x => x.Value).FirstOrDefault();
        return firstError ?? problem.Detail ?? problem.Title ?? "The support request failed.";
    }

}

public sealed class SupportApiException : Exception
{
    public SupportApiException(string message, IReadOnlyDictionary<string, string[]>? errors = null, string? code = null) : base(message)
    {
        Errors = errors;
        Code = code;
    }

    public IReadOnlyDictionary<string, string[]>? Errors { get; }
    public string? Code { get; }
}
public sealed record SupportKnowledgeDocumentDto(
    Guid Id,
    string Title,
    string IngestionStatus,
    string IndexingStatus,
    int ActiveChunkCount,
    DateTime UpdatedUtc,
    string SourceType = "upload",
    string? SourceRef = null);
