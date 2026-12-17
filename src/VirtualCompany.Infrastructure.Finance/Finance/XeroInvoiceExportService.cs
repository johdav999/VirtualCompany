using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class XeroInvoiceExportService(VirtualCompanyDbContext db, XeroOAuthService oauth,
    FinanceIntegrationWriteApprovalService approvals, IAccountingAuthorityPolicy authority, IHttpClientFactory clients,
    TimeProvider clock) : IXeroInvoiceExportService
{
    private const string Provider = "xero";
    private const string InvoicesUrl = "https://api.xero.com/api.xro/2.0/Invoices";
    private const string Unknown = "reconciliation_required";
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private IQueryable<FinanceIntegrationWriteCommandRecord> Writes(Guid companyId) =>
        db.FinanceIntegrationWriteCommands.Where(x => x.CompanyId == companyId && x.Connection != null &&
            x.Connection.CompanyId == companyId && x.Connection.ProviderKey == Provider &&
            x.CommandType == FinanceIntegrationWriteCommandTypes.InvoiceExport && x.Path == "/Invoices");

    public async Task<XeroInvoiceExportStatus?> StatusAsync(Guid companyId, Guid draftId, CancellationToken ct)
    {
        var id = XeroInvoiceReview.WriteId(companyId, draftId);
        var write = await Writes(companyId).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        return write is null ? null : ToStatus(write);
    }

    private XeroInvoiceExportStatus ToStatus(FinanceIntegrationWriteCommandRecord write) =>
        new(write.Id, write.ApprovalId, write.Status, write.ExternalId,
            write.Status == "executing" && write.ExecutionStartedUtc < Now.AddMinutes(-2) ? Unknown : write.FailureCategory);

    public async Task<XeroInvoiceExportStatus> RequestAsync(Guid companyId, Guid draftId, Guid actorId, XeroInvoiceExportRequest input, CancellationToken ct)
    {
        await RequireAdminAsync(companyId, actorId, ct);
        var session = await oauth.GetSessionAsync(companyId, null, ct);
        // The write, bound approval, notification and review hash share the same commit.
        // The serializable read also prevents replacement racing an approval or a worker claim.
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            var status = await PrepareAsync(companyId, draftId, actorId, session, input, ct);
            await transaction.CommitAsync(ct);
            return status;
        });
    }

    private async Task<XeroInvoiceExportStatus> PrepareAsync(Guid companyId, Guid draftId, Guid actorId, XeroSession session,
        XeroInvoiceExportRequest input, CancellationToken ct)
    {
        var id = XeroInvoiceReview.WriteId(companyId, draftId);
        var existing = await Writes(companyId).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (existing != null && (existing.ExecutionAttemptCount > 0 && existing.FailureCategory != "provider_rejected" ||
            existing.Status is "rejected" or "expired" or "cancelled" or "approved"))
            return ToStatus(existing);

        var review = await BuildReviewAsync(companyId, draftId, session.TenantId, input, ct);
        var json = JsonSerializer.Serialize(review);
        if (json.Length > 8000) throw new InvalidOperationException("xero_export_review_size");
        var operation = review.Invoice.InvoiceNumber == null ? AccountingAuthorityOperationValues.ProviderAuthoritativeWrite :
            AccountingAuthorityOperationValues.DownstreamExport;
        var check = new FinanceIntegrationWriteCommand(Provider, companyId, session.ConnectionId, actorId,
            FinanceIntegrationWriteCommandTypes.InvoiceExport, "PUT", "/Invoices", session.TenantId.ToString(),
            FormattableString.Invariant($"Xero · {review.CustomerName} · GBP {review.Total:F2} · {review.Invoice.Reference} · {input.ContactId} · {input.RevenueAccountCode}"),
            XeroInvoiceReview.Hash(json), new(json), id, AccountingDate: review.Invoice.Date, AuthorityOperation: operation);
        await approvals.RequestApprovalAsync(check, ct);
        return (await StatusAsync(companyId, draftId, ct))!;
    }

    private async Task<XeroInvoiceReview> BuildReviewAsync(Guid companyId, Guid draftId, Guid tenantId, XeroInvoiceExportRequest input, CancellationToken ct)
    {
        var draft = await db.CustomerInvoiceDrafts.AsNoTracking().Include(x => x.Lines).Include(x => x.Customer)
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == draftId, ct) ?? throw new KeyNotFoundException();
        string? number = null;
        if (draft.Status == CustomerInvoiceDraftStatusValues.Issued)
        {
            number = await db.FinanceInvoices.AsNoTracking().Where(x => x.CompanyId == companyId && x.Id == draft.IssuedInvoiceId &&
                x.SourceDraftId == draftId && x.Amount == draft.GrossTotal && x.PaidAmount == 0 && x.Currency == draft.Currency)
                .Select(x => x.InvoiceNumber).SingleOrDefaultAsync(ct) ?? throw new InvalidOperationException("xero_export_source_changed");
        }
        return XeroInvoiceReview.Create(draft, tenantId, input, number);
    }

    private async Task RequireAdminAsync(Guid companyId, Guid userId, CancellationToken ct)
    {
        if (!await db.Companies.AnyAsync(x => x.Id == companyId && !x.IsTestCompany && !x.IsDemoTenant, ct) ||
            !await db.CompanyMemberships.AnyAsync(x => x.CompanyId == companyId && x.UserId == userId &&
                x.Status == CompanyMembershipStatus.Active && (x.Role == CompanyMembershipRole.Owner || x.Role == CompanyMembershipRole.Admin), ct))
            throw new UnauthorizedAccessException();
    }

    public async Task DispatchAsync(Guid companyId, Guid writeId, Guid approvalId, CancellationToken ct)
    {
        var query = Writes(companyId).Where(x => x.Id == writeId && x.ApprovalId == approvalId && x.Status == "approved");
        var write = await query.SingleOrDefaultAsync(ct);
        if (write is null) return;
        var review = JsonSerializer.Deserialize<XeroInvoiceReview>(write.SanitizedPayloadJson) ?? throw new InvalidOperationException();
        XeroSession session;
        try
        {
            await RequireAdminAsync(companyId, write.ActorUserId.GetValueOrDefault(), ct);
            session = await oauth.GetSessionAsync(companyId, write.ConnectionId, ct);
            var fresh = await BuildReviewAsync(companyId, review.DraftId, session.TenantId,
                new(review.Invoice.Contact.ContactID, review.Invoice.LineItems[0].AccountCode, review.SourceHash), ct);
            if (write.Id != XeroInvoiceReview.WriteId(companyId, review.DraftId) ||
                XeroInvoiceReview.Hash(JsonSerializer.Serialize(fresh)) != write.PayloadHash ||
                !(await authority.EvaluateAsync(new(companyId, fresh.Invoice.Date, write.AuthorityOperation!, Provider), ct)).IsAllowed)
                throw new InvalidOperationException();
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            await BlockApprovedAsync(query, "review_changed", ct);
            return;
        }

        // Compare and set on the database row. Only the worker which claimed the approval can send.
        var targetType = ApprovalTargetEntityType.FinanceIntegrationWrite.ToStorageValue();
        var eligible = query.Where(x => x.PayloadHash == write.PayloadHash &&
            db.ApprovalRequests.Any(a => a.CompanyId == companyId && a.Id == approvalId && a.TargetEntityId == writeId &&
                a.Status == ApprovalRequestStatus.Approved && a.TargetEntityType == targetType) &&
            db.CompanyMemberships.Any(m => m.CompanyId == companyId && m.UserId == x.ApprovedByUserId &&
                m.Status == CompanyMembershipStatus.Active && (m.Role == CompanyMembershipRole.Owner ||
                m.Role == CompanyMembershipRole.Admin || m.Role == CompanyMembershipRole.FinanceApprover)));
        var claimed = await eligible.ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "executing")
                .SetProperty(x => x.ExecutionStartedUtc, Now).SetProperty(x => x.UpdatedUtc, Now)
                .SetProperty(x => x.ExecutionAttemptCount, x => x.ExecutionAttemptCount + 1), ct);
        if (claimed == 0)
        {
            // Duplicate delivery sees executing/completed; a revoked reviewer leaves an actionable failure.
            await BlockApprovedAsync(query, "approval_changed", ct);
            return;
        }
        using var request = Request(HttpMethod.Put, InvoicesUrl + "?unitdp=4", session);
        request.Headers.Add("Idempotency-Key", $"{writeId:N}-{write.PayloadHash}");
        request.Content = new StringContent(JsonSerializer.Serialize(new { Invoices = new[] { review.Invoice } }), Encoding.UTF8, "application/json");
        try
        {
            using var response = await clients.CreateClient("Xero.InvoiceExport").SendAsync(request, ct);
            if (response.IsSuccessStatusCode && await ReadMatchAsync(review, response, ct) is Guid id)
                write.MarkExecuted(id.ToString(), (int)response.StatusCode, "xero_draft_created", Now);
            else if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
                write.MarkFailed("provider_rejected", "xero_draft_rejected", (int)response.StatusCode, Now);
            else
                write.MarkFailed(Unknown, "xero_check_draft_reference", (int)response.StatusCode, Now);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException or IOException)
        {
            write.MarkFailed(Unknown, "xero_check_draft_reference", null, Now);
        }
        await SaveOutcomeAsync(write, CancellationToken.None);
    }

    private Task<int> BlockApprovedAsync(IQueryable<FinanceIntegrationWriteCommandRecord> approved, string category, CancellationToken ct) =>
        approved.ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "failed")
            .SetProperty(x => x.FailureCategory, category).SetProperty(x => x.FailedUtc, Now)
            .SetProperty(x => x.UpdatedUtc, Now), ct);

    public async Task<XeroInvoiceExportStatus> ReconcileAsync(Guid companyId, Guid draftId, Guid actorId, CancellationToken ct)
    {
        await RequireAdminAsync(companyId, actorId, ct);
        var writeId = XeroInvoiceReview.WriteId(companyId, draftId);
        var write = await Writes(companyId).SingleOrDefaultAsync(x => x.Id == writeId, ct) ?? throw new KeyNotFoundException();
        if (ToStatus(write).FailureCategory != Unknown) return ToStatus(write);
        var review = JsonSerializer.Deserialize<XeroInvoiceReview>(write.SanitizedPayloadJson)!;
        var session = await oauth.GetSessionAsync(companyId, write.ConnectionId, ct);
        if (session.TenantId != review.TenantId) throw new InvalidOperationException("xero_export_connection_changed");
        var filter = Uri.EscapeDataString($"Reference==\"{review.Invoice.Reference}\"");
        using var request = Request(HttpMethod.Get, $"{InvoicesUrl}?where={filter}&page=1&unitdp=4", session);
        using var response = await clients.CreateClient("Xero.InvoiceExport").SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("xero_export_reconciliation_unavailable");
        if (await ReadMatchAsync(review, response, ct) is Guid id)
        {
            write.MarkExecuted(id.ToString(), (int)response.StatusCode, "xero_draft_reconciled", Now);
            await SaveOutcomeAsync(write, ct);
        }
        return ToStatus(write);
    }

    private async Task SaveOutcomeAsync(FinanceIntegrationWriteCommandRecord write, CancellationToken ct)
    {
        db.FinanceIntegrationAuditEvents.Add(new(Guid.NewGuid(), write.CompanyId, write.ConnectionId, Provider, "invoice_draft_export",
            write.Status == "executed" ? FinanceIntegrationAuditOutcomes.Succeeded : FinanceIntegrationAuditOutcomes.Failed,
            write.CommandType, write.Id, write.ExternalId, write.ApprovalId?.ToString("N"), write.FailureCategory ?? "xero_draft_recorded", Now));
        await db.SaveChangesAsync(ct);
    }

    private static HttpRequestMessage Request(HttpMethod method, string uri, XeroSession session)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Headers.Add("xero-tenant-id", session.TenantId.ToString());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static async Task<Guid?> ReadMatchAsync(XeroInvoiceReview review, HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return review.Match(document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            // Partial, malformed or summary-only provider records cannot confirm a reviewed draft.
            return null;
        }
    }
}
