using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class XeroAccountingReadClient(HttpClient http)
{
    private const int PageSize = 100;
    private const int MaxPages = 250;
    private const string ApiRoot = "https://api.xero.com/api.xro/2.0/";

    internal async Task<byte[]> GetInvoicePdfAsync(XeroSession session, Guid invoiceId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiRoot}Invoices/{invoiceId:D}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Headers.Add("xero-tenant-id", session.TenantId.ToString("D"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/pdf"));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var pdf = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await CustomerInvoicePdf.ReadAsync(pdf, cancellationToken);
    }

    internal async Task<XeroAccountingSnapshot> ReadAsync(XeroSession session, DateOnly asOf, CancellationToken ct)
    {
        var invoices = new List<XeroReceivable>();
        var seen = new HashSet<Guid>();
        var excluded = 0;
        int? itemCount = null;
        for (var page = 1; ; page++)
        {
            if (page > MaxPages) throw new InvalidDataException("Xero returned more invoices than one sync can process.");
            var path = $"Invoices?where=Type%3D%3D%22ACCREC%22&Statuses=AUTHORISED,PAID,VOIDED&order=InvoiceID%20ASC&summaryOnly=true&pageSize={PageSize}&page={page}";
            using var response = await GetAsync(session, path, ct);
            var rows = response.RootElement.GetProperty("Invoices");
            var count = rows.GetArrayLength();
            if (count > PageSize) throw InvalidResponse();
            foreach (var row in rows.EnumerateArray())
            {
                var id = RequiredGuid(row, "InvoiceID");
                if (!seen.Add(id) || Required(row, "Type") != "ACCREC") throw InvalidResponse();
                if (Required(row, "CurrencyCode") != "GBP") { excluded++; continue; }
                invoices.Add(ReadInvoice(row, id));
            }
            if (response.RootElement.TryGetProperty("pagination", out var meta) || response.RootElement.TryGetProperty("Pagination", out meta))
            {
                var total = meta.GetProperty("itemCount").GetInt32();
                if (meta.GetProperty("page").GetInt32() != page || meta.GetProperty("pageSize").GetInt32() != PageSize ||
                    total < 0 || (itemCount.HasValue && itemCount != total) || seen.Count > total ||
                    (seen.Count < total && count < PageSize)) throw InvalidResponse();
                itemCount = total;
                if (seen.Count == total) break;
            }
            else if (count < PageSize)
            {
                if (itemCount.HasValue && seen.Count != itemCount) throw InvalidResponse();
                break;
            }
        }

        using var chart = await GetAsync(session, "Accounts?where=Type%3D%3D%22BANK%22", ct);
        var currencies = new Dictionary<Guid, string>();
        foreach (var account in chart.RootElement.GetProperty("Accounts").EnumerateArray())
        {
            if (Required(account, "Type") != "BANK" ||
                !currencies.TryAdd(RequiredGuid(account, "AccountID"), Required(account, "CurrencyCode"))) throw InvalidResponse();
        }
        var date = asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var report = await GetAsync(session, $"Reports/BankSummary?fromDate={date}&toDate={date}", ct);
        var balances = ReadBalances(report.RootElement, currencies, out var nonGbpAccounts);
        return new XeroAccountingSnapshot(invoices, balances, excluded, nonGbpAccounts);
    }

    private async Task<JsonDocument> GetAsync(XeroSession session, string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiRoot + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Headers.Add("xero-tenant-id", session.TenantId.ToString("D"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("Xero did not return the requested accounting data.", null, response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static XeroReceivable ReadInvoice(JsonElement row, Guid id)
    {
        var status = Required(row, "Status");
        var total = Money(row.GetProperty("Total"));
        var due = Money(row.GetProperty("AmountDue"));
        var paid = Money(row.GetProperty("AmountPaid"));
        var credited = Money(row.GetProperty("AmountCredited"));
        if (status is not ("AUTHORISED" or "PAID" or "VOIDED") || total < 0m || due < 0m || due > total ||
            paid < 0m || credited < 0m || (status == "PAID" && due != 0m) ||
            (status != "VOIDED" && total != due + paid + credited)) throw InvalidResponse();
        var contact = row.GetProperty("Contact");
        var number = Required(row, "InvoiceNumber");
        var name = Required(contact, "Name");
        if (number.Length > 64 || name.Length > 160) throw InvalidResponse();
        return new XeroReceivable(id, number, RequiredGuid(contact, "ContactID"), name, Date(row, "Date"), Date(row, "DueDate"),
            status, total, due, credited);
    }

    private static IReadOnlyList<XeroBankBalance> ReadBalances(JsonElement body, Dictionary<Guid, string> currencies, out int excluded)
    {
        excluded = 0;
        var reports = body.GetProperty("Reports");
        if (reports.GetArrayLength() != 1 || Required(reports[0], "ReportType") != "BankSummary") throw InvalidResponse();
        var rows = reports[0].GetProperty("Rows");
        var header = rows.EnumerateArray().Single(r => Required(r, "RowType") == "Header");
        var columns = header.GetProperty("Cells").EnumerateArray().Select(c => Required(c, "Value")).ToList();
        var close = columns.IndexOf("Closing Balance");
        if (close < 1) throw InvalidResponse();
        var balances = new List<XeroBankBalance>();
        var seen = new HashSet<Guid>();
        var sections = rows.EnumerateArray().Where(r => Required(r, "RowType") == "Section").ToList();
        if (sections.Count == 0) throw InvalidResponse();
        foreach (var section in sections)
        foreach (var row in section.GetProperty("Rows").EnumerateArray())
        {
            var kind = Required(row, "RowType");
            if (kind == "SummaryRow") continue;
            if (kind != "Row") throw InvalidResponse();
            var cells = row.GetProperty("Cells");
            if (cells.GetArrayLength() != columns.Count) throw InvalidResponse();
            var attribute = cells[0].GetProperty("Attributes").EnumerateArray().Single(a =>
                string.Equals(Required(a, "Id"), "accountID", StringComparison.OrdinalIgnoreCase));
            var id = RequiredGuid(attribute, "Value");
            if (!seen.Add(id) || !currencies.TryGetValue(id, out var currency)) throw InvalidResponse();
            if (currency != "GBP") { excluded++; continue; }
            var name = Required(cells[0], "Value");
            var amount = Money(cells[close].GetProperty("Value"));
            balances.Add(new XeroBankBalance(id, name, amount));
        }
        return balances;
    }

    private static DateTime Date(JsonElement row, string key)
    {
        var value = row.TryGetProperty(key + "String", out var iso) ? iso.GetString() : Required(row, key);
        if (DateTime.TryParseExact(value, ["yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
        if (value is not null && value.StartsWith("/Date(", StringComparison.Ordinal) && value.EndsWith(")/", StringComparison.Ordinal))
        {
            var ms = value[6..^2];
            var offset = ms.IndexOfAny(['+', '-'], 1);
            if (offset > 0) ms = ms[..offset];
            if (long.TryParse(ms, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var time))
                return DateTimeOffset.FromUnixTimeMilliseconds(time).UtcDateTime.Date;
        }
        throw InvalidResponse();
    }

    private static decimal Money(JsonElement value)
    {
        decimal amount;
        if (value.ValueKind == JsonValueKind.Number) amount = value.GetDecimal();
        else if (!decimal.TryParse(value.GetString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                     CultureInfo.InvariantCulture, out amount)) throw InvalidResponse();
        return decimal.Round(amount, 2) == amount && Math.Abs(amount) < 10000000000000000m ? amount : throw InvalidResponse();
    }

    private static string Required(JsonElement row, string name) =>
        row.GetProperty(name).GetString()?.Trim() is { Length: > 0 } value ? value : throw InvalidResponse();
    private static Guid RequiredGuid(JsonElement row, string key) =>
        Guid.TryParse(Required(row, key), out var id) && id != Guid.Empty ? id : throw InvalidResponse();
    private static InvalidDataException InvalidResponse() => new("Xero returned incomplete or inconsistent accounting data.");
}

internal sealed record XeroReceivable(Guid Id, string Number, Guid ContactId, string Contact, DateTime Issued, DateTime Due,
    string Status, decimal Total, decimal AmountDue, decimal Credited);
internal sealed record XeroBankBalance(Guid Id, string Name, decimal Amount);
internal sealed record XeroAccountingSnapshot(IReadOnlyList<XeroReceivable> Invoices, IReadOnlyList<XeroBankBalance> Balances,
    int ExcludedInvoices, int ExcludedBanks);
