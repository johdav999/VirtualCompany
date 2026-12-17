using System.Text;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed class ReportCsvRenderer : IReportRenderer
{
    public string Format => "csv";

    public ReportDownload Render(ReportRunDetail run)
    {
        var result = ReportExportContent.Result(run);
        var output = new StringBuilder();
        void Write(IEnumerable<string> cells) => output.AppendLine(string.Join(",", cells.Select(Escape)));
        foreach (var line in ReportExportContent.Metadata(run)) Write(line);
        foreach (var section in result.Sections)
        {
            Write([""]);
            Write([section.Title]);
            Write(section.Columns.Select(x => x.Label));
            foreach (var row in section.Rows)
                Write(section.Columns.Select(column => ReportExportContent.Text(row.Cells.GetValueOrDefault(column.Key))));
        }
        Write([""]);
        Write([ReportExportLabels.Get("EvidenceKind"), ReportExportLabels.Get("Reference"), ReportExportLabels.Get("Description"), ReportExportLabels.Get("SourceLink")]);
        foreach (var source in result.Sources.Concat(result.Sections.SelectMany(s => s.Rows).SelectMany(r => r.Sources ?? [])).Distinct())
            Write([source.Kind, source.Reference, source.Label, source.Url ?? ""]);
        return ReportExportContent.Download(run, Format, "text/csv; charset=utf-8", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(output.ToString())).ToArray());
    }

    private static string Escape(string value)
    {
        var trimmed = value.TrimStart();
        if (trimmed.Length > 0 && "=+-@".Contains(trimmed[0]) || value.StartsWith('\t') || value.StartsWith('\r'))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
