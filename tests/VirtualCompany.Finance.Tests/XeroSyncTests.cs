using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Finance.Tests;

public sealed class XeroSyncTests
{
    private static readonly DateTime Start = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Reads_all_pages_and_the_report_closing_column_using_bound_tenant_and_currency()
    {
        var session = new XeroSession(Guid.NewGuid(), Guid.NewGuid(), "fixture");
        var bank = Guid.NewGuid();
        var foreignBank = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var pages = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https", request.RequestUri!.Scheme);
            Assert.Equal("api.xero.com", request.RequestUri.Host);
            Assert.Equal(session.TenantId.ToString(), request.Headers.GetValues("xero-tenant-id").Single());
            Assert.Equal("Bearer fixture", request.Headers.Authorization?.ToString());
            if (request.RequestUri.AbsolutePath.EndsWith("/Invoices"))
            {
                pages++;
                var count = pages == 1 ? 100 : 1;
                Assert.Contains($"page={pages}", request.RequestUri.Query);
                var invoices = Enumerable.Range(0, count).Select(i => new
                {
                    InvoiceID = Guid.NewGuid(), Type = "ACCREC", CurrencyCode = pages == 2 ? "EUR" : "GBP",
                    InvoiceNumber = $"INV-{i}", Contact = new { ContactID = customer, Name = "Client" },
                    DateString = "2026-10-01T00:00:00", DueDate = "/Date(1793404800000+0000)/", Status = "AUTHORISED",
                    Total = 100, AmountPaid = 20, AmountCredited = 10, AmountDue = 70
                });
                return Ok(new { Invoices = invoices, pagination = new { page = pages, pageSize = 100, itemCount = 101 } });
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/Accounts"))
                return Ok(new { Accounts = new[] { new { AccountID = bank, Type = "BANK", CurrencyCode = "GBP" },
                    new { AccountID = foreignBank, Type = "BANK", CurrencyCode = "EUR" } } });
            Assert.Contains("toDate=2026-12-01", request.RequestUri.Query);
            object BankRow(Guid id, string name, string close) => new
            {
                RowType = "Row", Cells = new object[] { new { Value = name, Attributes = new[] { new { Id = "accountID", Value = id } } },
                    new { Value = close }, new { Value = "40.00" } }
            };
            return Ok(new { Reports = new[] { new { ReportType = "BankSummary", Rows = new object[] {
                new { RowType = "Header", Cells = new[] { new { Value = "Bank Accounts" }, new { Value = "Closing Balance" }, new { Value = "Opening Balance" } } },
                new { RowType = "Section", Rows = new[] { BankRow(bank, "Operating", "-12.75"), BankRow(foreignBank, "EUR", "9.50"), new { RowType = "SummaryRow" } } }
            } } } });
        }));
        var result = await new XeroAccountingReadClient(http).ReadAsync(session, DateOnly.FromDateTime(Start), default);
        Assert.Equal(2, pages);
        Assert.Equal(100, result.Invoices.Count);
        Assert.Equal(70m, result.Invoices[0].AmountDue);
        Assert.Equal(1, result.ExcludedInvoices);
        Assert.Equal(1, result.ExcludedBanks);
        Assert.Equal(-12.75m, Assert.Single(result.Balances).Amount);
    }

    [Fact]
    public async Task Rejects_truncated_pages_without_advancing_to_cash()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.EndsWith("/Invoices", request.RequestUri!.AbsolutePath);
            return Ok(new { Invoices = Array.Empty<object>(), pagination = new { page = 1, pageSize = 100, itemCount = 7 } });
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => new XeroAccountingReadClient(http).ReadAsync(
            new(Guid.NewGuid(), Guid.NewGuid(), "fixture"), DateOnly.FromDateTime(Start), default));
    }

    [Fact]
    public async Task Repeat_import_and_observed_settlements_preserve_invoice_identity_bank_history_and_tenant_boundaries()
    {
        await using var sql = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await sql.OpenAsync();
        var company = Guid.NewGuid(); var other = Guid.NewGuid(); var context = new Context(company);
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlite(sql).Options;
        await using var db = new VirtualCompanyDbContext(options, context);
        await db.Database.EnsureCreatedAsync();
        db.Companies.AddRange(new Company(company, "Import company"), new Company(other, "Separate company"));
        var owner = Guid.NewGuid();
        db.Users.Add(new User(owner, "xero-owner@example.test", "Xero owner", "test", owner.ToString("N")));
        db.AccountingAuthorityPeriods.Add(new AccountingAuthorityPeriod(Guid.NewGuid(), company, new DateOnly(2026, 10, 1),
            null, AccountingAuthorityValues.ExternalProvider, "xero", owner, "Xero import", Start.AddMonths(-2)));
        var session = new XeroSession(Guid.NewGuid(), Guid.NewGuid(), "fixture");
        var connection = new FinanceIntegrationConnection(session.ConnectionId, company, "xero", "connected", null, Start);
        db.FinanceIntegrationConnections.Add(connection);
        db.Entry(connection).Property(x => x.ProviderTenantId).CurrentValue = session.TenantId.ToString();
        await db.SaveChangesAsync();
        var clock = new Clock();
        var sync = new XeroSyncService(db, null!, null!, clock, context, new AccountingAuthorityPolicy(db));
        var command = new RunFinanceIntegrationSyncCommand("xero", company, session.ConnectionId);
        var invoice = new XeroReceivable(Guid.NewGuid(), "INV-14", Guid.NewGuid(), "A UK customer",
            Start.AddMonths(-1).Date, Start.AddDays(-10).Date, "AUTHORISED", 120m, 85m, 5m);
        var bank = new XeroBankBalance(Guid.NewGuid(), "Operating", 340m);
        async Task<FinanceIntegrationSyncResult> Import(XeroReceivable row)
        {
            clock.Now = clock.Now.AddMinutes(2);
            var result = await sync.StoreAsync(command, session, clock.Now.AddMinutes(-1), clock.Now.Date,
                new([row], [bank], 0, 0), default);
            db.ChangeTracker.Clear();
            return result;
        }
        Assert.Equal(2, (await Import(invoice)).Created);
        var firstCutoff = clock.Now.AddSeconds(1);
        Assert.Equal(2, (await Import(invoice)).Skipped);
        var paid = invoice with { Status = "PAID", AmountDue = 0m };
        Assert.Equal(1, (await Import(paid)).Updated);
        var stored = await db.FinanceInvoices.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("paid", stored.SettlementStatus);
        Assert.Equal("not_due", stored.DueStatus);
        Assert.Equal(120m, stored.PaidAmount);
        Assert.Equal(1, await db.FinanceBalances.IgnoreQueryFilters().CountAsync());
        var collections = new CustomerCollectionsService(db, null!, null!, null!);
        Assert.Equal(85m, await collections.GetOpenBalanceAsync(company, stored.Id, firstCutoff, default));
        Assert.Equal(0m, await collections.GetOpenBalanceAsync(company, stored.Id, clock.Now.AddSeconds(1), default));
        Assert.Equal(0, await db.PaymentAllocations.IgnoreQueryFilters().CountAsync());
        Assert.Equal(3, (await sync.GetHistoryAsync(new("xero", company), default)).Items.Count);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sync.GetHistoryAsync(new("xero", other), default));
        await Assert.ThrowsAsync<InvalidDataException>(() => sync.StoreAsync(command with { CompanyId = other }, session,
            clock.Now.AddMinutes(1), Start.Date, new([invoice], [], 0, 0), default));
        Assert.False(await db.FinanceInvoices.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == other));

        var historical = invoice with { Id = Guid.NewGuid(), Number = "PRE-CUTOVER", Issued = Start.AddYears(-1) };
        clock.Now = clock.Now.AddMinutes(2);
        var scoped = await sync.StoreAsync(command, session, clock.Now.AddMinutes(-1), Start.Date,
            new([paid, historical], [bank], 0, 0), default);
        Assert.Equal(0, scoped.Created);
        Assert.False(await db.FinanceInvoices.IgnoreQueryFilters().AnyAsync(x => x.InvoiceNumber == historical.Number));
        db.FinanceAccounts.Add(new FinanceAccount(Guid.NewGuid(), company, "1000", "Existing bank account", "cash", "GBP", 50m, Start));
        await db.SaveChangesAsync();
        clock.Now = clock.Now.AddMinutes(2);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => sync.StoreAsync(command, session, clock.Now.AddMinutes(-1),
            Start.Date, new([paid], [bank with { Amount = 999m }], 0, 0), default));
        Assert.Equal(340m, (await db.FinanceBalances.IgnoreQueryFilters().SingleAsync()).Amount);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; } = Start;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class Context(Guid company) : ICompanyContextAccessor
    {
        public Guid? CompanyId => company;
        public Guid? UserId => null;
        public bool IsResolved => true;
        public ResolvedCompanyMembershipContext? Membership => null;
        public void SetCompanyId(Guid? id) => throw new NotSupportedException();
        public void SetCompanyContext(ResolvedCompanyMembershipContext? membership) => throw new NotSupportedException();
    }
    private static HttpResponseMessage Ok(object response) => new(HttpStatusCode.OK)
        { Content = JsonContent.Create(response, options: new System.Text.Json.JsonSerializerOptions()) };
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
