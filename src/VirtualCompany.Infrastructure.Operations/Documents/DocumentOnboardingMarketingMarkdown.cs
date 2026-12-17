using System.Text.RegularExpressions;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Documents;

// Reads explicitly labeled Markdown marketing drafts. The indexed version is the evidence.
internal static partial class DocumentOnboardingMarketingMarkdown
{
    internal const string Annotation = "onboardingMarketingMarkdown";

    internal static bool Matches(CompanyKnowledgeDocument doc) =>
        string.Equals(doc.FileExtension, ".md", StringComparison.OrdinalIgnoreCase) &&
        doc.ExtractedText is { } text &&
        text.Contains("## Market Strategy\n", StringComparison.OrdinalIgnoreCase) &&
        text.Contains("**Strategy title**", StringComparison.OrdinalIgnoreCase) &&
        text.Contains("**Executive summary**", StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<DocumentOnboardingClassifier.Field> Read(CompanyKnowledgeDocument doc,
        IReadOnlyList<CompanyKnowledgeChunk> chunks)
    {
        var records = new List<DocumentOnboardingClassifier.Field>();
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = Section.None;
        var fenced = false;
        foreach (var raw in doc.ExtractedText!.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }
            if (fenced) continue;

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                CompleteSection();
                section = line[3..].ToLowerInvariant() switch
                {
                    "market strategy" => Section.Strategy,
                    "segments" => Section.Segments,
                    "marketing objective and plan" => Section.ObjectivesAndPlans,
                    "campaign and content brief" => Section.CampaignsAndBriefs,
                    _ => Section.None
                };
            }
            else if (section == Section.Segments && line.StartsWith("### ", StringComparison.Ordinal))
            {
                CompleteSection();
            }
            else if (section is (Section.CampaignsAndBriefs or Section.Brief) &&
                line.StartsWith("**Content brief title**", StringComparison.OrdinalIgnoreCase))
            {
                CompleteSection();
                section = Section.Brief;
                AddLabels(line);
            }
            else if (section != Section.None)
            {
                AddLabels(line);
            }
        }
        CompleteSection();
        return records;

        void AddLabels(string line)
        {
            foreach (Match match in LabeledValue().Matches(line))
            {
                var name = match.Groups["label"].Value.Trim();
                var value = match.Groups["value"].Value.Trim();
                if (fields.TryGetValue(name, out var previous) && previous != value) fields[name] = "";
                else fields.TryAdd(name, value);
            }
        }

        void CompleteSection()
        {
            switch (section)
            {
                case Section.Strategy: Add("marketing_strategy", "Strategy title", "Executive summary", "Business context"); break;
                case Section.Segments: Add("marketing_segment", "Segment name", "Description", "Needs and jobs"); break;
                case Section.ObjectivesAndPlans:
                    Add("marketing_objective", "Objective name", "Metric and target");
                    Add("marketing_plan", "Plan name", "Plan outcome", "Objective name");
                    break;
                case Section.CampaignsAndBriefs: Add("marketing_campaign", "Campaign name", "Goal description", "Audience"); break;
                case Section.Brief: Add("marketing_brief", "Content brief title", "Key message", "Audience"); break;
            }
            fields.Clear();
        }

        void Add(string kind, string titleLabel, string valueLabel, string? detailLabel = null)
        {
            var name = fields.GetValueOrDefault(titleLabel);
            var value = fields.GetValueOrDefault(valueLabel);
            if (string.IsNullOrWhiteSpace(name) || name.Length > (kind == "marketing_campaign" ? 140 : 200) ||
                string.IsNullOrWhiteSpace(value)) return;
            var detail = detailLabel is null ? "" : fields.GetValueOrDefault(detailLabel) ?? "";
            var label = $"**{titleLabel}**";
            foreach (var chunk in chunks)
            {
                var start = chunk.Content.IndexOf(label, StringComparison.OrdinalIgnoreCase);
                while (start >= 0)
                {
                    var end = chunk.Content.IndexOf('\n', start);
                    if (end < 0) end = chunk.Content.Length;
                    var line = chunk.Content[start..end].TrimEnd();
                    var match = LabeledValue().Match(line);
                    if (match.Success && match.Groups["value"].Value.Trim() == name)
                    {
                        records.Add(new(chunk.Id, kind, name, value, detail, start, line.Length,
                            new Dictionary<string, string>(fields, StringComparer.OrdinalIgnoreCase)));
                        return;
                    }
                    start = chunk.Content.IndexOf(label, start + label.Length, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }

    private enum Section { None, Strategy, Segments, ObjectivesAndPlans, CampaignsAndBriefs, Brief }

    [GeneratedRegex(@"\*\*(?<label>[^*]+)\*\*\s*·\s*(?<value>.*?)(?=\s+\*\*[^*]+\*\*\s*·|$)", RegexOptions.CultureInvariant)]
    private static partial Regex LabeledValue();
}
