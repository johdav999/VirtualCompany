using System.Text.RegularExpressions;

namespace VirtualCompany.Web.Components.Marketing;

/// <summary>Initial form choices inferred from explicit production instructions.</summary>
public static class MarketingVideoBriefSettings
{
    public static (int Duration, string Format) Read(string brief)
    {
        var text = brief.Replace("**", "");
        var production = Regex.Match(text, @"(?im)^\s*Production\s*:\s*(.+)$");
        var preferred = production.Success ? production.Groups[1].Value : text;
        return (Duration(preferred) ?? Duration(text) ?? 12,
            Format(preferred) ?? Format(text) ?? "portrait");
    }

    private static int? Duration(string text)
    {
        // Do not interpret scene time ranges (4–8s), decimals, or narration estimates as duration.
        text = Regex.Replace(text, @"(?im)^.*(?:estimated|approximately|narration is).*$(\r?\n)?", "");
        var values = Regex.Matches(text, @"(?i)(?<![\d.:–—-])\b(\d+)\s*[-–]?\s*(?:seconds?|secs?|s)\b")
            .Select(m => int.TryParse(m.Groups[1].Value, out var value) ? value : 0).Distinct().ToArray();
        return values.Length == 1 && values[0] is 6 or 12 or 20 or 30 ? values[0] : null;
    }

    private static string? Format(string text)
    {
        var values = Regex.Matches(text, @"(?i)\b(?:16\s*:\s*9|9\s*:\s*16|1\s*:\s*1|landscape|portrait|square)\b")
            .Select(m => Regex.Replace(m.Value.ToLowerInvariant(), @"\s", "") switch
            {
                "16:9" or "landscape" => "landscape",
                "9:16" or "portrait" => "portrait",
                _ => "square"
            }).Distinct().ToArray();
        return values.Length == 1 ? values[0] : null;
    }
}
