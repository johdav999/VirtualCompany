using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Finance;

namespace VirtualCompany.Finance.Tests;

public sealed class XeroInvoiceExportTests
{
    private static readonly DateOnly Date = new(2026, 12, 1);
    private static readonly Guid Contact = Guid.NewGuid();
    private static readonly string Hash = new('a', 64);

    [Fact]
    public void Builds_exclusive_GBP_sales_draft_with_reviewed_UK_tax_and_tenant()
    {
        var draft = Source();
        var tenant = Guid.NewGuid();
        var review = XeroInvoiceReview.Create(draft, tenant, new(Contact, "201", Hash), null);
        Assert.Equal(tenant, review.TenantId);
        Assert.Equal("GBP", review.Invoice.CurrencyCode);
        Assert.Equal("ACCREC", review.Invoice.Type);
        Assert.Equal("DRAFT", review.Invoice.Status);
        Assert.Equal(Contact, review.Invoice.Contact.ContactID);
        Assert.Equal("VC-" + draft.Id.ToString("N"), review.Invoice.Reference);
        Assert.Equal("OUTPUT2", review.Invoice.LineItems.Single().TaxType);
        Assert.Equal(20m, review.Invoice.LineItems.Single().TaxAmount);
        Assert.DoesNotContain("InvoiceNumber", JsonSerializer.Serialize(review.Invoice));
        Assert.NotEqual(XeroInvoiceReview.WriteId(draft.CompanyId, draft.Id), XeroInvoiceReview.WriteId(Guid.NewGuid(), draft.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("outdated")]
    public void Stale_review_cannot_prepare_an_export(string expectedHash) =>
        Assert.Throws<InvalidOperationException>(() => XeroInvoiceReview.Create(Source(), Guid.NewGuid(),
            new(Contact, "201", expectedHash), null));

    [Fact]
    public void Foreign_line_unknown_tax_or_empty_contact_cannot_be_exported()
    {
        Assert.Throws<InvalidOperationException>(() => XeroInvoiceReview.Create(Source(Guid.NewGuid()), Guid.NewGuid(), new(Contact, "201", Hash), null));
        Assert.Throws<InvalidOperationException>(() => XeroInvoiceReview.Create(Source(rate: .05m), Guid.NewGuid(), new(Contact, "201", Hash), null));
        Assert.Throws<ArgumentException>(() => XeroInvoiceReview.Create(Source(), Guid.NewGuid(), new(Guid.Empty, "201", Hash), null));
    }

    [Fact]
    public void Reconciliation_requires_exact_document_and_line_evidence()
    {
        var review = XeroInvoiceReview.Create(Source(), Guid.NewGuid(), new(Contact, "201", Hash), "INV-100");
        var id = Guid.NewGuid();
        var item = JsonSerializer.SerializeToNode(review.Invoice)!.AsObject();
        item["InvoiceID"] = id;
        item["DateString"] = "2026-12-01T00:00:00";
        item["DueDateString"] = "2026-12-31T00:00:00";
        item["Total"] = 120m;
        item["TotalTax"] = 20m;
        item["SubTotal"] = 100m;
        Guid? Match() => review.Match(JsonSerializer.SerializeToElement(new { Invoices = new[] { item } }));
        Assert.Equal(id, Match());
        item["Status"] = "AUTHORISED";
        Assert.Null(Match());
        item["Status"] = "DRAFT";
        item["LineItems"]![0]!["AccountCode"] = "999";
        Assert.Null(Match());
        Assert.Null(review.Match(JsonSerializer.SerializeToElement(new { Invoices = new[] { item, item } })));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Approved_write_is_sent_once_and_an_unknown_outcome_can_only_be_reconciled_by_read(bool ambiguous)
    {
        await using var f = await XeroOAuthTests.Fixture.CreateAsync();
        var state = await f.StartAsync();
        var connection = await f.Service.HandleCallbackAsync(new("xero", f.Company, f.User, state, "code"), default);
        var draft = Source(companyId: f.Company);
        f.Db.CustomerInvoiceDrafts.Add(draft);
        f.Db.AccountingAuthorityPeriods.Add(new(Guid.NewGuid(), f.Company, Date, null, AccountingAuthorityValues.ExternalProvider,
            "xero", f.User, "Xero is authoritative", DateTime.UtcNow));
        await f.Db.SaveChangesAsync();
        draft = await f.Db.CustomerInvoiceDrafts.AsNoTracking().Include(x => x.Customer).Include(x => x.Lines)
            .SingleAsync(x => x.CompanyId == f.Company && x.Id == draft.Id);
        var review = XeroInvoiceReview.Create(draft, f.Provider.Tenant, new(Contact, "201", Hash), null);
        var json = JsonSerializer.Serialize(review);
        var id = XeroInvoiceReview.WriteId(f.Company, draft.Id);
        var write = new FinanceIntegrationWriteCommandRecord(id, f.Company, connection.ConnectionId, f.User, "invoice_export",
            "PUT", "/Invoices", "UK company", "Reviewed sale", XeroInvoiceReview.Hash(json), json, null,
            DateTime.UtcNow, Date, AccountingAuthorityOperationValues.ProviderAuthoritativeWrite);
        var approval = ApprovalRequest.CreateForTarget(Guid.NewGuid(), f.Company, ApprovalTargetEntityType.FinanceIntegrationWrite,
            id, "human", f.User, "finance_integration_write", new Dictionary<string, JsonNode?> { ["provider"] = "xero" },
            "finance_approver", null, []);
        write.AttachApproval(approval.Id, DateTime.UtcNow);
        f.Db.ApprovalRequests.Add(approval);
        f.Db.FinanceIntegrationWriteCommands.Add(write);
        await f.Db.SaveChangesAsync();
        using var wire = new InvoiceWire(ambiguous, f.Provider.Tenant);
        var service = new XeroInvoiceExportService(f.Db, f.Service, null!, new AccountingAuthorityPolicy(f.Db), wire, f.Clock);
        await service.DispatchAsync(f.Company, id, approval.Id, default);
        Assert.Equal(0, wire.Puts);
        Assert.Null(await service.StatusAsync(Guid.NewGuid(), draft.Id, default));
        var queue = new ExportQueue();
        using var services = new ServiceCollection().AddSingleton<ICompanyOutboxEnqueuer>(queue).BuildServiceProvider();
        var handler = new FinanceIntegrationWriteApprovalTargetHandler(f.Db, services);
        var details = await handler.GetReviewDetailsAsync(approval, default);
        Assert.Contains(details.Comparison, x => x.Proposed?.Contains(Contact.ToString()) == true);
        approval.ApproveCurrentStep(approval.CurrentActionableStep!.Id, f.User, "Reviewed");
        await handler.ApplyDecisionAsync(approval, default);
        Assert.Equal(new XeroDraftExportMessage(f.Company, id, approval.Id), queue.Message);
        await f.Db.SaveChangesAsync();
        await handler.AfterDecisionPersistedAsync(approval, default);
        f.Db.ChangeTracker.Clear();
        await service.DispatchAsync(f.Company, id, approval.Id, default);
        await service.DispatchAsync(f.Company, id, approval.Id, default);
        Assert.Equal(1, wire.Puts);
        f.Context.SetCompanyId(f.Company);
        var status = await service.StatusAsync(f.Company, draft.Id, default);
        if (ambiguous)
        {
            Assert.Equal("reconciliation_required", status!.FailureCategory);
            status = await service.ReconcileAsync(f.Company, draft.Id, f.User, default);
            Assert.Equal(1, wire.Gets);
        }
        Assert.Equal("executed", status!.Status);
        Assert.Equal(wire.RemoteId.ToString(), status.ExternalId);
        Assert.Equal(1, wire.Puts);
    }

    private sealed class ExportQueue : ICompanyOutboxEnqueuer
    {
        public XeroDraftExportMessage? Message { get; private set; }
        public void Enqueue(Guid companyId, string topic, object payload, string? correlationId = null, DateTime? availableAtUtc = null,
            string? idempotencyKey = null, string? messageType = null, string? causationId = null,
            IReadOnlyDictionary<string, string?>? headers = null)
        {
            Message = Assert.IsType<XeroDraftExportMessage>(payload);
            Assert.Equal(companyId, Message.CompanyId);
            Assert.Equal(XeroDraftExportMessage.Topic, topic);
            Assert.Contains(Message.ApprovalId.ToString("N"), idempotencyKey);
        }
    }

    private sealed class InvoiceWire(bool ambiguous, Guid tenant) : HttpMessageHandler, IHttpClientFactory
    {
        public int Puts { get; private set; }
        public int Gets { get; private set; }
        public Guid RemoteId { get; } = Guid.NewGuid();
        private JsonObject? saved;
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(tenant.ToString(), request.Headers.GetValues("xero-tenant-id").Single());
            Assert.Equal("api.xero.com", request.RequestUri!.Host);
            if (request.Method == HttpMethod.Put)
            {
                Puts++;
                Assert.Single(request.Headers.GetValues("Idempotency-Key"));
                saved = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!["Invoices"]![0]!.AsObject();
                saved["InvoiceID"] = RemoteId;
                saved["DateString"] = "2026-12-01T00:00:00";
                saved["DueDateString"] = "2026-12-31T00:00:00";
                saved["SubTotal"] = 100;
                saved["TotalTax"] = 20;
                saved["Total"] = 120;
                if (ambiguous) throw new HttpRequestException("Connection closed after acceptance");
            }
            else
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Gets++;
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { Invoices = new[] { saved } })) };
        }
    }

    private static CustomerInvoiceDraft Source(Guid? lineCompany = null, decimal rate = .20m, Guid? companyId = null)
    {
        var company = companyId ?? Guid.NewGuid();
        var customer = new FinanceCounterparty(Guid.NewGuid(), company, "Bristol Print", "customer");
        var draft = new CustomerInvoiceDraft(Guid.NewGuid(), company, customer.Id, CustomerInvoiceDraftDocumentTypes.Invoice,
            Date, Date, Date.AddDays(30), "GBP", CustomerBillingPaymentTermKinds.FixedDays, 30, null, null, null,
            CustomerBillingDeliveryChannels.Email, CustomerInvoiceDraftSourceKinds.User, null, Guid.NewGuid(), DateTime.UtcNow);
        typeof(CustomerInvoiceDraft).GetProperty(nameof(draft.Customer))!.SetValue(draft, customer);
        draft.ApplyCalculation(Hash, Hash, UnitedKingdomDomesticVatPolicyPack.PackKey, "1", Hash, 2, "half_up",
            100, 0, 20, 120, 0, "[]", "[]");
        draft.Lines.Add(new(Guid.NewGuid(), lineCompany ?? company, draft.Id, 1, "Printing", 2, "each", 50, 0, 0,
            100, UnitedKingdomDomesticVatPolicyPack.SalesRule, "1", "standard", rate, 20, 120, null, null,
            "[]", "[]", "[]", null, null));
        return draft;
    }
}
