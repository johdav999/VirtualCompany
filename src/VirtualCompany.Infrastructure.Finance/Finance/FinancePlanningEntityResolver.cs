using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Application.Tasks;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinancePlanningEntityResolver(
    VirtualCompanyDbContext db,
    IReportingService? reporting = null,
    ICurrentUserAccessor? currentUser = null,
    ICompanyMembershipContextResolver? memberships = null,
    IFinancePaymentReadService? payments = null,
    TimeProvider? clock = null,
    IFinanceBillInboxService? billInbox = null,
    ICompanyTaskQueryService? taskQuery = null,
    IMailboxConnectionService? financeMailbox = null) : IFinancePlanningEntityResolver
{
    private readonly VirtualCompanyDbContext _db = db;

    public async Task<FinanceEntityResolutionResult> ResolveAsync(
        FinanceEntityResolutionRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);
        var referenceType = request.ReferenceType.Trim().ToLowerInvariant();
        var reference = request.ReferenceValue.Trim();
        var take = request.MaximumCandidates + 1;
        IReadOnlyList<FinanceEntityResolutionCandidate> candidates = referenceType switch
        {
            FinancePlanningReferenceTypes.Invoice => await ResolveInvoicesAsync(request.CompanyId, reference, take, cancellationToken),
            FinancePlanningReferenceTypes.CustomerInvoiceDraft => await ResolveCustomerInvoiceDraftAsync(request.CompanyId, reference, cancellationToken),
            FinancePlanningReferenceTypes.StatutoryDocumentSeries => await ResolveStatutoryDocumentSeriesAsync(request.CompanyId, reference, cancellationToken),
            FinancePlanningReferenceTypes.CustomerInvoiceArtifact => await ResolveCustomerInvoiceArtifactAsync(request.CompanyId, reference, cancellationToken),
            FinancePlanningReferenceTypes.CustomerInvoiceDelivery => await ResolveCustomerInvoiceDeliveryAsync(request.CompanyId, reference, cancellationToken),
            FinancePlanningReferenceTypes.CustomerInvoiceSchedule or FinancePlanningReferenceTypes.CustomerReminderDraft or
                FinancePlanningReferenceTypes.CustomerInvoiceCorrection or FinancePlanningReferenceTypes.CustomerPaymentAllocation or
                FinancePlanningReferenceTypes.CustomerCollectionCase or FinancePlanningReferenceTypes.FinanceCollectionOwner =>
                    await ResolveCustomerReceivablesAsync(request.CompanyId, referenceType, reference, cancellationToken),
            FinancePlanningReferenceTypes.Payment => await ResolvePaymentAsync(request.CompanyId, reference, cancellationToken),
            FinancePlanningReferenceTypes.Bill => await ResolveBillsAsync(request.CompanyId, reference, take, cancellationToken),
            FinancePlanningReferenceTypes.SupplierBillInbox => await ResolveInboxItemAsync(request.CompanyId, reference, cancellationToken),
            FinancePlanningReferenceTypes.SupplierBillAttachment => await ResolveSupplierBillAttachmentAsync(request.CompanyId, reference, cancellationToken),
            FinancePlanningReferenceTypes.FinanceMailboxConnection => await ResolveFinanceMailboxAsync(request.CompanyId, reference, cancellationToken),
            FinancePlanningReferenceTypes.FinanceFollowUp => await ResolveFollowUpAsync(request.CompanyId, reference, cancellationToken),
            FinancePlanningReferenceTypes.StatementImportRow or FinancePlanningReferenceTypes.BankTransaction =>
                await ResolveBankEvidenceAsync(request.CompanyId, referenceType, reference, cancellationToken),
            FinancePlanningReferenceTypes.FinanceIssueFollowUp or FinancePlanningReferenceTypes.SupplierSubscription or
                FinancePlanningReferenceTypes.SupplierSubscriptionProposal or FinancePlanningReferenceTypes.PaymentBatch or
                FinancePlanningReferenceTypes.StatementImport or FinancePlanningReferenceTypes.ReconciliationGroup or
                FinancePlanningReferenceTypes.ManualJournalDraft or FinancePlanningReferenceTypes.CloseInstance =>
                    await ResolveAreaRecordAsync(request.CompanyId, referenceType, reference, cancellationToken),
            FinancePlanningReferenceTypes.AssignedAgent => await ResolveAssignedAgentAsync(request.CompanyId, reference, take, cancellationToken),
            FinancePlanningReferenceTypes.Customer => await ResolveCounterpartiesAsync(request.CompanyId, reference, "customer", take, cancellationToken),
            FinancePlanningReferenceTypes.Supplier => await ResolveCounterpartiesAsync(request.CompanyId, reference, "supplier", take, cancellationToken),
            FinancePlanningReferenceTypes.FiscalPeriod => await ResolvePeriodsAsync(request.CompanyId, reference, take, cancellationToken),
            FinancePlanningReferenceTypes.Migration => await ResolveMigrationsAsync(request.CompanyId, reference, take, cancellationToken),
            FinancePlanningReferenceTypes.Account => await ResolveAccountsAsync(request.CompanyId, reference, take, cancellationToken),
            FinancePlanningReferenceTypes.Journal => await ResolveJournalsAsync(request.CompanyId, reference, take, cancellationToken),
            FinancePlanningReferenceTypes.VoucherSeries => await ResolveVoucherSeriesAsync(request.CompanyId, reference, take, cancellationToken),
            FinancePlanningReferenceTypes.ReportDefinition => await ResolveReportDefinitionsAsync(request.CompanyId, reference, take, cancellationToken),
            FinancePlanningReferenceTypes.ReportLine => await ResolveReportLinesAsync(request.CompanyId, reference, take, cancellationToken),
            FinancePlanningReferenceTypes.ReportRun => await ResolveReportRunAsync(request.CompanyId, reference, cancellationToken),
            FinancePlanningReferenceTypes.ReportSchedule => await ResolveReportScheduleAsync(request.CompanyId, reference, cancellationToken),
            FinancePlanningReferenceTypes.ForecastVersion => await ResolveForecastVersionsAsync(request.CompanyId, reference, take, cancellationToken),
            _ => []
        };

        var state = candidates.Count switch
        {
            0 => FinanceEntityResolutionStates.NotFound,
            1 => FinanceEntityResolutionStates.Resolved,
            _ => FinanceEntityResolutionStates.Ambiguous
        };
        return new FinanceEntityResolutionResult(state, referenceType, reference, candidates.Take(request.MaximumCandidates).ToArray());
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveCustomerInvoiceDraftAsync(
        Guid companyId, string reference, CancellationToken ct)
    {
        if (!Guid.TryParse(reference, out var draftId) || draftId == Guid.Empty || !await HasAccountingViewAsync(companyId, ct))
            return [];

        var draft = await _db.CustomerInvoiceDrafts.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.Id == draftId)
            .Select(item => new { item.Id, item.Version, item.ResultHash, item.Status, item.UpdatedUtc })
            .SingleOrDefaultAsync(ct);
        return draft is null ? [] :
        [
            new(FinancePlanningReferenceTypes.CustomerInvoiceDraft, draft.Id.ToString("D"),
                $"customer_invoice_draft:{draft.Id:D}",
                $"{draft.Version.ToString(CultureInfo.InvariantCulture)}:{draft.ResultHash}:{draft.Status}",
                draft.UpdatedUtc, EvidenceLabel("Accessible customer invoice draft", "Tillgängligt kundfakturautkast"))
        ];
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveBankEvidenceAsync(
        Guid companyId, string type, string reference, CancellationToken ct)
    {
        if (!Guid.TryParse(reference, out var id) || id == Guid.Empty || !await HasAccountingViewAsync(companyId, ct))
            return [];
        if (type == FinancePlanningReferenceTypes.BankTransaction)
        {
            var bank = await _db.BankTransactions.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.CompanyId == companyId && row.Id == id)
                .Select(row => new { row.SourceVersion, row.UpdatedUtc }).SingleOrDefaultAsync(ct);
            return bank is null ? [] :
            [new(type, id.ToString("D"), $"bank_transaction:{id:D}", bank.SourceVersion.ToString(CultureInfo.InvariantCulture),
                bank.UpdatedUtc, EvidenceLabel("Accessible bank transaction", "Tillgänglig banktransaktion"))];
        }

        var source = await (from row in _db.BankStatementImportJobRows.IgnoreQueryFilters().AsNoTracking()
                            join job in _db.BankStatementImportJobs.IgnoreQueryFilters().AsNoTracking() on row.JobId equals job.Id
                            where row.CompanyId == companyId && job.CompanyId == companyId && row.Id == id
                            select new { job.Version, job.UpdatedUtc, row.RowHash, row.Outcome }).SingleOrDefaultAsync(ct);
        return source is null ? [] :
        [new(type, id.ToString("D"), $"statement_import_row:{id:D}", $"{source.Version}:{source.RowHash}:{source.Outcome}",
            source.UpdatedUtc, EvidenceLabel("Accessible statement import row", "Tillgänglig kontoutdragsrad"))];
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveStatutoryDocumentSeriesAsync(
        Guid companyId, string reference, CancellationToken ct)
    {
        if (!Guid.TryParse(reference, out var seriesId) || seriesId == Guid.Empty || !await HasAccountingViewAsync(companyId, ct))
            return [];

        var series = await _db.StatutoryDocumentSeries.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.Id == seriesId && item.IsActive &&
                (item.DocumentType == StatutoryDocumentTypes.CustomerInvoice || item.DocumentType == StatutoryDocumentTypes.CustomerCredit))
            .Select(item => new { item.Id, item.Version, item.UpdatedUtc })
            .SingleOrDefaultAsync(ct);
        return series is null ? [] :
        [
            new(FinancePlanningReferenceTypes.StatutoryDocumentSeries, series.Id.ToString("D"),
                $"statutory_document_series:{series.Id:D}", series.Version.ToString(CultureInfo.InvariantCulture), series.UpdatedUtc,
                EvidenceLabel("Accessible customer invoice number series", "Tillgänglig nummerserie för kundfakturor"))
        ];
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveCustomerInvoiceArtifactAsync(
        Guid companyId, string reference, CancellationToken ct)
    {
        if (!Guid.TryParse(reference, out var artifactId) || artifactId == Guid.Empty || !await HasAccountingViewAsync(companyId, ct))
            return [];

        var artifact = await _db.CustomerInvoiceRenderedArtifacts.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.Id == artifactId)
            .Select(item => new { item.Id, item.Status, item.ContentHash, item.UpdatedUtc })
            .SingleOrDefaultAsync(ct);
        return artifact is null ? [] :
        [
            new(FinancePlanningReferenceTypes.CustomerInvoiceArtifact, artifact.Id.ToString("D"),
                $"customer_invoice_artifact:{artifact.Id:D}", $"{artifact.Status}:{artifact.ContentHash}:{artifact.UpdatedUtc.Ticks}",
                artifact.UpdatedUtc, EvidenceLabel("Accessible customer invoice PDF", "Tillgänglig PDF för kundfaktura"))
        ];
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveCustomerInvoiceDeliveryAsync(
        Guid companyId, string reference, CancellationToken ct)
    {
        if (!Guid.TryParse(reference, out var deliveryId) || deliveryId == Guid.Empty || !await HasAccountingViewAsync(companyId, ct))
            return [];

        var email = await _db.CustomerInvoiceEmailDeliveries.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.Id == deliveryId)
            .Select(item => new { item.Id, item.Status, item.UpdatedUtc, Channel = CustomerInvoiceDeliveryChannels.Email, Provider = (string?)null })
            .SingleOrDefaultAsync(ct);
        var electronic = await _db.CustomerInvoiceElectronicDeliveries.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.Id == deliveryId)
            .Select(item => new { item.Id, item.Status, item.UpdatedUtc, Channel = CustomerInvoiceDeliveryChannels.Peppol, Provider = (string?)item.ProviderKey })
            .SingleOrDefaultAsync(ct);
        return new[] { email, electronic }.Where(item => item is not null).Select(item => new FinanceEntityResolutionCandidate(
            FinancePlanningReferenceTypes.CustomerInvoiceDelivery, item!.Id.ToString("D"),
            $"customer_invoice_delivery:{item.Channel}:{item.Id:D}",
            $"{item.Channel}:{item.Provider}:{item.Status}:{item.UpdatedUtc.Ticks}", item.UpdatedUtc,
            item.Channel == CustomerInvoiceDeliveryChannels.Email
                ? EvidenceLabel("Accessible invoice email delivery", "Tillgänglig fakturaleverans via e-post")
                : EvidenceLabel("Accessible Peppol invoice delivery", "Tillgänglig fakturaleverans via Peppol"))).ToArray();
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolvePaymentAsync(
        Guid companyId, string reference, CancellationToken ct)
    {
        if (!Guid.TryParse(reference, out var paymentId) || paymentId == Guid.Empty ||
            payments is null || !await HasAccountingViewAsync(companyId, ct))
            return [];

        try
        {
            var payment = await payments.GetPaymentDetailAsync(new(companyId, paymentId), ct);
            return payment is not { PaymentType: PaymentTypes.Incoming } || payment.CompanyId != companyId ? [] :
            [
                new(FinancePlanningReferenceTypes.Payment, payment.Id.ToString("D"), $"payment:{payment.Id:D}",
                    $"{payment.Status}:{payment.Source}:{payment.UpdatedUtc.Ticks}", payment.UpdatedUtc,
                    EvidenceLabel("Accessible incoming payment", "Tillgänglig inkommande betalning"))
            ];
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or FinanceNotInitializedException)
        {
            return [];
        }
    }

    private async Task<bool> HasAccountingViewAsync(Guid companyId, CancellationToken ct) =>
        currentUser?.IsAuthenticated == true && currentUser.UserId is Guid actorId && memberships is not null &&
        await memberships.ResolveAsync(companyId, ct) is { } member && member.CompanyId == companyId && member.UserId == actorId &&
        member.Status == CompanyMembershipStatus.Active && FinanceAccess.CanViewAccounting(member.MembershipRole.ToStorageValue());

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveReportRunAsync(
        Guid companyId, string reference, CancellationToken ct)
    {
        if (!Guid.TryParse(reference, out var runId) || runId == Guid.Empty ||
            currentUser?.IsAuthenticated != true || currentUser.UserId is not Guid actorId || reporting is null)
            return [];

        try
        {
            var run = await reporting.GetRunAsync(companyId, actorId, runId, ct);
            if (!FinanceReportRunScope.Contains(companyId, run)) return [];
            var sourceVersion = $"{run.Summary.Status}:{run.Summary.Checksum}:{run.Summary.FailureCode}";
            return
            [
                new(FinancePlanningReferenceTypes.ReportRun, run.Summary.Id.ToString("D"),
                    $"report_run:{run.Summary.Id:D}", sourceVersion,
                    run.Summary.CompletedUtc ?? run.Summary.CreatedUtc,
                    EvidenceLabel("Accessible Finance report run", "Tillgänglig ekonomirapportkörning"))
            ];
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or KeyNotFoundException or ReportingException or JsonException)
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveForecastVersionsAsync(Guid company, string reference, int take, CancellationToken ct) =>
        await _db.FinanceForecastRevisions.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == company && (x.Name == reference || x.NativeVersion == reference))
            .OrderByDescending(x => x.SavedUtc).ThenBy(x => x.Id).Take(take).Select(x => new FinanceEntityResolutionCandidate(
                FinancePlanningReferenceTypes.ForecastVersion, x.Id.ToString(), "finance_forecast_revision:" + x.Id, x.Checksum, x.SavedUtc,
                "Accessible retained forecast version; explicit future assumptions, never posted actuals")).ToArrayAsync(ct);

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveReportScheduleAsync(
        Guid companyId, string reference, CancellationToken ct)
    {
        if (!Guid.TryParse(reference, out var scheduleId) || scheduleId == Guid.Empty ||
            currentUser?.IsAuthenticated != true || currentUser.UserId is not Guid actorId || reporting is null)
            return [];

        try
        {
            var schedules = await reporting.GetSchedulesAsync(companyId, actorId, ct);
            var schedule = schedules.SingleOrDefault(item =>
                item.Id == scheduleId && FinanceReportRunScope.ContainsReportKeys(item.ReportKeys));
            if (schedule is null) return [];
            return
            [
                new(FinancePlanningReferenceTypes.ReportSchedule, scheduleId.ToString("D"), $"report_schedule:{scheduleId:D}",
                    schedule.Version.ToString(CultureInfo.InvariantCulture), (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime,
                    EvidenceLabel("Accessible Finance report schedule", "Tillgängligt ekonomirapportschema"))
            ];
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ReportingException or JsonException)
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveInboxItemAsync(Guid companyId, string reference, CancellationToken ct)
    {
        if (billInbox is null || !Guid.TryParse(reference, out var id)) return [];
        var item = await billInbox.ReadAgentReviewAsync(new(companyId, id), ct);
        return item is null ? [] :
        [
            new(FinancePlanningReferenceTypes.SupplierBillInbox, id.ToString("D"), $"supplier_bill_inbox:{id:D}", item.ReviewHash,
                (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime,
                EvidenceLabel("Accessible supplier bill inbox item", "Tillgänglig leverantörsfaktura i inkorgen"))
        ];
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveSupplierBillAttachmentAsync(
        Guid companyId, string reference, CancellationToken ct)
    {
        if (!Guid.TryParse(reference, out var id) || !await HasAccountingViewAsync(companyId, ct))
            return [];
        var attachment = await _db.EmailAttachmentSnapshots.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.Id == id && item.MimeType == "application/pdf")
            .Select(item => new { item.Id, item.ContentHash }).SingleOrDefaultAsync(ct);
        return attachment is not { ContentHash.Length: 64 } ? [] :
        [
            new(FinancePlanningReferenceTypes.SupplierBillAttachment, id.ToString("D"), $"supplier_bill_attachment:{id:D}",
                attachment.ContentHash, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime,
                EvidenceLabel("Accessible supplier bill PDF evidence", "Tillgängligt PDF-underlag för leverantörsfaktura"))
        ];
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveFinanceMailboxAsync(
        Guid companyId, string reference, CancellationToken ct)
    {
        if (financeMailbox is null || currentUser?.UserId is not Guid userId || !Guid.TryParse(reference, out var id))
            return [];
        var connection = await financeMailbox.GetStatusAsync(new(companyId, userId), ct);
        return connection.MailboxConnectionId != id ? [] :
        [
            new(FinancePlanningReferenceTypes.FinanceMailboxConnection, id.ToString("D"), $"finance_mailbox_connection:{id:D}",
                connection.ConnectionStatus, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime,
                EvidenceLabel("Accessible Finance mailbox connection", "Tillgänglig anslutning till ekonomiinkorgen"))
        ];
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveFollowUpAsync(Guid companyId, string reference, CancellationToken ct)
    {
        if (taskQuery is null || !Guid.TryParse(reference, out var id)) return [];
        try
        {
            var task = await taskQuery.GetByIdAsync(companyId, new(id), ct);
            return task.Type != FinanceCashOverviewAgentToolIds.FollowUpTaskType ? [] :
            [
                new(FinancePlanningReferenceTypes.FinanceFollowUp, id.ToString("D"), $"work_task:{id:D}",
                    task.UpdatedAt.ToString("O", CultureInfo.InvariantCulture), task.UpdatedAt,
                    EvidenceLabel("Accessible Finance follow-up", "Tillgänglig ekonomiuppföljning"))
            ];
        }
        catch (Exception ex) when (ex is KeyNotFoundException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveAssignedAgentAsync(
        Guid companyId, string reference, int take, CancellationToken ct)
    {
        Guid? id = Guid.TryParse(reference, out var parsedId) ? parsedId : null;
        var rows = await _db.Agents.IgnoreQueryFilters().AsNoTracking().Where(row => row.CompanyId == companyId &&
            row.Status == AgentStatus.Active && (row.Id == id || row.DisplayName == reference))
            .OrderBy(row => row.Id).Take(take).Select(row => new { row.Id, row.DisplayName, row.UpdatedUtc }).ToArrayAsync(ct);
        return rows.Select(row => new FinanceEntityResolutionCandidate(FinancePlanningReferenceTypes.AssignedAgent, row.Id.ToString("D"),
            $"agent:{row.Id:D}", row.UpdatedUtc.Ticks.ToString(CultureInfo.InvariantCulture), row.UpdatedUtc, row.DisplayName)).ToArray();
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveInvoicesAsync(
        Guid companyId, string reference, int take, CancellationToken cancellationToken)
    {
        Guid? id = Guid.TryParse(reference, out var parsedId) ? parsedId : null;
        return await _db.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CompanyId == companyId && (row.InvoiceNumber == reference || row.Id == id))
            .OrderBy(row => row.Id)
            .Take(take)
            .Select(row => new FinanceEntityResolutionCandidate(
                FinancePlanningReferenceTypes.Invoice,
                row.Id.ToString(),
                "finance_invoice:" + row.Id,
                row.UpdatedUtc.Ticks.ToString(CultureInfo.InvariantCulture),
                row.UpdatedUtc,
                "Accessible invoice match"))
            .ToArrayAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveBillsAsync(
        Guid companyId, string reference, int take, CancellationToken cancellationToken)
    {
        Guid? id = Guid.TryParse(reference, out var parsedId) ? parsedId : null;
        return await _db.FinanceBills.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CompanyId == companyId && (row.BillNumber == reference || row.Id == id))
            .OrderBy(row => row.Id)
            .Take(take)
            .Select(row => new FinanceEntityResolutionCandidate(
                FinancePlanningReferenceTypes.Bill,
                row.Id.ToString(),
                "finance_bill:" + row.Id,
                row.UpdatedUtc.Ticks.ToString(CultureInfo.InvariantCulture),
                row.UpdatedUtc,
                "Accessible supplier bill match"))
            .ToArrayAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveCounterpartiesAsync(
        Guid companyId, string reference, string type, int take, CancellationToken cancellationToken) =>
        await _db.FinanceCounterparties.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CompanyId == companyId && row.CounterpartyType == type &&
                          row.MergedIntoCounterpartyId == null && row.Name == reference)
            .OrderBy(row => row.Id)
            .Take(take)
            .Select(row => new FinanceEntityResolutionCandidate(
                type,
                row.Id.ToString(),
                "finance_counterparty:" + row.Id,
                row.UpdatedUtc.Ticks.ToString(CultureInfo.InvariantCulture),
                row.UpdatedUtc,
                type == "customer" ? "Accessible customer match" : "Accessible supplier match"))
            .ToArrayAsync(cancellationToken);

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolvePeriodsAsync(
        Guid companyId, string reference, int take, CancellationToken cancellationToken)
    {
        var hasId = Guid.TryParse(reference, out var requestedId);
        return await _db.FiscalPeriods.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CompanyId == companyId && (row.Name == reference || hasId && row.Id == requestedId))
            .OrderBy(row => row.Id)
            .Take(take)
            .Select(row => new FinanceEntityResolutionCandidate(
                FinancePlanningReferenceTypes.FiscalPeriod,
                row.Id.ToString(),
                "fiscal_period:" + row.Id,
                row.UpdatedUtc.Ticks.ToString(CultureInfo.InvariantCulture),
                row.UpdatedUtc,
                "Accessible fiscal period match"))
            .ToArrayAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveMigrationsAsync(
        Guid companyId, string reference, int take, CancellationToken cancellationToken)
    {
        var hasId = Guid.TryParse(reference, out var id);
        return await _db.AccountingProviderSwitches.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CompanyId == companyId &&
                          (hasId ? row.Id == id : row.CorrelationId == reference))
            .OrderBy(row => row.Id)
            .Take(take)
            .Select(row => new FinanceEntityResolutionCandidate(
                FinancePlanningReferenceTypes.Migration,
                row.Id.ToString(),
                "accounting_provider_switch:" + row.Id,
                row.Version.ToString(CultureInfo.InvariantCulture) + ":" +
                row.UpdatedUtc.Ticks.ToString(CultureInfo.InvariantCulture),
                row.UpdatedUtc,
                "Accessible accounting migration match"))
            .ToArrayAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveAccountsAsync(
        Guid companyId, string reference, int take, CancellationToken cancellationToken)
    {
        var exact = Guid.TryParse(reference, out var id);
        if (exact && (id == Guid.Empty || !await HasAccountingViewAsync(companyId, cancellationToken)))
            return [];
        return await _db.FinanceAccounts.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CompanyId == companyId && (exact ? row.Id == id : row.Code == reference || row.Name == reference))
            .OrderBy(row => row.Code).ThenBy(row => row.Id).Take(take)
            .Select(row => new FinanceEntityResolutionCandidate(FinancePlanningReferenceTypes.Account,
                row.Id.ToString(), "finance_account:" + row.Id,
                row.LifecycleVersion.ToString(CultureInfo.InvariantCulture) + ":" + row.UpdatedUtc.Ticks,
                row.UpdatedUtc, "Accessible account " + row.Code))
            .ToArrayAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveJournalsAsync(
        Guid companyId, string reference, int take, CancellationToken cancellationToken) =>
        await _db.LedgerEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CompanyId == companyId && row.EntryNumber == reference)
            .OrderBy(row => row.Id).Take(take)
            .Select(row => new FinanceEntityResolutionCandidate(FinancePlanningReferenceTypes.Journal,
                row.Id.ToString(), "ledger_entry:" + row.Id, row.UpdatedUtc.Ticks.ToString(), row.UpdatedUtc,
                "Accessible posted journal " + row.EntryNumber))
            .ToArrayAsync(cancellationToken);

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveVoucherSeriesAsync(
        Guid companyId, string reference, int take, CancellationToken cancellationToken) =>
        await _db.VoucherSeries.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CompanyId == companyId && (row.Code == reference || row.DisplayName == reference))
            .OrderBy(row => row.Code).ThenBy(row => row.Id).Take(take)
            .Select(row => new FinanceEntityResolutionCandidate(FinancePlanningReferenceTypes.VoucherSeries,
                row.Id.ToString(), "voucher_series:" + row.Id, row.UpdatedUtc.Ticks.ToString(), row.UpdatedUtc,
                "Accessible voucher series " + row.Code))
            .ToArrayAsync(cancellationToken);

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveReportDefinitionsAsync(
        Guid companyId, string reference, int take, CancellationToken cancellationToken) =>
        await _db.ReportDefinitions.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CompanyId == companyId && (row.Code == reference || row.Name == reference))
            .OrderBy(row => row.Code).ThenBy(row => row.Id).Take(take)
            .Select(row => new FinanceEntityResolutionCandidate(FinancePlanningReferenceTypes.ReportDefinition,
                row.Id.ToString(), "report_definition:" + row.Id, row.CreatedUtc.Ticks.ToString(), row.CreatedUtc,
                "Accessible report definition " + row.Code))
            .ToArrayAsync(cancellationToken);

    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveReportLinesAsync(
        Guid companyId, string reference, int take, CancellationToken cancellationToken) =>
        await _db.ReportDefinitionLines.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CompanyId == companyId && (row.Code == reference || row.Label == reference))
            .OrderBy(row => row.Code).ThenBy(row => row.Id).Take(take)
            .Select(row => new FinanceEntityResolutionCandidate(FinancePlanningReferenceTypes.ReportLine,
                row.Id.ToString(), "report_definition_line:" + row.Id, row.VersionId.ToString(),
                row.Version.UpdatedUtc, "Accessible report line " + row.Code))
            .ToArrayAsync(cancellationToken);

    private static string EvidenceLabel(string en, string sv) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? sv : en;

    private static void Validate(FinanceEntityResolutionRequest request)
    {
        if (request.CompanyId == Guid.Empty)
        {
            throw new ArgumentException("CompanyId is required.", nameof(request));
        }
        if (!FinancePlanningReferenceTypes.All.Contains(request.ReferenceType?.Trim().ToLowerInvariant() ?? string.Empty))
        {
            throw new ArgumentOutOfRangeException(nameof(request.ReferenceType));
        }
        if (string.IsNullOrWhiteSpace(request.ReferenceValue) || request.ReferenceValue.Trim().Length > 128)
        {
            throw new ArgumentException("A bounded Finance entity reference is required.", nameof(request.ReferenceValue));
        }
        if (request.MaximumCandidates is < 1 or > 20)
        {
            throw new ArgumentOutOfRangeException(nameof(request.MaximumCandidates));
        }
    }
}
