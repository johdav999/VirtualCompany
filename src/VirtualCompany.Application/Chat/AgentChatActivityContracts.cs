namespace VirtualCompany.Application.Chat;

public sealed record AgentChatActivityDto(
    string Id,
    Guid AgentId,
    string Title,
    string Status,
    DateTime OccurredAt,
    string WorkUrl,
    string? Body = null);

public interface IAgentChatActivityQuery
{
    Task<IReadOnlyList<AgentChatActivityDto>> GetAsync(Guid companyId, CancellationToken cancellationToken);
}
