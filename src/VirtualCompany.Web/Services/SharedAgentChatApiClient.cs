using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using VirtualCompany.Shared.Contracts.Chat;

namespace VirtualCompany.Web.Services;

public sealed class SharedAgentChatApiClient(ICompanyApiTransport transport, bool offline, TimeSpan? readTimeout = null,
    CompanyContextDiagnostics? diagnostics = null)
{
    private readonly TimeSpan conversationReadTimeout = readTimeout ?? TimeSpan.FromSeconds(10);

    public async Task<SharedAgentChatPage> ReadAsync(
        Guid companyId, SharedAgentChatMessage? before, CancellationToken cancellationToken)
    {
        var page = await ReadAsync<SharedAgentChatPage>(companyId,
            before is null ? "" : $"?before={Uri.EscapeDataString(before.CreatedAt.ToString("O"))}&beforeId={before.Id:D}",
            cancellationToken);
        if (page.Agents is null || page.Messages is null || page.CurrentUserId == Guid.Empty)
        {
            throw new HttpRequestException("The shared agent chat response was incomplete.");
        }
        return page;
    }

    public Task<SharedAgentChatActivity[]> ReadActivityAsync(Guid companyId, CancellationToken cancellationToken) =>
        ReadAsync<SharedAgentChatActivity[]>(companyId, "/activity", cancellationToken);

    public async Task<SharedAgentChatSubmission?> SendAsync(Guid companyId, string body, Guid? agentId, Guid clientRequestId, CancellationToken cancellationToken)
    {
        using var content = JsonContent.Create(new { body, agentId, clientRequestId });
        using var response = await SendAsync(companyId, HttpMethod.Post, "", content, cancellationToken);
        response.EnsureSuccessStatusCode();
        return response.Content.Headers.ContentType?.MediaType == "application/json"
            ? await response.Content.ReadFromJsonAsync<SharedAgentChatSubmission>(cancellationToken)
            : null;
    }

    public async IAsyncEnumerable<SharedAgentChatAnswerUpdate> ReadAnswerAsync(
        Guid companyId, Guid clientRequestId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (offline)
            yield break;

        using var response = await transport.SendStreamingAsync(companyId, HttpMethod.Get,
            $"api/companies/{companyId:D}/agent-chat/answers/{clientRequestId:D}/stream?includeProgress=true", null, null, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
            yield break;

        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
        while (await stream.ReadLineAsync(cancellationToken) is { } line)
        {
            if (line.StartsWith("data:", StringComparison.Ordinal) &&
                JsonSerializer.Deserialize<SharedAgentChatAnswerUpdate>(line.AsSpan(5), JsonSerializerOptions.Web) is { } update)
            {
                yield return update;
                if (update.IsComplete)
                    yield break;
            }
        }
    }

    private async Task<T> ReadAsync<T>(Guid companyId, string suffix, CancellationToken cancellationToken) where T : class
    {
        using var scope = diagnostics?.BeginScope();
        var target = suffix == "/activity" ? "activity" : suffix.Length == 0 ? "latest" : "older";
        diagnostics?.Logger.LogDebug("Agent Chat read started: company={ChatCompany} target={ChatReadTarget} offline={Offline}", companyId, target, offline);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(conversationReadTimeout);
        try
        {
            using var response = await SendAsync(companyId, HttpMethod.Get, suffix, null, deadline.Token);
            diagnostics?.Logger.LogDebug("Agent Chat read returned {StatusCode}: company={ChatCompany} target={ChatReadTarget}",
                (int)response.StatusCode, companyId, target);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(deadline.Token)
                ?? throw new HttpRequestException("The shared agent chat response was empty.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            diagnostics?.Logger.LogDebug("Agent Chat read failed: company={ChatCompany} target={ChatReadTarget} errorType={ErrorType} canceledByCaller={CanceledByCaller}",
                companyId, target, ex.GetType().Name, cancellationToken.IsCancellationRequested);
            throw;
        }
    }

    private Task<HttpResponseMessage> SendAsync(
        Guid companyId, HttpMethod method, string suffix, HttpContent? content, CancellationToken cancellationToken)
    {
        if (offline)
        {
            throw new HttpRequestException("Shared agent chat requires an active API connection.");
        }

        return transport.SendAsync(companyId, method, $"api/companies/{companyId:D}/agent-chat{suffix}", content, cancellationToken);
    }

    internal static bool IsAccessFailure(Exception exception) =>
        exception is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized };
}

public sealed record SharedAgentChatPage(
    SharedAgentChatParticipant[] Agents, SharedAgentChatMessage[] Messages, bool HasOlder, Guid CurrentUserId);

public sealed record SharedAgentChatParticipant(
    Guid Id, string DisplayName, string RoleName, string Department, string? AvatarUrl, bool CanReceive);

public sealed record SharedAgentChatMessage(
    Guid Id, string SenderType, Guid? SenderId, string? SenderName, string Body, DateTimeOffset CreatedAt, Guid? AgentId,
    Guid? ApprovalId = null, SharedAgentChatOverdueInvoices? OverdueInvoices = null,
    SharedAgentChatInvoiceFollowUp? InvoiceFollowUp = null, Guid? PostingApprovalBillId = null);

public sealed record SharedAgentChatActivity(
    string Id, Guid AgentId, string Title, string Body, string Status, DateTimeOffset OccurredAt, string? WorkUrl);
