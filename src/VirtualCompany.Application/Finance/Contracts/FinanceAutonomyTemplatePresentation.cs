using System.Globalization;
using System.Resources;

namespace VirtualCompany.Application.Finance;

public static class FinanceAutonomyTemplatePresentation
{
    private static readonly ResourceManager Resources = new(typeof(FinanceAutonomyTemplatePresentation));
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly CultureInfo Swedish = CultureInfo.GetCultureInfo("sv-SE");

    public static string Message(string key, params object?[] values) =>
        string.Format(CultureInfo.CurrentUICulture,
            Resources.GetString(key, CultureInfo.CurrentUICulture) ?? throw new MissingManifestResourceException(key), values);

    internal static string Get(string code, string field, CultureInfo? culture = null) =>
        Resources.GetString(code + "_" + field, culture ?? CultureInfo.InvariantCulture)
        ?? throw new MissingManifestResourceException($"Missing Finance workflow text for {code}/{field}.");

    internal static string[] Lines(string code, string field, CultureInfo? culture = null) =>
        Get(code, field, culture).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static FinanceAutonomyLocalizedText Text(string code, string field) =>
        new(Get(code, field), Get(code, field, Swedish)) { Es = Get(code, field, Spanish), Fr = Get(code, field, French) };

    public static FinanceAutonomyWorkflowTemplate ForCulture(FinanceAutonomyWorkflowTemplate template, CultureInfo culture)
    {
        var language = culture.TwoLetterISOLanguageName;
        if (language is not ("es" or "fr" or "sv")) return template;
        var resourceCulture = language switch { "es" => Spanish, "fr" => French, _ => Swedish };
        FinanceAutonomyLocalizedText Select(FinanceAutonomyLocalizedText text) => text with { Value = text.ForLanguage(language) };
        return template with
        {
            Name = Select(template.Name),
            Description = Select(template.Description),
            TaskTitle = Select(template.TaskTitle),
            NextHumanAction = Select(template.NextHumanAction),
            StopConditions = Lines(template.Code, "StopConditions", resourceCulture),
            ExpectedTasksOrDrafts = Lines(template.Code, "ExpectedTasks", resourceCulture),
            ApprovalBehavior = Get(template.Code, "Approval", resourceCulture)
        };
    }
}
