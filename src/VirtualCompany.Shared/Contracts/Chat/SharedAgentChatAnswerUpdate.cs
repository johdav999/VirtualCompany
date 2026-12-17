using System.Text.Json.Serialization;

namespace VirtualCompany.Shared.Contracts.Chat;

public sealed record SharedAgentChatAnswerUpdate(Guid ReplyId, Guid? AgentId, string Text, bool IsComplete = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SharedAgentChatProgressPhase? Progress { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<SharedAgentChatProgressPhase>))]
public enum SharedAgentChatProgressPhase
{
    Routing,
    ReviewingRequest,
    CheckingRecords,
    PreparingAction,
    PreparingReply
}
