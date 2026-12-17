using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Companies;

internal static class WorkspaceNotificationPresentation
{
    // Resolve the authenticated reader, including delegates opening their own inbox.
    // The source is shared by recipients and remains in its original language in storage.
    internal static async Task<bool> IsSwedishAsync(VirtualCompanyDbContext db, Guid userId, CancellationToken ct)
    {
        var preference = await db.UserPreferences.AsNoTracking().Where(x => x.UserId == userId)
            .Select(x => x.UiCulture).SingleOrDefaultAsync(ct);
        var culture = preference ?? CultureInfo.CurrentUICulture.Name;
        return culture.Equals("sv", StringComparison.OrdinalIgnoreCase) || culture.StartsWith("sv-", StringComparison.OrdinalIgnoreCase);
    }

    internal static (string Title, string Body) ForInbox(CompanyNotification item, bool swedish)
    {
        if (!swedish) return (item.Title, item.Body);

        if (item.RelatedEntityType == "briefing_cadence_delivery")
        {
            if (item.DedupeKey.StartsWith("cadence-routing:", StringComparison.Ordinal) && item.Title == "Briefing absence routing needs attention" &&
                item.Body == "No currently eligible recipient is available. Review your briefing absence routing.")
                return ("Frånvarohanteringen för lägesrapporter behöver granskas",
                    "Ingen behörig mottagare är tillgänglig. Granska vem som ska få lägesrapporten vid frånvaro.");
            if (item.DedupeKey.StartsWith("cadence-delivery:", StringComparison.Ordinal) && item.Title is ("Urgent work escalation" or "Your scheduled briefing") &&
                item.Body == "Open your briefing to review current authorized work and source freshness.")
                return (item.Title == "Urgent work escalation"
                    ? "Brådskande arbete kräver åtgärd" : "Din schemalagda lägesrapport",
                    "Öppna lägesrapporten för att se aktuella uppgifter som du har åtkomst till och när underlaget uppdaterades.");
        }

        if (item.RelatedEntityType == "company_briefing" && item.DedupeKey.StartsWith("briefing-available:", StringComparison.Ordinal))
            return Briefing(item.Title, item.Body);

        if (item.RelatedEntityType == "accountant_collaboration")
        {
            if (item.DedupeKey.StartsWith("grant-approved:", StringComparison.Ordinal) && item.Title == "Accountant access activated" && item.Body == "Your explicit company engagement is now active.")
                return ("Redovisningskonsultens åtkomst har aktiverats", "Din behörighet till företagsuppdraget är nu aktiv.");
            if (item.DedupeKey.StartsWith("grant-revoked:", StringComparison.Ordinal) && item.Title == "Accountant access revoked" && item.Body == "Your company engagement access has been revoked.")
                return ("Redovisningskonsultens åtkomst har återkallats", "Din åtkomst till företagsuppdraget har återkallats.");
            if (item.DedupeKey.StartsWith("engagement-created:", StringComparison.Ordinal) && item.Title == "New review engagement")
                return ("Nytt granskningsuppdrag", item.Body);
            if (item.DedupeKey.StartsWith("evidence-request:", StringComparison.Ordinal) && item.Title == "Evidence requested")
                return ("Underlag har begärts", item.Body);
            if (item.DedupeKey.StartsWith("evidence-response:", StringComparison.Ordinal) && item.Title == "Evidence response received" && item.Body == "A response is ready for review.")
                return ("Svar på underlagsbegäran", "Ett svar finns att granska.");
            if (item.DedupeKey.StartsWith("grant-pending:", StringComparison.Ordinal) && item.Title == "Accountant access awaiting approval")
                return ("Redovisningskonsultens åtkomst väntar på godkännande",
                    item.Body.StartsWith("Access to ", StringComparison.Ordinal) && item.Body.EndsWith(" was invited and awaits approval.", StringComparison.Ordinal)
                        ? $"En inbjudan till {item.Body["Access to ".Length..^" was invited and awaits approval.".Length]} väntar på godkännande." : item.Body);
        }

        if (item.DedupeKey.StartsWith("approval-requested:", StringComparison.Ordinal) &&
            item.Title.EndsWith(" approval requested", StringComparison.Ordinal) &&
            item.Body.StartsWith("Review ", StringComparison.Ordinal) && item.Body.EndsWith('.'))
            return ($"Begäran om godkännande ({item.Title[..^" approval requested".Length]})", $"Granska {item.Body["Review ".Length..]}");

        return (item.Title, item.Body);
    }

