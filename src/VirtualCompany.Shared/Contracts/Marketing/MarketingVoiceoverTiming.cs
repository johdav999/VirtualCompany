using System.Text.RegularExpressions;

namespace VirtualCompany.Shared.Contracts.Marketing;

// Conservative, cost-free estimate matching the renderer's default narration word budget.
// Actual synthesized speech still requires the renderer's measured-audio validation.
public static class MarketingVoiceoverTiming
{
    public static int WordCount(string? script) => Regex.Matches(script ?? "", @"\S+").Count;
    public static int WordBudget(int seconds) => Math.Max(1, (int)Math.Floor((seconds - 0.4) * 2.2));
    public static int EstimatedSeconds(string? script) => (int)Math.Ceiling(WordCount(script) / 2.2 + 0.4);
    public static string? Validate(string? script, int seconds)
    {
        var words = WordCount(script);
        if (words < 2) return "Enter and review a spoken script of at least two words so timing can be checked before paid production.";
        return words > WordBudget(seconds)
            ? $"Voice-over has {words} words, estimated at {EstimatedSeconds(script)} seconds. A {seconds}-second video allows about {WordBudget(seconds)} words. Shorten the script or increase duration before starting paid production. Actual voice timing may vary."
            : null;
    }
}
