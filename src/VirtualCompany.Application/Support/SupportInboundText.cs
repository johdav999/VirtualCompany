using System.Net;
using System.Text.RegularExpressions;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Enums;
namespace VirtualCompany.Application.Support;

public static partial class SupportInboundText
{
    public static string? Thread(MailboxProvider provider, MailboxInboundMessage message)
    {
        if (provider != MailboxProvider.StandardEmail || message.ProviderThreadId != message.ProviderMessageId)
            return message.ProviderThreadId;
        // IMAP transport IDs locate individual messages. RFC references identify the conversation.
        var root = message.Headers.FirstOrDefault(h => h.Key.Equals("References", StringComparison.OrdinalIgnoreCase)).Value;
        if (string.IsNullOrWhiteSpace(root))
            root = message.Headers.FirstOrDefault(h => h.Key.Equals("In-Reply-To", StringComparison.OrdinalIgnoreCase)).Value ?? message.InternetMessageId;
        var first = root?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim('<', '>');
        return string.IsNullOrWhiteSpace(first) ? message.ProviderThreadId :
            "rfc:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(first)));
    }

    public static string Body(MailboxInboundMessage message)
    {
        if (!string.IsNullOrWhiteSpace(message.PlainTextBody)) return message.PlainTextBody;
        if (message.HtmlBody is { Length: > 0 } html)
        {
            var text = WebUtility.HtmlDecode(HtmlTag().Replace(html, " ")).Trim();
            if (text.Length != 0) return text;
        }
        return message.Subject ?? "Support";
    }

    [GeneratedRegex(@"<[^>]*>", RegexOptions.NonBacktracking)]
    private static partial Regex HtmlTag();
}