    internal static (string Title, string Body) Briefing(string title, string body)
    {
        var localizedTitle = title.StartsWith("Daily briefing for ", StringComparison.Ordinal)
            ? "Daglig lägesrapport för " + title["Daily briefing for ".Length..]
            : title.StartsWith("Weekly executive summary for ", StringComparison.Ordinal)
                ? "Veckosammanfattning för " + title["Weekly executive summary for ".Length..] : title;
        if (localizedTitle == title || !body.StartsWith(title, StringComparison.Ordinal)) return (localizedTitle, body);

        // Only translate the known report structure. Item text and the narrative are authored content.
        var lines = body.ReplaceLineEndings("\n").Split('\n');
        if (lines[0] != title) return (localizedTitle, body);
        lines[0] = localizedTitle;
        if (lines.Length > 1 && lines[1].StartsWith("Period: ", StringComparison.Ordinal))
            lines[1] = lines[1].Replace(" to ", " till ", StringComparison.Ordinal);
        (string English, string Swedish)[] headings =
        [
            ("Approvals", "Godkännanden"), ("KPI highlights", "Viktiga nyckeltal"), ("Alerts", "Varningar"),
            ("Anomalies", "Avvikelser"), ("Agent and workflow updates", "Uppdateringar om agenter och arbetsflöden")
        ];
        var position = 2;
        foreach (var (english, swedish) in headings)
        {
            if (position + 1 >= lines.Length || lines[position] != "" || lines[position + 1] != english) break;
            lines[++position] = swedish;
            position++;
            if (position < lines.Length && lines[position] == "- No notable items.") lines[position] = "- Inga särskilda händelser.";
            while (position < lines.Length && lines[position].StartsWith("- ", StringComparison.Ordinal)) position++;
        }
        return (localizedTitle, string.Join(Environment.NewLine, lines));
    }

    internal static string? CadenceReason(string? reason, bool swedish) => !swedish ? reason : reason switch
    {
        "No eligible delegate or fallback. Accountable owner must revise absence routing." => "Det finns ingen behörig ersättare eller reservmottagare. Den ansvariga måste ändra frånvaroinställningarna.",
        "Owner is no longer eligible or delivery is disabled." => "Den ansvariga saknar behörighet eller leveransen är avstängd.",
        "No content change since the preceding briefing." => "Innehållet har inte ändrats sedan föregående lägesrapport.",
        "Reconciled existing idempotent notification." => "Den tidigare levererade aviseringen har stämts av.",
        "Owner access changed or delivery disabled before dispatch." => "Den ansvarigas behörighet ändrades eller leveransen stängdes av före utskicket.",
        "Delivery window closed before dispatch. The next permitted schedule remains active." => "Tiden för leverans löpte ut före utskicket. Nästa schemalagda leverans är fortfarande aktiv.",
        "No content change at delivery." => "Innehållet var oförändrat vid leverans.",
        "Delivery outcome uncertain. Reconcile the idempotent notification before retry." => "Leveransresultatet är osäkert. Stäm av den tidigare aviseringen innan du försöker igen.",
        "Delivery failed. The existing outbox applies bounded retry." => "Leveransen misslyckades. Leveranskön gör ett begränsat antal nya försök.",
        _ => reason
    };
}
