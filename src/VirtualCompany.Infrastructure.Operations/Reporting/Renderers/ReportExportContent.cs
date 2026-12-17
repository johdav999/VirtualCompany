using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

internal static class ReportExportContent
{
    internal static ReportResult Result(ReportRunDetail run)
    {
        if (run.Result is null || run.Result.Blockers.Count > 0 || run.Summary.Status != "completed")
            throw new ReportingException("report_export_unavailable", ReportExportLabels.Get("OpenACompletedReportBeforeDownloadingIt"));
        ReportChartValidation.Validate(run.Result);
        return run.Result;
    }

    internal static string Text(ReportCell? cell) => cell is null ? "" :
        cell.Number.HasValue ? cell.Number.Value.ToString("G29", CultureInfo.InvariantCulture) +
            (string.IsNullOrWhiteSpace(cell.Currency) ? "" : " " + cell.Currency) : cell.Text ?? "";

    internal static IEnumerable<string[]> Metadata(ReportRunDetail run)
    {
        var result = Result(run);
        yield return [ReportExportLabels.Get("Report"), result.Title];
        yield return [ReportExportLabels.Get("ReportKey"), result.ReportKey];
        yield return [ReportExportLabels.Get("Company"), run.Summary.CompanyId.ToString()];
        yield return [ReportExportLabels.Get("Run"), run.Summary.Id.ToString()];
        yield return [ReportExportLabels.Get("GeneratedUtc"), result.GeneratedUtc.ToString("O", CultureInfo.InvariantCulture)];
        yield return [ReportExportLabels.Get("Basis"), result.Basis];
        yield return [ReportExportLabels.Get("CalculationVersion"), result.CalculationVersion];
        yield return [ReportExportLabels.Get("EvidenceChecksum"), run.Summary.Checksum ?? ""];
        foreach (var parameter in result.Parameters.Values.OrderBy(x => x.Key, StringComparer.Ordinal))
            yield return [parameter.Key, parameter.Value];
        if (result.ReportKey == "reporting.pack" && result.NativePayload is { ValueKind: JsonValueKind.Array } payload)
        {
            var children = payload.Deserialize<ReportResult[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
            foreach (var child in children)
            {
                var prefix = child.Title + " - ";
                yield return [prefix + ReportExportLabels.Get("ChildReportKey"), child.ReportKey];
                yield return [prefix + ReportExportLabels.Get("ChildBasis"), child.Basis];
                yield return [prefix + ReportExportLabels.Get("ChildCalculationVersion"), child.CalculationVersion];
                yield return [prefix + ReportExportLabels.Get("ChildGeneratedUtc"), child.GeneratedUtc.ToString("O", CultureInfo.InvariantCulture)];
                foreach (var parameter in child.Parameters.Values.OrderBy(x => x.Key, StringComparer.Ordinal))
                    yield return [prefix + parameter.Key, parameter.Value];
            }
        }
        foreach (var warning in result.Warnings)
            yield return [ReportExportLabels.Get("Coverage") + warning.Code, warning.Message];
    }

    internal static ReportDownload Download(ReportRunDetail run, string format, string contentType, byte[] bytes) =>
        new($"report-{run.Summary.Id:N}.{format}", contentType, bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
}
