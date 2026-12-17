using System.Text.Json;
using VirtualCompany.Application.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

internal static class MarketingOutcomeCoverage
{
    // A campaign, contact or reporting window can contain many outcomes.
    // Only an immutable source event or an individual transaction can identify one.
    internal static IReadOnlyList<MarketingAttributionDto> Classify(IEnumerable<MarketingAttributionDto> input)
    {
        var rows = input.Select(row => row with
        {
            OutcomeReference = Reference(row.SubjectType, row.SubjectId, row.EvidenceJson),
            Confidence = row.Classification == "configured_rule" ? null : row.Confidence
        }).ToArray();
        foreach (var group in rows.Select((row, index) => (row, index))
            .Where(item => item.row.OutcomeReference != null)
            .GroupBy(item => item.row.OutcomeReference, StringComparer.Ordinal))
        {
            var measured = group.Where(item => item.row.Classification is "observed" or "configured_rule").ToArray();
            var conflict = measured.Select(item => (item.row.Unit.Trim().ToUpperInvariant(), item.row.AttributedValue)).Distinct().Skip(1).Any();
            var primary = measured.OrderByDescending(item => item.row.Classification == "observed").ThenBy(item => item.row.Id).FirstOrDefault();
            foreach (var (row, index) in group)
            {
                var coverage = row.Classification is not ("observed" or "configured_rule") ? "estimate"
                    : conflict ? "conflicting" : index == primary.index ? "included" : "alternative";
                rows[index] = row with { OutcomeCoverage = coverage };
            }
        }
        return rows;
    }

    internal static string? Reference(string subjectType, Guid subjectId, string evidenceJson)
    {
        try
        {
            using var evidence = JsonDocument.Parse(evidenceJson);
            if (evidence.RootElement.ValueKind == JsonValueKind.Object &&
                evidence.RootElement.TryGetProperty("outcomeReference", out var reference) &&
                reference.ValueKind == JsonValueKind.String && reference.GetString()?.Trim() is { Length: > 0 and <= 240 } key)
                return key;
        }
        catch (JsonException) { /* Legacy records with free-form evidence remain available for review. */ }
        var type = subjectType.Trim().ToLowerInvariant();
        return type is "order" or "sale" or "deal" or "invoice" ? $"{type}:{subjectId:D}" : null;
    }
}
