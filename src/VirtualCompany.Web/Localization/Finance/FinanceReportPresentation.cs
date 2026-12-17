using System.Globalization;
using Microsoft.Extensions.Localization;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Web.Localization.Finance;

internal sealed class FinanceReportPresentation(IStringLocalizer<FinanceResources> text)
{
    public string Title(string reportKey, string fallback) =>
        UseLocalizedLabels && reportKey.StartsWith("finance.", StringComparison.Ordinal)
            ? Resolve("ReportingTitle_" + reportKey["finance.".Length..], fallback)
            : fallback;

    public string Description(string reportKey, string fallback) =>
        UseLocalizedLabels && reportKey.StartsWith("finance.", StringComparison.Ordinal)
            ? Resolve("ReportingDescription_" + reportKey["finance.".Length..], text["ReportingDescriptionDefault"])
            : fallback;

    public string Parameter(string key, string fallback) =>
        UseLocalizedLabels ? Resolve("ReportingParameter_" + key, fallback) : fallback;

    public string Option(string parameterKey, ReportParameterOption option) =>
        UseLocalizedLabels && parameterKey == "cashFlowMethod" ? Resolve("ReportingOption_" + option.Value, option.Label) : option.Label;

    public string UnavailableReason(ReportCatalogEntry entry) => !UseLocalizedLabels ? entry.UnavailableReason ?? string.Empty : entry.Key switch
    {
        "finance.vat" => text["ReportingNoVatReturn"],
        "finance.budget_variance" => text["ReportingNoBudget"],
        _ when entry.Parameters.Any(parameter => parameter.Key == "fiscalPeriodId" && parameter.Options is { Count: 0 }) =>
            text["ReportingNoFiscalPeriod"],
        _ => entry.UnavailableReason ?? text["ReportingUnavailable"]
    };

    public string Status(string value) => Resolve("ReportingStatus_" + value, FriendlyCode(value));

    public string Basis(string value)
    {
        var fallback = value.Contains('_') ? FriendlyCode(value) : value;
        return UseLocalizedLabels ? Resolve("ReportingBasis_" + value, fallback) : fallback;
    }

    public string Column(ReportSection section, ReportColumn column) =>
        UseLocalizedLabels
            ? Resolve($"ReportingColumn_{section.Key}_{column.Key}", Resolve("ReportingColumn_" + column.Key, column.Label))
            : column.Label;

    public string Section(ReportSection section) =>
        UseLocalizedLabels ? Resolve("ReportingSection_" + section.Key, section.Title) : section.Title;

    public string Issue(ReportIssue issue) =>
        UseLocalizedLabels ? Resolve("ReportingIssue_" + issue.Code, issue.Message) : issue.Message;

    public string Error(string? code, string fallback)
    {
        if (!UseLocalizedLabels) return fallback;
        if (string.IsNullOrWhiteSpace(code)) return text["ReportingOperationFailed"];

        var key = code switch
        {
            "http_400" or "http_422" or "report_parameters_invalid" or "report_parameter_invalid" or
                "report_parameter_required" or "report_date_required" or "report_period_policy_invalid" => "ReportingInvalidRequest",
            "http_401" or "http_403" or "report_access_denied" or "report_authority_revoked" => "ReportingAccessDenied",
            "http_404" or "report_not_found" or "report_unknown" or "report_unavailable" => "ReportingUnavailable",
            "http_409" or "report_request_conflict" or "report_schedule_conflict" => "ReportingConflict",
            "report_period_unavailable" => "ReportingNoFiscalPeriod",
            "report_not_complete" or "report_export_unavailable" => "ReportingExportUnavailable",
            "report_monitor_grant_unavailable" => "ReportingGrantIneligible",
            _ => null
        };

        return text[key ?? "ReportingOperationFailed"];
    }

    private string Resolve(string key, string fallback)
    {
        var value = text[key];
        return value.ResourceNotFound ? fallback : value.Value;
    }

    private static string FriendlyCode(string value) =>
        CultureInfo.CurrentCulture.TextInfo.ToTitleCase(value.Replace('_', ' '));

    private static bool UseLocalizedLabels => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "en";
}
