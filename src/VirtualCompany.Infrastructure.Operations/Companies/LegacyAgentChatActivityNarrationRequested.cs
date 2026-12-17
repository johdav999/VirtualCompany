namespace VirtualCompany.Infrastructure.Companies;

internal sealed record LegacyAgentChatActivityNarrationRequested(Guid CompanyId)
{
    public const string Topic = "company.agent_chat.activity_narration_requested";
}
