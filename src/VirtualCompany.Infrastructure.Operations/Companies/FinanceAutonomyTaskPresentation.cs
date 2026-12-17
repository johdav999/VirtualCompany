using System.Globalization;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Companies;

internal static class FinanceAutonomyTaskPresentation
{
    internal static string Title(WorkTask task)
    {
        var template = Template(task);
        return template is not null && task.Title == template.TaskTitle.En
            ? Text(task, "localizedTitle", template.TaskTitle)
            : task.Title;
    }

    internal static string? CreationReason(WorkTask task) =>
        Template(task) is not null &&
        task.CreationReason == "A reviewed low-risk Finance workflow found evidence that requires human review."
            ? FinanceAutonomyTemplatePresentation.Message("CreationReason")
            : task.CreationReason;

    internal static string? Description(WorkTask task)
    {
        var template = Template(task);
        return template is not null && task.Description == template.Description.En
            ? Text(task, "localizedDescription", template.Description)
            : task.Description;
    }

    internal static Dictionary<string, JsonNode?> Input(WorkTask task, Dictionary<string, JsonNode?> copy)
    {
        var template = Template(task);
        if (template is not null && Read(task, "nextHumanAction") == template.NextHumanAction.En)
            copy["nextHumanAction"] = JsonValue.Create(Text(task, "nextHumanAction", template.NextHumanAction));
        return copy;
    }

    private static FinanceAutonomyWorkflowTemplate? Template(WorkTask task)
    {
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is not ("es" or "fr" or "sv") ||
            task.TriggerSource != "finance_autonomy_workflow_template") return null;
        var template = FinanceAutonomyWorkflowTemplateCatalogue.Find(Read(task, "templateCode"));
        return template is not null && task.Type == "finance.autonomy.workflow." + template.Code &&
            Read(task, "templateVersion") == template.Version ? template : null;
    }

    private static string Text(WorkTask task, string field, FinanceAutonomyLocalizedText text)
    {
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        var saved = Read(task, field + (language switch { "es" => "Es", "fr" => "Fr", _ => "Sv" }));
        return string.IsNullOrWhiteSpace(saved) ? text.ForLanguage(language) : saved;
    }

    private static string? Read(WorkTask task, string key) =>
        task.InputPayload.TryGetValue(key, out var node) && node is JsonValue value &&
        value.TryGetValue<string>(out var text) ? text : null;
}
