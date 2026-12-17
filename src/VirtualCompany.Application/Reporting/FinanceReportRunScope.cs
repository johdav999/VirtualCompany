using System.Text.Json;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Application.Reporting;

public static class FinanceReportRunScope
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static bool IsFinanceReport(string? key) => key?.StartsWith("finance.", StringComparison.Ordinal) == true;

    public static bool ContainsReportKeys(IReadOnlyCollection<string> keys) =>
        keys.Count > 0 && keys.All(IsFinanceReport);

    public static bool Contains(Guid companyId, ReportRunDetail run)
    {
        if (companyId != run.Summary.CompanyId)
            return false;
        if (IsFinanceReport(run.Summary.ReportKey))
            return true;

        return run.Summary.ReportKey == "reporting.pack" &&
            run.Result?.NativePayload is { ValueKind: JsonValueKind.Array } pack &&
            pack.Deserialize<ReportResult[]>(Json) is { Length: > 0 } children &&
            children.All(child => IsFinanceReport(child.ReportKey));
    }
}
