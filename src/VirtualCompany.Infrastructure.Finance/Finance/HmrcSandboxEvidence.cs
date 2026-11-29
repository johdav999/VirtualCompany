using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VirtualCompany.Application.Finance;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Infrastructure.Finance;

public static class HmrcSandboxEvidence
{
    private static readonly string[] Fields = ["vatDueSales", "vatDueAcquisitions", "totalVatDue", "vatReclaimedCurrPeriod", "netVatDue", "totalValueSalesExVAT", "totalValuePurchasesExVAT", "totalValueGoodsSuppliedExVAT", "totalAcquisitionsExVAT"];
    public const string Declaration = "I have reviewed these nine boxes and confirm that they are correct and complete for this sandbox test. This does not file a live VAT return.";
    public static string Payload(VatReturnDto value, string periodKey)
    {
        if (!Regex.IsMatch(periodKey ?? "", "^[A-Za-z0-9#]{4}$") || value.Currency != "GBP" || value.IsStale || value.IsSuperseded || value.Status != "calculated"
            || string.IsNullOrWhiteSpace(value.InputHash) || value.Issues.Any(x => x.IsBlocking) || value.Boxes.Count != 9)
            throw Error("hmrc_return_not_ready", "Select a current, clean GBP draft VAT return and an open sandbox obligation.");
        var payload = new Dictionary<string, object> { ["periodKey"] = periodKey! };
        var amounts = new decimal[9];
        for (var i = 0; i < 9; i++)
        {
            var boxes = value.Boxes.Where(x => x.BoxCode == (i + 1).ToString(CultureInfo.InvariantCulture)).ToArray();
            if (boxes.Length != 1 || boxes[0].FilingAmountWithPence is not decimal amount
                || Math.Abs(amount) > (i < 5 ? 9999999999999.99m : 9999999999999m) || decimal.Round(amount, i < 5 ? 2 : 0) != amount)
                throw Error("hmrc_box_invalid", "The draft must contain nine valid UK filing amounts.");
            amounts[i] = amount; payload[Fields[i]] = amount;
        }
        if (amounts[1] != 0 || amounts[7] != 0 || amounts[8] != 0 || amounts[2] != amounts[0] + amounts[1] || amounts[4] != Math.Abs(amounts[2] - amounts[3]))
            throw Error("hmrc_box_totals_invalid", "VAT box totals do not match the supported domestic scope.");
        payload["finalised"] = true;
        return JsonSerializer.Serialize(payload);
    }
    public static bool Matches(string submitted, string retrieved)
    {
        using var a = JsonDocument.Parse(submitted); using var b = JsonDocument.Parse(retrieved);
        return b.RootElement.TryGetProperty("periodKey", out var key) && key.GetString() == a.RootElement.GetProperty("periodKey").GetString()
            && Fields.All(f => b.RootElement.TryGetProperty(f, out var n) && n.TryGetDecimal(out var v) && v == a.RootElement.GetProperty(f).GetDecimal());
    }
    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    public static Dictionary<string,string> Headers(HmrcBrowserEvidence b, Guid actor, HmrcSandboxOptions options, DateTime now)
    {
        if (!Guid.TryParse(b.DeviceId, out _) || string.IsNullOrWhiteSpace(b.UserAgent) || b.UserAgent.Length > 1024 || b.UserAgent.Any(char.IsControl)
            || !Regex.IsMatch(b.Timezone ?? "", "^UTC[+-][0-9]{2}:[0-9]{2}$") || b.ScreenWidth <= 0 || b.ScreenHeight <= 0
            || b.WindowWidth <= 0 || b.WindowHeight <= 0 || b.ScalingFactor <= 0 || b.ColourDepth <= 0
            || b.CapturedUtc < now.AddMinutes(-5) || b.CapturedUtc > now.AddMinutes(1))
            throw Error("hmrc_browser_evidence_required", "Refresh this page in your browser to collect current HMRC fraud-prevention evidence.");
        var headers = new Dictionary<string,string>
        {
            ["Gov-Client-Connection-Method"] = "WEB_APP_VIA_SERVER",
            ["Gov-Client-Browser-JS-User-Agent"] = b.UserAgent,
            ["Gov-Client-Device-ID"] = b.DeviceId,
            ["Gov-Client-Timezone"] = b.Timezone,
            ["Gov-Client-User-IDs"] = "VirtualCompany=" + actor.ToString("D"),
            ["Gov-Client-Screens"] = FormattableString.Invariant($"width={b.ScreenWidth}&height={b.ScreenHeight}&scaling-factor={b.ScalingFactor}&colour-depth={b.ColourDepth}"),
            ["Gov-Client-Window-Size"] = FormattableString.Invariant($"width={b.WindowWidth}&height={b.WindowHeight}"),
            ["Gov-Vendor-Product-Name"] = "Virtual%20Company",
            ["Gov-Vendor-Version"] = "VirtualCompany=" + Uri.EscapeDataString(options.VendorVersion)
        };
        // Private/local connections have no observable public endpoint. Omit unavailable values; never invent an IP, port, MFA event or licence.
        if (PublicIp(b.PublicIp))
        {
            headers["Gov-Client-Public-IP"] = b.PublicIp!;
            headers["Gov-Client-Public-IP-Timestamp"] = b.CapturedUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            if (b.PublicPort is > 0 and <= 65535) headers["Gov-Client-Public-Port"] = b.PublicPort.Value.ToString(CultureInfo.InvariantCulture);
        }
        if (PublicIp(options.VendorPublicIp))
        {
            headers["Gov-Vendor-Public-IP"] = options.VendorPublicIp!;
            if (PublicIp(b.PublicIp)) headers["Gov-Vendor-Forwarded"] = $"by={Uri.EscapeDataString(options.VendorPublicIp!)}&for={Uri.EscapeDataString(b.PublicIp!)}";
        }
        return headers;
    }
    private static bool PublicIp(string? value)
    {
        if (!IPAddress.TryParse(value, out var ip) || IPAddress.IsLoopback(ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var bytes = ip.GetAddressBytes();
        return bytes.Length == 4 ? bytes[0] != 10 && bytes[0] != 127 && !(bytes[0] == 192 && bytes[1] == 168)
            && !(bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) && !(bytes[0] == 169 && bytes[1] == 254)
            : !ip.IsIPv6LinkLocal && !ip.IsIPv6SiteLocal && (bytes[0] & 0xfe) != 0xfc;
    }
    private static VatReturnOperationException Error(string code, string message) => new(code, message);
}
