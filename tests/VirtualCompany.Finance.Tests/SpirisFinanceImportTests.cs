using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Finance.Tests;

public sealed class SpirisFinanceImportTests
{
    [Fact]
    public async Task Repeated_pages_update_only_the_connected_company_and_preserve_invoice_currency_and_provenance()
    {
        await using var sql = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await sql.OpenAsync();
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlite(sql).Options;
        var company = Guid.NewGuid();
        var other = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var foreignConnection = Guid.NewGuid();
        var fortnox = Guid.NewGuid();
        await using (var seed = new VirtualCompanyDbContext(options))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Companies.AddRange(new Company(company, "A"), new Company(other, "B"));
            seed.FinanceIntegrationConnections.AddRange(new FinanceIntegrationConnection(connection, company, "spiris", "connected", null, DateTime.UtcNow),
                new FinanceIntegrationConnection(fortnox, company, "fortnox", "connected", null, DateTime.UtcNow),
                new FinanceIntegrationConnection(foreignConnection, other, "spiris", "connected", null, DateTime.UtcNow));
            await seed.SaveChangesAsync();
        }
        var tenant = new Tenant(company);
        await using var db = new VirtualCompanyDbContext(options, tenant);
        using var remote = new Provider();
        var tokens = new TokenService(company, connection);
        var service = new SpirisFinanceIntegrationSyncService(db, remote, tokens, tokens,
            new SpirisFinanceIntegrationMapper(db, new BillingGuard()), TimeProvider.System);
        var command = new RunFinanceIntegrationSyncCommand("spiris", company, connection);
        Assert.Equal(5, (await service.SyncAsync(command, default)).Created);
        Assert.Equal(5, (await service.SyncAsync(command, default)).Skipped);
        var invoice = await db.FinanceInvoices.SingleAsync();
        Assert.Equal(("EUR", 100m, 60m, "partially_paid"), (invoice.Currency, invoice.Amount, invoice.PaidAmount, invoice.SettlementStatus));
        Assert.Equal("integration", db.Entry(invoice).Property("SourceType").CurrentValue);
        Assert.Equal("spiris", db.Entry(invoice).Property("ProviderKey").CurrentValue);
        Assert.Equal("provider", invoice.Authority);
        Assert.Equal(1, await db.FinanceBills.CountAsync());
        Assert.Equal(5, await db.FinanceExternalReferences.CountAsync());
        remote.Remaining = 0;
        Assert.Equal(1, (await service.SyncAsync(command, default)).Updated);
        var paid = await db.FinanceInvoices.AsNoTracking().SingleAsync();
        Assert.Equal(FinanceSettlementStatuses.Paid, paid.SettlementStatus);
        Assert.Equal(100m, paid.PaidAmount);
        Assert.Equal(0, await db.Payments.CountAsync());
        Assert.True(remote.SecondPageRead);
        await Assert.ThrowsAsync<SpirisConnectionUnavailableException>(() => service.SyncAsync(command with { ConnectionId = foreignConnection }, default));
        await Assert.ThrowsAsync<SpirisConnectionUnavailableException>(() => service.SyncAsync(command with { ConnectionId = fortnox }, default));
        await Assert.ThrowsAsync<FinanceIntegrationProviderNotFoundException>(() => service.SyncAsync(command with { ProviderKey = "fortnox" }, default));
        remote.InvalidPurchasePage = true;
        var partial = await service.SyncAsync(command, default);
        Assert.Equal("partial", partial.Status);
        Assert.Equal(1, partial.Errors);
        Assert.Equal(1, await db.FinanceBills.CountAsync());
        remote.InvalidPurchasePage = false;
        remote.CollidingInvoice = true;
        var conflict = await service.SyncAsync(command, default);
        Assert.Contains("invoice_number_conflict", conflict.ErrorSummary);
        Assert.Equal(1, await db.FinanceInvoices.CountAsync());
        var history = await service.GetHistoryAsync(new("spiris", company), default);
        Assert.Equal(5, history.Items.Count);
        Assert.Equal("partial", history.Items[0].Status);
        Assert.Equal(4, history.Items[0].Entities!.Count);
        remote.CollidingInvoice = false;
        remote.SecondSupplierBill = true;
        var secondSupplier = await service.SyncAsync(command, default);
        Assert.Equal(0, secondSupplier.Errors);
        Assert.Equal(2, secondSupplier.Created);
        Assert.Equal(2, await db.FinanceBills.CountAsync());
        Assert.Equal(2, await db.FinanceExternalReferences.CountAsync(x => x.EntityType == "supplier_invoice" && x.ExternalNumber == "INV-1"));
        Assert.Equal(0, (await service.SyncAsync(command, default)).Updated);
        remote.Tombstone = true;
        Assert.Equal(1, (await service.SyncAsync(command, default)).Updated);
        Assert.Equal("cancelled", (await db.FinanceBills.AsNoTracking().SingleAsync(x => x.BillNumber == "INV-1")).PostingStatus);
        remote.Errors.Enqueue(HttpStatusCode.TooManyRequests);
        var throttled = await service.SyncAsync(command, default);
        Assert.Equal(("succeeded", 1), (throttled.Status, throttled.RetryAttempts));
        for (var attempt = 0; attempt < 3; attempt++) remote.Errors.Enqueue(HttpStatusCode.TooManyRequests);
        var exhausted = await service.SyncAsync(command, default);
        Assert.Equal(("failed", 2), (exhausted.Status, exhausted.RetryAttempts));
        remote.Errors.Enqueue(HttpStatusCode.Unauthorized);
        var revoked = await service.SyncAsync(command, default);
        Assert.Contains("spiris_reconnect_required", revoked.ErrorSummary);
        Assert.True(tokens.MarkedRejected);
        tenant.SetCompanyId(other);
        Assert.Empty((await service.GetHistoryAsync(new("spiris", other), default)).Items);
        Assert.Empty(await db.FinanceInvoices.ToListAsync());
    }

    [Theory]
    [InlineData(true, -20, -5, "credit_note", "partially_paid")]
    [InlineData(false, 20, 20, "invoice", "unpaid")]
    public void Document_uses_invoice_currency_balances_and_credit_direction(bool credit, decimal total, decimal remaining, string kind, string settlement)
    {
        var row = JsonSerializer.SerializeToElement(new { IsCreditInvoice = credit, TotalAmountInvoiceCurrency = total,
            RemainingAmountInvoiceCurrency = remaining, TotalAmount = 99999, CurrencyCode = "EUR", InvoiceDate = "2026-01-01T00:00:00+01:00", DueDate = "2026-01-10" });
        var document = SpirisDocumentSnapshot.Read(row, false, new DateTime(2026, 2, 1));
        Assert.Equal((kind, settlement, total), (document.Kind, document.Settlement, document.Amount));
        Assert.Equal(1, document.Issued.Day);
    }

    private sealed class Provider : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Guid _customer = Guid.NewGuid(), _supplier = Guid.NewGuid(), _secondCustomer = Guid.NewGuid(),
            _invoice = Guid.NewGuid(), _bill = Guid.NewGuid(), _collision = Guid.NewGuid(), _secondSupplier = Guid.NewGuid(), _secondBill = Guid.NewGuid();
        public decimal Remaining { get; set; } = 40m;
        public bool InvalidPurchasePage { get; set; }
        public bool CollidingInvoice { get; set; }
        public bool SecondSupplierBill { get; set; }
        public bool Tombstone { get; set; }
        public Queue<HttpStatusCode> Errors { get; } = new();
        public bool SecondPageRead { get; private set; }
        public HttpClient CreateClient(string name) { Assert.Equal(SpirisFinanceIntegrationSyncService.ClientName, name); return new(this, false); }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("Bearer fixture", request.Headers.Authorization?.ToString());
            Assert.Equal("eaccountingapi.vismaonline.com", request.RequestUri!.Host);
            if (Errors.TryDequeue(out var code))
            {
                var response = new HttpResponseMessage(code);
                response.Headers.RetryAfter = new(TimeSpan.Zero);
                return Task.FromResult(response);
            }
            var page = request.RequestUri.Query.Contains("$page=2&", StringComparison.Ordinal) ? 2 : 1;
            var path = request.RequestUri.AbsolutePath;
            if (path == "/v2/customers" && page == 2) SecondPageRead = true;
            object invoice(Guid id) => new { Id = id, InvoiceNumber = 31, CustomerId = _customer, TotalAmount = 900m,
                TotalAmountInvoiceCurrency = 100m, RemainingAmount = 360m, RemainingAmountInvoiceCurrency = Remaining,
                IsCreditInvoice = false, CurrencyCode = "EUR", InvoiceDate = "2026-01-01", DueDate = "2026-01-10" };
            object bill(Guid id, Guid supplier) => new { Id = id, SupplierId = supplier, InvoiceNumber = "INV-1", TotalAmount = 25m,
                RemainingAmountInvoiceCurrency = 25m, Status = 1, IsCreditInvoice = false, CurrencyCode = "SEK", InvoiceDate = "2026-01-02", DueDate = "2026-02-01" };
            object firstBill = Tombstone ? new { Id = _bill, Status = 2 } : bill(_bill, _supplier);
            object supplier(Guid id, string number) => new { Id = id, Name = "Supplier", SupplierNumber = number };
            object[] rows = path switch
            {
                "/v2/customers" => [new { Id = page == 1 ? _customer : _secondCustomer, Name = "Client", CustomerNumber = page.ToString() }],
                "/v2/suppliers" => SecondSupplierBill ? [supplier(_supplier, "1"), supplier(_secondSupplier, "2")] : [supplier(_supplier, "1")],
                "/v2/customerinvoices" => CollidingInvoice ? [invoice(_invoice), invoice(_collision)] : [invoice(_invoice)],
                "/v2/supplierinvoices" => SecondSupplierBill ? [firstBill, bill(_secondBill, _secondSupplier)] : [firstBill],
                _ => throw new InvalidOperationException(path)
            };
            var json = JsonContent.Create(new { Meta = new { CurrentPage = InvalidPurchasePage && path == "/v2/supplierinvoices" ? 5 : page,
                TotalNumberOfPages = path == "/v2/customers" ? 2 : 1 }, Data = rows }, options: new JsonSerializerOptions());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = json });
        }
    }

    private sealed class Tenant(Guid company) : ICompanyContextAccessor
    {
        public Guid? CompanyId { get; private set; } = company;
        public Guid? UserId => null;
        public bool IsResolved => CompanyId != null;
        public ResolvedCompanyMembershipContext? Membership => null;
        public void SetCompanyId(Guid? id) => CompanyId = id;
        public void SetCompanyContext(ResolvedCompanyMembershipContext? value) => CompanyId = value?.CompanyId;
    }
    private sealed class BillingGuard : ICustomerBillingProviderSyncGuard
    {
        public Task<bool> ApplyOrDetectConflictAsync(Guid companyId, FinanceCounterparty party, string name, string? email, string? taxId,
            string source, DateTime now, CancellationToken ct) => throw new InvalidOperationException("No master updates expected.");
    }
    private sealed class TokenService(Guid company, Guid connection) : IFinanceIntegrationOAuthService, ISpirisRejectedTokenHandler
    {
        public string ProviderKey => "spiris";
        public bool MarkedRejected { get; private set; }
        public Task<bool> MarkRejectedAccessTokenAsync(Guid companyId, Guid connectionId, string rejectedToken, CancellationToken ct)
        {
            Assert.Equal((company, connection, "fixture"), (companyId, connectionId, rejectedToken));
            MarkedRejected = true;
            return Task.FromResult(true);
        }
        public Task<FinanceIntegrationAccessTokenResult> GetValidAccessTokenAsync(RefreshFinanceIntegrationAccessTokenCommand command, CancellationToken ct)
        {
            Assert.Equal((ProviderKey, company, (Guid?)connection), (command.ProviderKey, command.CompanyId, command.ConnectionId));
            return Task.FromResult(new FinanceIntegrationAccessTokenResult(ProviderKey, true, "fixture", null, false, null));
        }
        public Task<FinanceIntegrationOAuthResult> BuildAuthorizationUrlAsync(StartFinanceIntegrationOAuthConnectionCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinanceIntegrationOAuthCompletionResult> HandleCallbackAsync(CompleteFinanceIntegrationOAuthConnectionCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinanceIntegrationConnectionStatusResult> GetStatusAsync(GetFinanceIntegrationConnectionStatusQuery c, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinanceIntegrationConnectionDisconnectResult> DisconnectAsync(DisconnectFinanceIntegrationConnectionCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task MarkNeedsReconnectAsync(Guid c, Guid id, string reason, CancellationToken ct) => throw new NotSupportedException();
    }
}
