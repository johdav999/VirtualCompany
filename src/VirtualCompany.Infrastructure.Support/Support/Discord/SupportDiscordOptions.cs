namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportDiscordOptions
{
    public const string SectionName = "SupportDiscord";
    public bool Enabled { get; set; }
    public string ApplicationId { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string BotToken { get; set; } = "";
    public string RedirectUri { get; set; } = "";
    public string WebBaseUrl { get; set; } = "";
    public bool Configured => Enabled && DiscordSupportIds.Valid(ApplicationId) && PublicKey.Length == 64 &&
        PublicKey.All(Uri.IsHexDigit) && !string.IsNullOrWhiteSpace(ClientSecret) && !string.IsNullOrWhiteSpace(BotToken) &&
        SafeUri(RedirectUri) && SafeUri(WebBaseUrl);
    private static bool SafeUri(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        string.IsNullOrEmpty(uri.UserInfo) && (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback);
}

internal static class DiscordSupportIds
{
    private const long DiscordEpochMilliseconds = 1420070400000;
    public static string EndOfMillisecond(DateTimeOffset time) =>
        (((ulong)(time.ToUnixTimeMilliseconds() - DiscordEpochMilliseconds) << 22) | ((1UL << 22) - 1)).ToString(System.Globalization.CultureInfo.InvariantCulture);
    public static bool Valid(string? id) => id is { Length: >= 1 and <= 20 } && id.All(char.IsAsciiDigit) && ulong.TryParse(id, out var n) && n > 0;
    public static string Require(string? id) => Valid(id) ? id! : throw new VirtualCompany.Application.Support.SupportDiscordException("discord_invalid_id", "Choose a valid Discord server, channel and staff role.");
    public static string Hash(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
}
