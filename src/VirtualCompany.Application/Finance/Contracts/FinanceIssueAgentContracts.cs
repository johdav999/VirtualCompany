namespace VirtualCompany.Application.Finance;

public static class FinanceIssueAgentToolIds
{
    public const string List = "finance.issues.list_queue";
    public const string Inspect = "finance.issues.inspect_source";
    public const string Track = "finance.issues.track_follow_up";
    public const string Update = "finance.issues.update_follow_up";
    public const string WorkType = "finance.issue_follow_up";

    public static IReadOnlyList<string> Reads { get; } = [List, Inspect];
    public static IReadOnlyList<string> Commands { get; } = [Track, Update];
    public static bool Contains(string tool) => Reads.Contains(tool) || Commands.Contains(tool);
}

public static class FinanceIssueKinds
{
    public const string DuplicateImport = "duplicate_import";
    public const string MissingDocument = "missing_document";
    public const string FailedDelivery = "failed_delivery";
    public const string StaleApproval = "stale_approval";
    public const string CashRisk = "cash_risk";
    public const string UnmatchedEntry = "unmatched_entry";

    public static IReadOnlyList<string> All { get; } =
        [DuplicateImport, MissingDocument, FailedDelivery, StaleApproval, CashRisk, UnmatchedEntry];
}
