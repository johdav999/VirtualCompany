namespace VirtualCompany.Application.Finance;

public static class FinanceCashOverviewAgentToolIds
{
    public const string ReadDailyBrief = "finance.overview.read_daily_brief";
    public const string ReadCashForecast = "finance.cash.read_forecast";
    public const string ReviewFollowUp = "finance.overview.review_follow_up";
    public const string ReadFollowUp = "finance.overview.read_follow_up";
    public const string CreateFollowUp = "finance.overview.create_follow_up";
    public const string UpdateFollowUp = "finance.overview.update_follow_up";
    public const string FollowUpTaskType = "finance.obligation_follow_up";

    public static IReadOnlyList<string> FollowUpCommands { get; } = [CreateFollowUp, UpdateFollowUp];
}
