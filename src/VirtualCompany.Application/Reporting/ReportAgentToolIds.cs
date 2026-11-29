namespace VirtualCompany.Application.Reporting;

public static class ReportAgentToolIds
{
    public const string Catalog = "finance.reports.catalog";
    public const string Preview = "finance.reports.preview";
    public const string ReadRun = "finance.reports.read_run";
    public static IReadOnlyList<string> All { get; } = [Catalog, Preview, ReadRun];
}
