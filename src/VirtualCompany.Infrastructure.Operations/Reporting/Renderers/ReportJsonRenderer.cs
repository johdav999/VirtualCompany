using System.Text.Json;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed class ReportJsonRenderer : IReportRenderer
{
    public string Format => "json";
    public ReportDownload Render(ReportRunDetail run)
    {
        var result = ReportExportContent.Result(run);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { run.Summary, run.Parameters, Result = result },
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        return ReportExportContent.Download(run, Format, "application/json", bytes);
    }
}
