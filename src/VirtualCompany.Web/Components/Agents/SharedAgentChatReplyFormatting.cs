using System.Globalization;
using System.Text.RegularExpressions;

namespace VirtualCompany.Web.Components.Agents;

internal enum ChatReplyBlockKind { Paragraph, Heading, OrderedList, UnorderedList, Code }
internal enum ChatReplyTokenKind { Text, Strong, Emphasis, Code, Link }

internal sealed record ChatReplyLine(string Text, int? Number = null);

internal sealed record ChatReplyBlock(ChatReplyBlockKind Kind, List<ChatReplyLine> Lines)
{
    public string Text => string.Join("\n", Lines.Select(line => line.Text));
}

internal sealed record ChatReplyToken(ChatReplyTokenKind Kind, string Text, string? Href = null);

internal static partial class SharedAgentChatReplyFormatting
{
    private const int MaxInlineFormattingLength = 16_384;

    // Chat text is untrusted. Parse a small formatting vocabulary and let Razor
    // encode each token. Unknown syntax stays visible as text.
    public static IReadOnlyList<ChatReplyBlock> Parse(string body)
    {
        var blocks = new List<ChatReplyBlock>();
        ChatReplyBlock? fence = null;
        var canContinueParagraph = false;
        foreach (var rawLine in body.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (fence is not null)
            {
                if (line == "```")
                    fence = null;
                else
                    fence.Lines.Add(new(rawLine));
                continue;
            }

            if (line.Length == 0)
            {
                canContinueParagraph = false;
                continue;
            }

            if (CodeFence().IsMatch(line))
            {
                fence = new(ChatReplyBlockKind.Code, []);
                blocks.Add(fence);
                canContinueParagraph = false;
                continue;
            }

            var marker = BlockMarker().Match(line);
            var kind = ChatReplyBlockKind.Paragraph;
            ChatReplyLine content = new(line);
            if (marker.Success)
            {
                kind = marker.Groups["heading"].Success ? ChatReplyBlockKind.Heading
                    : marker.Groups["number"].Success ? ChatReplyBlockKind.OrderedList
                    : ChatReplyBlockKind.UnorderedList;
                int? number = kind == ChatReplyBlockKind.OrderedList
                    ? int.Parse(marker.Groups["number"].ValueSpan, CultureInfo.InvariantCulture)
                    : null;
                content = new(marker.Groups["text"].Value, number);
            }

            var prior = blocks.Count == 0 ? null : blocks[^1];
            var canJoinPrior = kind is ChatReplyBlockKind.OrderedList or ChatReplyBlockKind.UnorderedList
                || kind == ChatReplyBlockKind.Paragraph && canContinueParagraph;
            if (canJoinPrior && prior?.Kind == kind)
                prior.Lines.Add(content);
            else
                blocks.Add(new(kind, [content]));
            canContinueParagraph = kind == ChatReplyBlockKind.Paragraph;
        }
        return blocks;
    }

    public static IEnumerable<ChatReplyToken> Inline(string text)
    {
        if (text.Length > MaxInlineFormattingLength)
        {
            yield return new(ChatReplyTokenKind.Text, text);
            yield break;
        }

        var index = 0;
        foreach (Match match in InlineMarker().Matches(text))
        {
            if (match.Index > index)
                yield return new(ChatReplyTokenKind.Text, text[index..match.Index]);

            if (match.Groups["code"].Success)
                yield return new(ChatReplyTokenKind.Code, match.Groups["code"].Value);
            else if (match.Groups["strong"].Success)
                yield return new(ChatReplyTokenKind.Strong, match.Groups["strong"].Value);
            else if (match.Groups["em"].Success)
                yield return new(ChatReplyTokenKind.Emphasis, match.Groups["em"].Value);
            else if (LocalHref(match.Groups["href"].Value) is { } href)
                yield return new(ChatReplyTokenKind.Link, match.Groups["label"].Value, href);
            else
                yield return new(ChatReplyTokenKind.Text, match.Value);

            index = match.Index + match.Length;
        }
        if (index < text.Length)
            yield return new(ChatReplyTokenKind.Text, text[index..]);
    }

    private static string? LocalHref(string href) =>
        href.StartsWith('/') && !href.StartsWith("//", StringComparison.Ordinal) &&
        !href.Contains('\\') && !href.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
            ? href : null;

    [GeneratedRegex(@"^```[\w.+#-]*$")]
    private static partial Regex CodeFence();

    [GeneratedRegex(@"^(?:(?<heading>#{1,6})|[-+*•]|(?<number>[0-9]{1,9})\\?[.)])[ \t]+(?<text>\S.*)$")]
    private static partial Regex BlockMarker();

    [GeneratedRegex("""
        (?<!\\) ` (?<code>[^`\r\n]+) `
        | (?<![\\*\w]) \*\* (?![\s*]) (?<strong>[^*\r\n]+?) (?<!\s) \*\*
        | (?<![\\_\w]) __ (?![\s_]) (?<strong>[^_\r\n]+?) (?<!\s) __
        | (?<![\\*_\w]) (?<italic>[*_]) (?![\s*_]) (?<em>[^*_\r\n]+?) (?<!\s) \k<italic> (?![*_\w])
        | (?<![!\\]) \[ (?<label>[^\[\]\r\n]+) \] \( (?<href>[^()\s]+) \)
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex InlineMarker();
}
