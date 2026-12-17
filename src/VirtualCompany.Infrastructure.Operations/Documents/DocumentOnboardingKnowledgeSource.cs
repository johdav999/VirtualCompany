using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Documents;

internal static class DocumentOnboardingKnowledgeSource
{
    internal const string Annotation = "onboardingDepartmentKnowledge";

    internal static bool Matches(CompanyKnowledgeDocument document) =>
        IsCatalog(document) || ReadQuestions(document).Take(3).Count() == 3;

    internal static IReadOnlyList<DocumentOnboardingClassifier.Field> Read(CompanyKnowledgeDocument document,
        IReadOnlyList<CompanyKnowledgeChunk> chunks)
    {
        if (IsCatalog(document))
        {
            var text = document.ExtractedText!;
            var name = text.Split('\n', 2)[0].TrimStart('#', ' ');
            var marker = name.LastIndexOf(" Product Catalog", StringComparison.OrdinalIgnoreCase);
            name = name[..marker].Trim();
            var firstHeading = text.IndexOf("## Product Overview\n", StringComparison.OrdinalIgnoreCase);
            var start = firstHeading + "## Product Overview\n".Length;
            var end = text.IndexOf("\n## ", start, StringComparison.Ordinal);
            var overview = (end < 0 ? text[start..] : text[start..end]).Trim();
            if (name.Length is 0 or > 200 || overview.Length is 0 or > 4000 ||
                !overview.Contains(name, StringComparison.OrdinalIgnoreCase)) return [];
            var field = Locate(chunks, "sales_product", name, overview, "## Product Overview");
            return field is null ? [] : [field];
        }

        var questions = ReadQuestions(document).ToArray();
        if (questions.Length < 3) return [];
        var results = new List<DocumentOnboardingClassifier.Field>();
        var faq = Locate(chunks, "support_faq", document.Title, "", questions[0].Name);
        if (faq is not null) results.Add(faq with { KnowledgeItems = questions });
        var first = questions[0];
        if (first.Name.StartsWith("What is ", StringComparison.OrdinalIgnoreCase))
        {
            var productName = first.Name["What is ".Length..].TrimEnd('?').Trim();
            if (productName.Length is > 0 and <= 200 && first.Value.StartsWith(productName, StringComparison.OrdinalIgnoreCase))
            {
                var product = Locate(chunks, "sales_product", productName, first.Value, first.Name);
                if (product is not null) results.Add(product);
            }
        }
        return results;
    }

    private static bool IsCatalog(CompanyKnowledgeDocument document) =>
        document.FileExtension.Equals(".md", StringComparison.OrdinalIgnoreCase) &&
        document.ExtractedText is { } text &&
        text.Split('\n', 2)[0].TrimEnd().EndsWith(" Product Catalog", StringComparison.OrdinalIgnoreCase) &&
        text.Contains("## Product Overview\n", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<DocumentOnboardingClassifier.KnowledgeItem> ReadQuestions(CompanyKnowledgeDocument document)
    {
        if (document.ExtractedText is not { } text ||
            !(document.Title.Contains("support", StringComparison.OrdinalIgnoreCase) ||
              document.Title.Contains("faq", StringComparison.OrdinalIgnoreCase))) yield break;

        var lines = text.Split('\n');
        for (var index = 0; index + 1 < lines.Length; index++)
        {
            var question = lines[index].Trim();
            if (!IsQuestion(question)) continue;
            var from = index + 1;
            while (from < lines.Length && string.IsNullOrWhiteSpace(lines[from])) from++;
            var to = from;
            while (to < lines.Length && !string.IsNullOrWhiteSpace(lines[to]) &&
                !IsQuestion(lines[to].Trim()) && !lines[to].TrimStart().StartsWith('#') &&
                !lines[to].TrimStart().StartsWith("Product references", StringComparison.OrdinalIgnoreCase)) to++;
            if (to == from) continue;
            var answer = string.Join('\n', lines[from..to]).Trim();
            if (answer.Length is > 0 and <= 12000)
                yield return new(question, answer);
            index = to - 1;
        }
    }

    private static bool IsQuestion(string line) => line.Length is >= 6 and <= 250 &&
        char.IsUpper(line[0]) && line.EndsWith('?');

    private static DocumentOnboardingClassifier.Field? Locate(IReadOnlyList<CompanyKnowledgeChunk> chunks,
        string kind, string name, string value, string anchor)
    {
        foreach (var chunk in chunks)
        {
            var start = chunk.Content.IndexOf(anchor, StringComparison.Ordinal);
            if (start >= 0) return new(chunk.Id, kind, name, value, "", start, anchor.Length);
        }
        return null;
    }
}
