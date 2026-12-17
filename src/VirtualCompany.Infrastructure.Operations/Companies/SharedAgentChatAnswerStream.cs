using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Contracts.Chat;

namespace VirtualCompany.Infrastructure.Companies;

// The durable reply remains authoritative. The shared cache only carries short-lived previews so
// the outbox worker and the HTTP subscriber can run on different API instances.
internal sealed class SharedAgentChatAnswerStream(
    IDistributedCache cache, TimeProvider time, ILogger<SharedAgentChatAnswerStream> logger)
{
    private static readonly DistributedCacheEntryOptions Expiration = new()
    {
        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(3)
    };

    internal Func<string, CancellationToken, Task> Preview(Message question, Guid agentId, bool requiresFinance = false)
    {
        long? publishedAt = null;
        return (text, ct) =>
        {
            var now = time.GetTimestamp();
            if (publishedAt.HasValue && time.GetElapsedTime(publishedAt.Value, now) < TimeSpan.FromMilliseconds(85))
                return Task.CompletedTask;

            publishedAt = now;
            return PublishAsync(question, agentId, text, requiresFinance, isComplete: false, ct);
        };
    }

    internal Task CompleteAsync(Message question, CancellationToken ct) =>
        PublishAsync(question, null, "", requiresFinance: false, isComplete: true, ct);

    internal Task ReportProgressAsync(Message question, SharedAgentChatProgressPhase phase, Guid? agentId, CancellationToken ct) =>
        PublishAsync(question, agentId, "", requiresFinance: false, isComplete: false, ct, phase);

    internal async Task<PreviewEntry?> GetAsync(Guid companyId, Guid messageId, Guid senderId, CancellationToken ct)
    {
        var json = await cache.GetStringAsync(Key(companyId, messageId, senderId), ct);
        return json is null ? null : JsonSerializer.Deserialize<PreviewEntry>(json);
    }

    private async Task PublishAsync(
        Message question, Guid? agentId, string text, bool requiresFinance, bool isComplete, CancellationToken ct,
        SharedAgentChatProgressPhase? progress = null)
    {
        if (question.SenderId is not Guid senderId)
            return;

        var replyId = CompanySharedAgentChatService.ChatId("turn-reply", question.CompanyId, question.Id);
        var preview = new PreviewEntry(new(replyId, agentId, text, isComplete) { Progress = progress }, requiresFinance);
        try
        {
            await cache.SetStringAsync(Key(question.CompanyId, question.Id, senderId),
                JsonSerializer.Serialize(preview), Expiration, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Live chat update unavailable for reply {ReplyId}. Error type: {ErrorType}.", replyId, ex.GetType().Name);
        }
    }

    private static string Key(Guid companyId, Guid messageId, Guid senderId) =>
        $"shared-agent-answer:{companyId:N}:{senderId:N}:{messageId:N}";

    internal sealed record PreviewEntry(SharedAgentChatAnswerUpdate Update, bool RequiresFinance);
}
