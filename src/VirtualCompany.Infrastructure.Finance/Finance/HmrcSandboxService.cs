using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Security;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class HmrcSandboxService(VirtualCompanyDbContext db, ICompanyMembershipContextResolver memberships,
    ICurrentUserAccessor user, IFieldEncryptionService encryption, IHmrcSandboxClient client,
    VatReturnService returns, ICompanyOutboxEnqueuer outbox, IAuditEventWriter audit,
    IOptions<HmrcSandboxOptions> options, TimeProvider clock) : IHmrcSandboxService, IHmrcSandboxDispatcher
{
    private HmrcSandboxOptions Options => options.Value;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private const string TokenPurpose = "hmrc-sandbox-access";
    private const string VerifierPurpose = "hmrc-sandbox-pkce";
    private const string HeadersPurpose = "hmrc-sandbox-fraud-headers";

    public async Task<HmrcSandboxStatus> StatusAsync(Guid companyId, Guid actor, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actor, ct);
        var connection = await ConnectionAsync(companyId, ct);
        var connected = Options.IsConfigured && connection?.ProtectedAccessToken is not null && connection.TokenExpiresUtc > Now.AddMinutes(1);
        return new(Options.IsConfigured, connected, "sandbox", connection?.VatRegistrationNumber, connection?.TokenExpiresUtc,
            !Options.IsConfigured ? "HMRC sandbox application credentials are not configured. Live filing is unavailable."
                : connected ? "Connected to the HMRC sandbox. Live filing is unavailable." : "Connect with an HMRC sandbox test user. Reconnect when authorization expires.");
    }
    public async Task<HmrcSandboxAuthorization> ConnectAsync(Guid companyId, Guid actor, HmrcSandboxConnectRequest request, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actor, ct); await ScopeAsync(companyId, ct); RequireConfigured();
        if (!Regex.IsMatch(request.VatRegistrationNumber ?? "", "^[0-9]{9}$")) throw Error("hmrc_test_vrn_required", "Enter the nine-digit VAT number of your HMRC sandbox test organisation.");
        var connection = await ConnectionAsync(companyId, ct);
        if (connection is null) { connection = new(companyId); db.Set<HmrcSandboxConnection>().Add(connection); }
        var state = Base64(RandomNumberGenerator.GetBytes(32)); var verifier = Base64(RandomNumberGenerator.GetBytes(32));
        connection.Begin(request.VatRegistrationNumber, HmrcSandboxEvidence.Hash(state), encryption.Encrypt(companyId, VerifierPurpose, verifier), actor, Now.AddMinutes(10));
        await AuditAsync(companyId, actor, "authorization_started", connection.Id, ct); await SaveAsync(ct);
        var values = new Dictionary<string,string> { ["response_type"] = "code", ["client_id"] = Options.ClientId,
            ["scope"] = "read:vat write:vat", ["state"] = state, ["redirect_uri"] = Options.RedirectUri,
            ["code_challenge_method"] = "S256", ["code_challenge"] = Base64(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier))) };
        return new(HmrcSandboxClient.AuthorizeOrigin + "?" + string.Join("&", values.Select(x => Uri.EscapeDataString(x.Key) + "=" + Uri.EscapeDataString(x.Value))));
    }
    public async Task<HmrcSandboxStatus> CompleteAsync(Guid companyId, Guid actor, HmrcSandboxCallbackRequest request, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actor, ct); RequireConfigured();
        var c = await ConnectionAsync(companyId, ct) ?? throw Error("hmrc_authorization_expired", "Start a new sandbox connection.");
        if (string.IsNullOrWhiteSpace(request.State) || request.State.Length > 128 || string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 2048
            || c.AuthorizedBy != actor || c.StateExpiresUtc <= Now || c.StateHash != HmrcSandboxEvidence.Hash(request.State) || c.ProtectedVerifier is null)
            throw Error("hmrc_authorization_expired", "Sandbox authorization expired or does not belong to this company and user. Start again.");
        var verifier = encryption.Decrypt(companyId, VerifierPurpose, c.ProtectedVerifier);
        c.ConsumeState(); await SaveAsync(ct); // Consume before external exchange; optimistic concurrency prevents replay.
        try
        {
            var token = await client.ExchangeAsync(request.Code, verifier, ct);
            c.Connect(encryption.Encrypt(companyId, TokenPurpose, token.AccessToken), Now.AddSeconds(token.ExpiresIn));
            await AuditAsync(companyId, actor, "connected", c.Id, ct); await SaveAsync(ct);
        }
        catch (HmrcSandboxProviderException ex) { throw Error("hmrc_" + ex.Code, "HMRC sandbox authorization was not completed. Start a new connection."); }
        return await StatusAsync(companyId, actor, ct);
    }
    public async Task<HmrcSandboxStatus> DisconnectAsync(Guid companyId, Guid actor, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actor, ct);
        var c = await ConnectionAsync(companyId, ct);
        if (c is not null) { c.Disconnect(); await AuditAsync(companyId, actor, "disconnected", c.Id, ct); await SaveAsync(ct); }
        return await StatusAsync(companyId, actor, ct);
    }
    public async Task<IReadOnlyList<HmrcSandboxObligation>> ObligationsAsync(Guid companyId, Guid actor, HmrcSandboxObligationsRequest request, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actor, ct); await ScopeAsync(companyId, ct);
        if (request.To < request.From || request.To.DayNumber - request.From.DayNumber > 365) throw Error("hmrc_date_range", "Choose a range of at most 366 days.");
        var c = await ConnectedAsync(companyId, ct);
        try { return await client.ObligationsAsync(Token(c), c.VatRegistrationNumber, request.From, request.To, Headers(request.Browser, actor), ct); }
        catch (HmrcSandboxProviderException ex) { throw Error("hmrc_" + ex.Code, "HMRC could not return sandbox obligations. Check the connection and requested dates."); }
    }
    public async Task<HmrcSandboxReview> ReviewAsync(Guid companyId, Guid actor, HmrcSandboxReviewRequest request, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actor, ct); await ScopeAsync(companyId, ct);
        var c = await ConnectedAsync(companyId, ct);
        var value = await returns.GetAsync(new(companyId, request.VatReturnId), ct);
        var payload = HmrcSandboxEvidence.Payload(value, request.PeriodKey);
        await MatchObligationAsync(c, value, request.PeriodKey, Headers(request.Browser, actor), ct);
        return new(value.Id, request.PeriodKey, value.StartDate, value.EndDate,
            value.Boxes.ToDictionary(x => x.BoxCode, x => x.FilingAmountWithPence!.Value), ReviewHash(c, value, payload), HmrcSandboxEvidence.Declaration);
    }
    public async Task<HmrcSandboxSubmissionDto> QueueAsync(Guid companyId, Guid actor, HmrcSandboxQueueRequest request, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actor, ct); await ScopeAsync(companyId, ct);
        if (!request.DeclarationAccepted) throw Error("hmrc_declaration_required", "Review the nine boxes and accept the sandbox declaration before queuing.");
        var c = await ConnectedAsync(companyId, ct);
        var existing = await db.Set<HmrcSandboxSubmission>().IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.VatRegistrationNumber == c.VatRegistrationNumber && x.PeriodKey == request.PeriodKey, ct);
        if (existing is not null)
        {
            if (existing.VatReturnId != request.VatReturnId || existing.ReviewHash != request.ExpectedReviewHash)
                throw Error("hmrc_period_already_queued", "This sandbox period already has a submission. Review its status; it cannot be replaced or resent.");
            return Map(existing);
        }
        var review = await ReviewAsync(companyId, actor, new(request.VatReturnId, request.PeriodKey, request.Browser), ct);
        if (review.ReviewHash != request.ExpectedReviewHash) throw Error("hmrc_review_changed", "The return or connection changed. Review the updated nine boxes again.");
        var value = await returns.GetAsync(new(companyId, request.VatReturnId), ct);
        var payload = HmrcSandboxEvidence.Payload(value, request.PeriodKey);
        if (ReviewHash(c, value, payload) != review.ReviewHash) throw Error("hmrc_review_changed", "The return changed during review. Refresh it before queuing.");
        var item = new HmrcSandboxSubmission(companyId, value.Id, c.VatRegistrationNumber, request.PeriodKey, review.ReviewHash, payload,
            encryption.Encrypt(companyId, HeadersPurpose, JsonSerializer.Serialize(Headers(request.Browser, actor))), actor, Now);
        db.Set<HmrcSandboxSubmission>().Add(item);
        outbox.Enqueue(companyId, HmrcSandboxSubmissionMessage.Topic, new HmrcSandboxSubmissionMessage(companyId, item.Id), null,
            idempotencyKey: $"hmrc-sandbox:{companyId:N}:{c.VatRegistrationNumber}:{request.PeriodKey}");
        await AuditAsync(companyId, actor, "submission_queued", item.Id, ct); await SaveAsync(ct);
        return Map(item);
    }
    public async Task<IReadOnlyList<HmrcSandboxSubmissionDto>> SubmissionsAsync(Guid companyId, Guid actor, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actor, ct);
        var items = await db.Set<HmrcSandboxSubmission>().IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId).OrderByDescending(x => x.CreatedUtc).Take(100).ToListAsync(ct);
        return items.Select(Map).ToArray();
    }
    public async Task DispatchAsync(Guid companyId, Guid submissionId, CancellationToken ct)
    {
        var item = await SubmissionAsync(companyId, submissionId, ct);
        if (item.Status == HmrcSandboxSubmissionStatuses.Sending)
        {
            // A prior worker could have reached HMRC before it stopped. Never repeat the POST.
            if (item.UpdatedUtc < Now.AddMinutes(-2)) { item.Transition(HmrcSandboxSubmissionStatuses.ReconciliationRequired, Now, "interrupted_attempt"); await SaveAsync(ct); }
            return;
        }
        if (item.Status != HmrcSandboxSubmissionStatuses.Queued) return;
        HmrcSandboxConnection connection;
        Dictionary<string,string> headers;
        try
        {
            var membership = await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.UserId == item.ApprovedBy, ct);
            if (membership is null || membership.Status != CompanyMembershipStatus.Active || !FinanceAccess.CanManageAccounting(membership.Role.ToStorageValue()))
                throw Error("hmrc_approval_no_longer_authorized", "The reviewer no longer has accounting access.");
            await ScopeAsync(companyId, ct); connection = await ConnectedAsync(companyId, ct);
            var value = await returns.GetSandboxDispatchEvidenceAsync(companyId, item.VatReturnId, ct);
            var payload = HmrcSandboxEvidence.Payload(value, item.PeriodKey);
            if (item.ReviewHash != ReviewHash(connection, value, payload)) throw Error("hmrc_review_changed", "Reviewed evidence changed.");
            if (item.CreatedUtc < Now.AddMinutes(-5)) throw Error("hmrc_review_expired", "Sandbox review expired before dispatch. Reconcile or prepare a new test period.");
            headers = JsonSerializer.Deserialize<Dictionary<string,string>>(encryption.Decrypt(companyId, HeadersPurpose, item.ProtectedHeaders))!;
            await MatchObligationAsync(connection, value, item.PeriodKey, headers, ct);
        }
        catch (Exception ex) when (ex is VatReturnOperationException or HmrcSandboxProviderException or UnauthorizedAccessException)
        {
            item.Transition(HmrcSandboxSubmissionStatuses.Blocked, Now, ex is VatReturnOperationException v ? v.Code : "hmrc_preflight_failed");
            await AuditAsync(companyId, item.ApprovedBy, "submission_blocked", item.Id, ct); await SaveAsync(ct); return;
        }
        item.Transition(HmrcSandboxSubmissionStatuses.Sending, Now);
        try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { return; }
        try
        {
            var receipt = await client.SubmitAsync(Token(connection), item.VatRegistrationNumber, item.PayloadJson, headers, ct);
            item.Accept(receipt.ReceiptId, receipt.FormBundleNumber, Now);
        }
        catch (HmrcSandboxProviderException ex)
        { item.Transition(ex.Ambiguous ? HmrcSandboxSubmissionStatuses.ReconciliationRequired : HmrcSandboxSubmissionStatuses.Blocked, Now, ex.Code); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        { item.Transition(HmrcSandboxSubmissionStatuses.ReconciliationRequired, Now, "provider_outcome_unknown"); }
        await AuditAsync(companyId, item.ApprovedBy, "submission_" + item.Status, item.Id, CancellationToken.None);
        await SaveAsync(CancellationToken.None);
    }
    public async Task<HmrcSandboxSubmissionDto> ReconcileAsync(Guid companyId, Guid actor, Guid submissionId, HmrcBrowserEvidence browser, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actor, ct);
        var item = await SubmissionAsync(companyId, submissionId, ct);
        if (item.Status is HmrcSandboxSubmissionStatuses.Accepted or HmrcSandboxSubmissionStatuses.Reconciled) return Map(item);
        if (item.Status == HmrcSandboxSubmissionStatuses.Queued || item.Status == HmrcSandboxSubmissionStatuses.Sending && item.UpdatedUtc > Now.AddMinutes(-2))
            throw Error("hmrc_submission_in_progress", "Wait for the queued submission to finish before reconciling.");
        var c = await ConnectedAsync(companyId, ct);
        if (c.VatRegistrationNumber != item.VatRegistrationNumber) throw Error("hmrc_connection_changed", "Reconnect the original sandbox organisation before reconciling.");
        try
        {
            var retrieved = await client.RetrieveAsync(Token(c), item.VatRegistrationNumber, item.PeriodKey, Headers(browser, actor), ct);
            item.Transition(HmrcSandboxEvidence.Matches(item.PayloadJson, retrieved) ? HmrcSandboxSubmissionStatuses.Reconciled : HmrcSandboxSubmissionStatuses.ReconciliationRequired,
                Now, HmrcSandboxEvidence.Matches(item.PayloadJson, retrieved) ? null : "provider_values_differ");
        }
        catch (HmrcSandboxProviderException ex) { throw Error("hmrc_" + ex.Code, "HMRC has not confirmed the matching sandbox return. No submission was retried."); }
        await AuditAsync(companyId, actor, "submission_reconciled", item.Id, ct); await SaveAsync(ct);
        return Map(item);
    }
    private async Task MatchObligationAsync(HmrcSandboxConnection c, VatReturnDto value, string key, Dictionary<string,string> headers, CancellationToken ct)
    {
        if (value.EndDate.DayNumber - value.StartDate.DayNumber > 365) throw Error("hmrc_date_range", "The return period exceeds the sandbox obligation query range.");
        IReadOnlyList<HmrcSandboxObligation> obligations;
        try { obligations = await client.ObligationsAsync(Token(c), c.VatRegistrationNumber, value.StartDate, value.EndDate, headers, ct); }
        catch (HmrcSandboxProviderException ex) { throw Error("hmrc_" + ex.Code, "HMRC sandbox obligations could not be verified."); }
        if (obligations.Count(x => x.PeriodKey == key && x.Status == "O" && x.Start == value.StartDate && x.End == value.EndDate) != 1)
            throw Error("hmrc_obligation_mismatch", "Select an open sandbox obligation whose dates exactly match the draft VAT return.");
    }
    private async Task AuthorizeAsync(Guid companyId, Guid actor, CancellationToken ct)
    {
        if (user.UserId != actor) throw new UnauthorizedAccessException();
        var m = await memberships.ResolveAsync(companyId, ct);
        if (m is null || m.Status != CompanyMembershipStatus.Active || !FinanceAccess.CanManageAccounting(m.MembershipRole.ToStorageValue())) throw new UnauthorizedAccessException();
    }
    private async Task ScopeAsync(Guid companyId, CancellationToken ct)
    {
        if (await db.Companies.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.Id == companyId && (x.IsTestCompany || x.IsDemoTenant), ct))
            throw Error("hmrc_isolated_pilot_required", "Simulation and demo companies cannot contact HMRC. Use an isolated regular pilot company with sandbox test data.");
        var config = await db.AccountingConfigurations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        if (config?.PolicyPackKey != UnitedKingdomDomesticVatPolicyPack.PackKey || config.BaseCurrency != "GBP")
            throw Error("hmrc_uk_vat_required", "Complete the UK domestic VAT setup before using the sandbox.");
    }
    private Task<HmrcSandboxConnection?> ConnectionAsync(Guid companyId, CancellationToken ct) => db.Set<HmrcSandboxConnection>().IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
    private async Task<HmrcSandboxConnection> ConnectedAsync(Guid companyId, CancellationToken ct)
    {
        RequireConfigured(); var c = await ConnectionAsync(companyId, ct);
        if (c?.ProtectedAccessToken is null || c.TokenExpiresUtc <= Now.AddMinutes(1)) throw Error("hmrc_reconnect_required", "Connect or reconnect your HMRC sandbox test organisation.");
        return c;
    }
    private async Task<HmrcSandboxSubmission> SubmissionAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.Set<HmrcSandboxSubmission>().IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct)
        ?? throw new KeyNotFoundException("The sandbox submission was not found in this company.");
    private string Token(HmrcSandboxConnection c) => encryption.Decrypt(c.CompanyId, TokenPurpose, c.ProtectedAccessToken!);
    private Dictionary<string,string> Headers(HmrcBrowserEvidence browser, Guid actor) => HmrcSandboxEvidence.Headers(browser, actor, Options, Now);
    private static string ReviewHash(HmrcSandboxConnection c, VatReturnDto v, string payload) => HmrcSandboxEvidence.Hash($"{c.CompanyId:N}|{c.Id:N}|{c.Version}|{c.VatRegistrationNumber}|{v.Id:N}|{v.InputHash}|{v.CalculationChecksum}|{v.StartDate:yyyy-MM-dd}|{v.EndDate:yyyy-MM-dd}|{payload}");
    private void RequireConfigured() { if (!Options.IsConfigured) throw Error("hmrc_sandbox_not_configured", "Configure HMRC sandbox credentials and a callback URL before connecting."); }
    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { throw Error("hmrc_state_changed", "The sandbox connection or submission changed. Refresh its status before trying again."); }
    }
    private Task AuditAsync(Guid companyId, Guid actor, string action, Guid target, CancellationToken ct) => audit.WriteAsync(new(companyId,
        AuditActorTypes.User, actor, "finance.hmrc_sandbox." + action, "hmrc_sandbox", target.ToString("D"),
        action.Contains("blocked", StringComparison.Ordinal) || action.Contains("reconciliation_required", StringComparison.Ordinal) ? AuditEventOutcomes.Blocked : AuditEventOutcomes.Succeeded,
        "HMRC sandbox workflow: " + action + ". No live return was filed.", ["vat_returns", "hmrc_sandbox"], new Dictionary<string,string?> { ["environment"] = "sandbox" }, OccurredUtc: Now), ct);
    private static HmrcSandboxSubmissionDto Map(HmrcSandboxSubmission x) => new(x.Id, x.VatReturnId, x.PeriodKey, x.Status, x.CreatedUtc, x.UpdatedUtc, x.ReceiptId, x.FormBundleNumber, x.FailureCode);
    private static string Base64(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static VatReturnOperationException Error(string code, string message) => new(code, message);
}
