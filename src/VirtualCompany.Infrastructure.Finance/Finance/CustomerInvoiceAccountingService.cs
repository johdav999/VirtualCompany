using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class CustomerInvoiceAccountingService : ICustomerInvoiceAccountingService
{
    private readonly VirtualCompanyDbContext _dbContext;
    private readonly CustomerInvoiceAccountingPolicy _policy;
    private readonly IAccountingPostingService _postingService;
    private readonly IAccountingJournalReadService _journalReadService;
    private readonly IAuditEventWriter _audit;
    private readonly TimeProvider _timeProvider;
    private readonly IAccountingPolicyPackResolver _packResolver;
    private readonly IExchangeRateService? _exchangeRates;

    public CustomerInvoiceAccountingService(
        VirtualCompanyDbContext dbContext,
        CustomerInvoiceAccountingPolicy policy,
        IAccountingPostingService postingService,
        IAccountingJournalReadService journalReadService,
        IAuditEventWriter audit,
        TimeProvider timeProvider,
        IAccountingPolicyPackResolver packResolver,
        IExchangeRateService? exchangeRates = null)
    {
        _dbContext = dbContext;
        _policy = policy;
        _postingService = postingService;
        _journalReadService = journalReadService;
        _audit = audit;
        _timeProvider = timeProvider;
        _packResolver = packResolver;
        _exchangeRates = exchangeRates;
    }

    public Task<CustomerInvoiceAccountingPreviewDto> PreviewAsync(
        PreviewCustomerInvoiceAccountingQuery query, CancellationToken cancellationToken) =>
        _policy.PreviewAsync(query, cancellationToken);

    public async Task<CustomerInvoiceAccountingReferenceDataDto> GetReferenceDataAsync(
        GetCustomerInvoiceAccountingQuery query, CancellationToken cancellationToken)
    {
        var invoice = await _dbContext.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == query.CompanyId && x.Id == query.InvoiceId, cancellationToken)
            ?? throw Error(CustomerInvoiceAccountingReasonCodes.InvoiceNotFound, "The customer invoice could not be found.");
        var configuration = await _dbContext.AccountingConfigurations.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == query.CompanyId, cancellationToken)
            ?? throw Error(CustomerInvoiceAccountingReasonCodes.ConfigurationUnavailable, "Complete accounting setup before preparing this invoice.");
        var pack = _packResolver.Resolve(configuration.PolicyPackKey, configuration.PolicyPackVersion);
        var issueDate = DateOnly.FromDateTime(invoice.IssuedUtc);
        var periods = await _dbContext.FiscalPeriods.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == query.CompanyId && !x.IsClosed && !x.IsReportingLocked)
            .OrderBy(x => x.StartUtc)
            .Select(x => new CustomerInvoiceAccountingPeriodOptionDto(x.Id, x.Name,
                DateOnly.FromDateTime(x.StartUtc), DateOnly.FromDateTime(x.EndUtc).AddDays(-1)))
            .ToListAsync(cancellationToken);
        var series = await _dbContext.VoucherSeries.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == query.CompanyId && x.IsActive).OrderBy(x => x.Code)
            .Select(x => new CustomerInvoiceAccountingVoucherSeriesOptionDto(x.Code, x.DisplayName))
            .ToListAsync(cancellationToken);
        var rules = pack.Definition.TaxRules.Where(x => x.EffectiveFrom <= issueDate)
            .Select(x => new CustomerInvoiceAccountingTaxRuleOptionDto(x.Key, x.DisplayName, x.Rate, x.AmountMethod, x.EffectiveFrom))
            .ToArray();
        var defaultRule = rules.FirstOrDefault(x => x.AmountMethod == CustomerInvoiceTaxMethodValues.Exempt) ?? rules.FirstOrDefault();
        var defaultPeriod = periods.FirstOrDefault(x => issueDate >= x.StartDate && issueDate <= x.EndDate);
        return new(invoice.Id, invoice.Currency, configuration.BaseCurrency, Math.Abs(invoice.Amount), rules, periods,
            series, defaultRule?.Key, defaultPeriod?.Id, series.FirstOrDefault(x => x.Code == "G")?.Code ?? series.FirstOrDefault()?.Code);
    }

    public async Task<CustomerInvoiceAccountingSubmissionResult> SubmitAsync(
        SubmitCustomerInvoiceAccountingCommand command, CancellationToken cancellationToken)
    {
        ValidateActor(command.CompanyId, command.InvoiceId, command.ActorUserId);
        if (string.IsNullOrWhiteSpace(command.IdempotencyKey))
            throw Error(CustomerInvoiceAccountingReasonCodes.RequiredFieldMissing, "An idempotency key is required.");

        var plan = await _policy.BuildPlanAsync(
            new(command.CompanyId, command.InvoiceId, command.Input, command.ActorUserId), cancellationToken);
        if (!plan.IsReady)
        {
            var first = plan.Issues.First(x => x.IsBlocking);
            if (first.ReasonCode == CustomerInvoiceAccountingReasonCodes.TaxRuleUnsupported)
                await RecordBlockedTaxDecisionAsync(command.CompanyId, command.InvoiceId, command.ActorUserId,
                    command.CorrelationId, plan, first, cancellationToken);
            throw Error(first.ReasonCode, first.Explanation);
        }

        var profile = await _dbContext.CustomerInvoiceAccountingProfiles.IgnoreQueryFilters()
            .Include(x => x.Lines).Include(x => x.ApprovalRequest)
            .SingleOrDefaultAsync(x => x.CompanyId == command.CompanyId && x.InvoiceId == command.InvoiceId, cancellationToken);
        if (profile?.Status == CustomerInvoiceAccountingStatuses.Posted)
            throw Error(CustomerInvoiceAccountingReasonCodes.AlreadyPosted, "This invoice is already posted to the native ledger.", true);
        if (profile is not null && command.ExpectedVersion.HasValue && profile.Version != command.ExpectedVersion.Value)
            throw Error(CustomerInvoiceAccountingReasonCodes.VersionConflict, "The invoice accounting details changed. Reload them before continuing.", true);
        var factsUnchanged = profile is not null &&
            string.Equals(profile.PayloadHash, plan.PayloadHash, StringComparison.OrdinalIgnoreCase);
        if (factsUnchanged && profile!.ApprovalRequestId.HasValue)
            return new(await MapStateAsync(profile, cancellationToken), profile.ApprovalRequestId.Value, true);

        var retainedCurrency = await RetainCurrencyFactsAsync(plan, command.ActorUserId,
            command.CorrelationId, cancellationToken);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (profile is null)
        {
            profile = new CustomerInvoiceAccountingProfile(Guid.NewGuid(), command.CompanyId, command.InvoiceId,
                plan.FiscalPeriodId, plan.VoucherSeriesCode, plan.Invoice.Currency, plan.Configuration!.BaseCurrency,
                plan.ExchangeRate, plan.NetAmount, plan.TaxAmount, plan.GrossAmount, plan.NetBaseAmount,
                plan.TaxBaseAmount, plan.GrossBaseAmount, plan.RoundingBaseAmount, plan.ReceivableAccountId,
                plan.RevenueAccountId, plan.TaxMethod, plan.Configuration.PolicyPackKey,
                plan.Configuration.PolicyPackVersion, plan.PolicyPack!.DefinitionHash,
                plan.ExistingProfile?.OriginalInvoiceId, command.ActorUserId, now);
            _dbContext.CustomerInvoiceAccountingProfiles.Add(profile);
        }
        else if (!factsUnchanged)
        {
            if (profile.ApprovalRequest is { Status: ApprovalRequestStatus.Pending })
                profile.ApprovalRequest.MarkCancelled("The invoice accounting facts changed and require a new approval.");
            _dbContext.CustomerInvoiceAccountingLines.RemoveRange(profile.Lines);
            profile.Lines.Clear();
            profile.ReplaceFacts(plan.FiscalPeriodId, plan.VoucherSeriesCode, plan.Invoice.Currency,
                plan.Configuration!.BaseCurrency, plan.ExchangeRate, plan.NetAmount, plan.TaxAmount, plan.GrossAmount,
                plan.NetBaseAmount, plan.TaxBaseAmount, plan.GrossBaseAmount, plan.RoundingBaseAmount,
                plan.ReceivableAccountId, plan.RevenueAccountId, plan.TaxMethod, plan.Configuration.PolicyPackKey,
                plan.Configuration.PolicyPackVersion, plan.PolicyPack!.DefinitionHash,
                profile.OriginalInvoiceId, command.ActorUserId, now);
        }

        if (!factsUnchanged)
        {
            profile.SetPayloadHash(plan.PayloadHash);
            foreach (var line in plan.Lines)
                profile.Lines.Add(new CustomerInvoiceAccountingLine(Guid.NewGuid(), command.CompanyId, profile.Id,
                    line.Sequence, line.Description, line.TaxRuleKey, line.TaxMethod, line.TaxRate,
                    line.NetAmount, line.TaxAmount, line.GrossAmount, line.NetBaseAmount, line.TaxBaseAmount,
                    line.TaxPayableAccountId, SerializeTaxFacts(line, plan, command.ActorUserId)));
        }
        profile.BindCurrencyFacts(retainedCurrency.ConversionId, plan.ExchangeRateDate,
            plan.ExchangeRatePurpose, plan.ExchangeRateIdentity, retainedCurrency.RoundingResidual,
            retainedCurrency.Provenance, command.ActorUserId, now);

        var approval = ApprovalRequest.CreateForTarget(Guid.NewGuid(), command.CompanyId,
            ApprovalTargetEntityType.CustomerInvoiceAccounting, profile.Id, AuditActorTypes.User,
            command.ActorUserId, "customer_invoice_accounting_posting",
            new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
            {
                ["sourceVersion"] = JsonValue.Create(profile.Version.ToString(CultureInfo.InvariantCulture)),
                ["payloadHash"] = JsonValue.Create(profile.PayloadHash),
                ["invoiceId"] = JsonValue.Create(command.InvoiceId.ToString("N")),
                ["grossBaseAmount"] = JsonValue.Create(profile.GrossBaseAmount),
                ["exchangeRateIdentity"] = JsonValue.Create(profile.ExchangeRateIdentity),
                ["exchangeRateConversionId"] = JsonValue.Create(profile.ExchangeRateConversionId?.ToString("N")),
                ["idempotencyKey"] = JsonValue.Create(command.IdempotencyKey.Trim())
            }, null, null,
            [new ApprovalStepDefinition(1, ApprovalStepApproverType.Role, "finance_approver")]);
        _dbContext.ApprovalRequests.Add(approval);
        profile.BindApproval(approval.Id, command.ActorUserId, now);
        await _audit.WriteAsync(new AuditEventWriteRequest(command.CompanyId, AuditActorTypes.User,
            command.ActorUserId, AuditEventActions.AccountingCustomerInvoiceApprovalRequested,
            AuditTargetTypes.CustomerInvoiceAccounting, profile.Id.ToString("N"), AuditEventOutcomes.Succeeded,
            "Approval was requested for the exact customer invoice accounting facts.",
            ["finance_invoice", "accounting_configuration", "accounting_policy_pack"],
            new Dictionary<string, string?>
            {
                ["invoiceId"] = command.InvoiceId.ToString("N"),
                ["sourceVersion"] = profile.Version.ToString(CultureInfo.InvariantCulture),
                ["payloadHash"] = profile.PayloadHash
                , ["exchangeRateIdentity"] = profile.ExchangeRateIdentity
                , ["exchangeRateConversionId"] = profile.ExchangeRateConversionId?.ToString("N")
            }, command.CorrelationId, now), cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return new(await MapStateAsync(profile, cancellationToken), approval.Id, false);
    }

    public async Task<CustomerInvoiceAccountingPostingResult> PostAsync(
        PostCustomerInvoiceAccountingCommand command, CancellationToken cancellationToken)
    {
        ValidateActor(command.CompanyId, command.InvoiceId, command.ActorUserId);
        var profile = await LoadProfileAsync(command.CompanyId, command.InvoiceId, cancellationToken);
        if (profile.Version != command.ExpectedVersion)
            throw Error(CustomerInvoiceAccountingReasonCodes.VersionConflict, "The approved invoice accounting version is no longer current.", true);
        if (profile.ApprovalRequest is null)
            throw Error(CustomerInvoiceAccountingReasonCodes.ApprovalRequired, "Submit the invoice accounting entry for approval first.");
        if (profile.ApprovalRequest.Status == ApprovalRequestStatus.Pending)
            throw Error(CustomerInvoiceAccountingReasonCodes.ApprovalPending, "This invoice accounting entry is waiting for approval.");
        if (profile.ApprovalRequest.Status != ApprovalRequestStatus.Approved || !ApprovalMatches(profile))
            throw Error(CustomerInvoiceAccountingReasonCodes.ApprovalStale, "The accounting approval is stale or no longer approved.", true);

        var proposed = await BuildProposedAsync(profile, command.IdempotencyKey, command.ActorUserId, cancellationToken);
        var posted = await _postingService.PostAsync(new(proposed, command.CorrelationId), cancellationToken);
        var refreshed = await LoadProfileAsync(command.CompanyId, command.InvoiceId, cancellationToken);
        return new(await MapStateAsync(refreshed, cancellationToken), posted.Journal, posted.IsIdempotentReplay);
    }

    public async Task<CustomerInvoiceAccountingStateDto> GetAsync(
        GetCustomerInvoiceAccountingQuery query, CancellationToken cancellationToken)
    {
        var invoice = await _dbContext.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == query.CompanyId && x.Id == query.InvoiceId, cancellationToken)
            ?? throw Error(CustomerInvoiceAccountingReasonCodes.InvoiceNotFound, "The customer invoice could not be found.");
        var profile = await _dbContext.CustomerInvoiceAccountingProfiles.IgnoreQueryFilters().AsNoTracking()
            .Include(x => x.Lines).Include(x => x.ApprovalRequest)
            .SingleOrDefaultAsync(x => x.CompanyId == query.CompanyId && x.InvoiceId == query.InvoiceId, cancellationToken);
        return profile is null ? EmptyState(invoice) : await MapStateAsync(profile, cancellationToken);
    }

    public async Task<CustomerInvoiceAccountingStateDto> CreateCreditNoteAsync(
        CreateCustomerCreditNoteCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.CreditNoteNumber) || string.IsNullOrWhiteSpace(command.Reason))
            throw Error(CustomerInvoiceAccountingReasonCodes.CreditNoteInvalid, "A credit-note number and correction reason are required.");
        var original = await _dbContext.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == command.CompanyId && x.Id == command.OriginalInvoiceId, cancellationToken)
            ?? throw Error(CustomerInvoiceAccountingReasonCodes.InvoiceNotFound, "The original customer invoice could not be found.");
        var originalProfile = await _dbContext.CustomerInvoiceAccountingProfiles.IgnoreQueryFilters().AsNoTracking()
            .Include(x => x.Lines)
            .SingleOrDefaultAsync(x => x.CompanyId == command.CompanyId && x.InvoiceId == original.Id && x.LedgerEntryId != null, cancellationToken)
            ?? throw Error(CustomerInvoiceAccountingReasonCodes.CreditNoteInvalid, "Post the original customer invoice before creating its credit note.");
        var existing = await _dbContext.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == command.CompanyId && x.InvoiceNumber == command.CreditNoteNumber.Trim(), cancellationToken);
        if (existing is not null)
        {
            var existingProfile = await _dbContext.CustomerInvoiceAccountingProfiles.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines).Include(x => x.ApprovalRequest)
                .SingleOrDefaultAsync(x => x.CompanyId == command.CompanyId && x.InvoiceId == existing.Id && x.OriginalInvoiceId == original.Id, cancellationToken);
            if (existingProfile is not null) return await MapStateAsync(existingProfile, cancellationToken);
            throw Error(CustomerInvoiceAccountingReasonCodes.DuplicateDocumentNumber, "Another invoice already uses this credit-note number.", true);
        }

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var gross = originalProfile.GrossAmount;
            if (gross <= 0m) throw Error(CustomerInvoiceAccountingReasonCodes.AmountMismatch, "Credit-note lines must have a positive total.");
            var credit = new FinanceInvoice(Guid.NewGuid(), command.CompanyId, original.CounterpartyId,
                command.CreditNoteNumber.Trim(), command.IssueDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                command.DueDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), -gross, original.Currency, "approved",
                original.DocumentId, now, now, documentKind: FinanceDocumentKinds.CreditNote);
            _dbContext.FinanceInvoices.Add(credit);
            await _dbContext.SaveChangesAsync(cancellationToken);

            var originalInput = ToInput(originalProfile);
            var creditInput = new CustomerInvoiceAccountingInput(command.Accounting.FiscalPeriodId,
                command.Accounting.VoucherSeriesCode, command.Accounting.ExchangeRate,
                originalInput.Lines);
            var plan = await _policy.BuildPlanAsync(new(command.CompanyId, credit.Id, creditInput, command.ActorUserId), cancellationToken);
            if (!plan.IsReady)
            {
                var first = plan.Issues.First(x => x.IsBlocking);
                throw Error(first.ReasonCode, first.Explanation);
            }
            var profile = new CustomerInvoiceAccountingProfile(Guid.NewGuid(), command.CompanyId, credit.Id,
                plan.FiscalPeriodId, plan.VoucherSeriesCode, credit.Currency, plan.Configuration!.BaseCurrency,
                plan.ExchangeRate, plan.NetAmount, plan.TaxAmount, plan.GrossAmount, plan.NetBaseAmount,
                plan.TaxBaseAmount, plan.GrossBaseAmount, plan.RoundingBaseAmount, plan.ReceivableAccountId,
                plan.RevenueAccountId, plan.TaxMethod, plan.Configuration.PolicyPackKey,
                plan.Configuration.PolicyPackVersion, plan.PolicyPack!.DefinitionHash, original.Id,
                command.ActorUserId, now);
            profile.SetPayloadHash(plan.PayloadHash);
            foreach (var line in plan.Lines)
                profile.Lines.Add(new CustomerInvoiceAccountingLine(Guid.NewGuid(), command.CompanyId, profile.Id,
                    line.Sequence, line.Description, line.TaxRuleKey, line.TaxMethod, line.TaxRate,
                    line.NetAmount, line.TaxAmount, line.GrossAmount, line.NetBaseAmount, line.TaxBaseAmount,
                    line.TaxPayableAccountId, SerializeTaxFacts(line, plan, command.ActorUserId)));
            _dbContext.CustomerInvoiceAccountingProfiles.Add(profile);
            await _dbContext.SaveChangesAsync(cancellationToken);

            // Rebuild once the original-invoice link exists so the approval hash binds that correction relationship.
            var linkedPlan = await _policy.BuildPlanAsync(
                new(command.CompanyId, credit.Id, creditInput, command.ActorUserId), cancellationToken);
            if (!linkedPlan.IsReady)
            {
                var first = linkedPlan.Issues.First(x => x.IsBlocking);
                throw Error(first.ReasonCode, first.Explanation);
            }
            profile.SetPayloadHash(linkedPlan.PayloadHash);
            await _dbContext.SaveChangesAsync(cancellationToken);

            var submitted = await SubmitAsync(new(command.CompanyId, credit.Id, creditInput, profile.Version,
                command.IdempotencyKey, command.ActorUserId, command.CorrelationId), cancellationToken);
            await _audit.WriteAsync(new AuditEventWriteRequest(command.CompanyId, AuditActorTypes.User,
                command.ActorUserId, AuditEventActions.AccountingCustomerCreditNoteCreated,
                AuditTargetTypes.CustomerInvoiceAccounting, profile.Id.ToString("N"), AuditEventOutcomes.Succeeded,
                "A customer credit note was created and linked to the original posted invoice.",
                ["finance_invoice", "accounting_journal"], new Dictionary<string, string?>
                {
                    ["originalInvoiceId"] = original.Id.ToString("N"), ["creditInvoiceId"] = credit.Id.ToString("N"),
                    ["originalLedgerEntryId"] = originalProfile.LedgerEntryId?.ToString("N"), ["reason"] = command.Reason.Trim()
                }, command.CorrelationId, now), cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return submitted.State;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<CustomerInvoiceReceivableReconciliationDto> ReconcileAsync(
        GetCustomerInvoiceReceivableReconciliationQuery query, CancellationToken cancellationToken)
    {
        var configuration = await _dbContext.AccountingConfigurations.IgnoreQueryFilters().AsNoTracking()
            .Include(x => x.AccountRoles).SingleOrDefaultAsync(x => x.CompanyId == query.CompanyId, cancellationToken)
            ?? throw Error(CustomerInvoiceAccountingReasonCodes.ConfigurationUnavailable, "Accounting is not configured.");
        var receivableId = configuration.AccountRoles.SingleOrDefault(x => x.RoleKey == "accounts_receivable")?.FinanceAccountId
            ?? throw Error(CustomerInvoiceAccountingReasonCodes.AccountRoleMissing, "The accounts receivable role is not configured.");
        var profiles = await _dbContext.CustomerInvoiceAccountingProfiles.IgnoreQueryFilters().AsNoTracking()
            .Include(x => x.Invoice).Where(x => x.CompanyId == query.CompanyId && x.Status == CustomerInvoiceAccountingStatuses.Posted)
            .Where(x => !query.ThroughDate.HasValue || x.Invoice.IssuedUtc < query.ThroughDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc))
            .ToListAsync(cancellationToken);
        var postedDocuments = profiles.Sum(x => x.Invoice.DocumentKind == FinanceDocumentKinds.CreditNote ? -x.GrossBaseAmount : x.GrossBaseAmount);
        var ledger = await _dbContext.LedgerEntryLines.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == query.CompanyId && x.FinanceAccountId == receivableId &&
                x.LedgerEntry.SourceType == "customer_invoice" && x.LedgerEntry.Status == LedgerEntryStatuses.Posted)
            .Where(x => !query.ThroughDate.HasValue || x.LedgerEntry.PostingDate <= query.ThroughDate.Value)
            .SumAsync(x => x.DebitAmount - x.CreditAmount, cancellationToken);
        var profileByInvoice = profiles.ToDictionary(x => x.InvoiceId);
        var allocations = await _dbContext.PaymentAllocations.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == query.CompanyId && x.InvoiceId != null &&
                x.SettlementStatus != PaymentAllocationSettlementStatuses.Reversed &&
                profileByInvoice.Keys.Contains(x.InvoiceId.Value))
            .ToListAsync(cancellationToken);
        var allocatedBase = allocations.Sum(x => x.AllocatedFunctionalAmount ??
            decimal.Round((x.AllocatedAmount + x.WriteOffAmount) * profileByInvoice[x.InvoiceId!.Value].ExchangeRate,
                configuration.RoundingPrecision, MidpointRounding.ToEven));
        var difference = decimal.Round(postedDocuments - ledger, configuration.RoundingPrecision, MidpointRounding.ToEven);
        var breakdown = profiles.GroupBy(x => x.DocumentCurrency, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            var ids = group.Select(x => x.InvoiceId).ToHashSet();
            var documentPosted = group.Sum(x => x.Invoice.DocumentKind == FinanceDocumentKinds.CreditNote ? -x.GrossAmount : x.GrossAmount);
            var functionalPosted = group.Sum(x => x.Invoice.DocumentKind == FinanceDocumentKinds.CreditNote ? -x.GrossBaseAmount : x.GrossBaseAmount);
            var documentAllocated = allocations.Where(x => x.InvoiceId.HasValue && ids.Contains(x.InvoiceId.Value))
                .Sum(x => x.AllocatedAmount + x.WriteOffAmount);
            var functionalAllocated = allocations.Where(x => x.InvoiceId.HasValue && ids.Contains(x.InvoiceId.Value))
                .Sum(x => x.AllocatedFunctionalAmount ??
                    decimal.Round((x.AllocatedAmount + x.WriteOffAmount) * profileByInvoice[x.InvoiceId!.Value].ExchangeRate,
                        configuration.RoundingPrecision, MidpointRounding.ToEven));
            return new DocumentCurrencyOpenItemControlDto(group.Key, documentPosted, documentAllocated,
                documentPosted - documentAllocated, functionalPosted, functionalAllocated,
                functionalPosted - functionalAllocated, configuration.BaseCurrency);
        }).OrderBy(x => x.DocumentCurrency, StringComparer.Ordinal).ToArray();
        return new(query.CompanyId, configuration.BaseCurrency, postedDocuments, ledger, allocatedBase,
            postedDocuments - allocatedBase, difference, difference == 0m, _timeProvider.GetUtcNow().UtcDateTime,
            breakdown);
    }

    private async Task<RetainedDocumentCurrencyFacts> RetainCurrencyFactsAsync(
        CustomerInvoiceAccountingPlan plan, Guid actorUserId, string? correlationId,
        CancellationToken cancellationToken)
    {
        if (string.Equals(plan.Invoice.Currency, plan.Configuration!.BaseCurrency, StringComparison.OrdinalIgnoreCase))
            return new(null, 0m, DocumentCurrencyFacts.BaseCurrencyIdentity);

        if (_exchangeRates is null)
            throw Error(CustomerInvoiceAccountingReasonCodes.CurrencyConversionMissing,
                "The authoritative exchange-rate service is unavailable.");
        var conversion = await _exchangeRates.ConvertAsync(new(plan.Invoice.CompanyId, actorUserId,
            plan.GrossAmount, plan.Invoice.Currency, plan.Configuration.BaseCurrency,
            plan.ExchangeRateDate, plan.ExchangeRatePurpose,
            $"customer-invoice:{plan.Invoice.Id:N}:{plan.PayloadHash}:gross", correlationId), cancellationToken);
        if (conversion.EffectiveRate != plan.ExchangeRate || conversion.RoundedAmount != plan.GrossBaseAmount ||
            !string.Equals(DocumentCurrencyFacts.RateIdentity(conversion), plan.ExchangeRateIdentity,
                StringComparison.OrdinalIgnoreCase))
            throw Error(CustomerInvoiceAccountingReasonCodes.VersionConflict,
                "The selected exchange rate changed while the invoice was being prepared. Refresh the preview before submitting.", true);
        return new(conversion.Id, conversion.RoundingResidual, DocumentCurrencyFacts.AuthoritativeRate);
    }

    private async Task<ProposedAccountingEntry> BuildProposedAsync(
        CustomerInvoiceAccountingProfile profile, string idempotencyKey, Guid actorUserId, CancellationToken cancellationToken)
    {
        if (!profile.HasAuthoritativeCurrencyFacts)
            throw Error(CustomerInvoiceAccountingReasonCodes.CurrencyConversionMissing,
                "This invoice has no authoritative currency conversion evidence. Prepare and approve a new accounting version before posting.", true);
        var invoice = await _dbContext.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(x => x.CompanyId == profile.CompanyId && x.Id == profile.InvoiceId, cancellationToken);
        var isCredit = invoice.DocumentKind == FinanceDocumentKinds.CreditNote;
        var lines = new List<ProposedAccountingLine>
        {
            new(profile.ReceivableAccountId, isCredit ? 0m : profile.GrossBaseAmount,
                isCredit ? profile.GrossBaseAmount : 0m, profile.BaseCurrency,
                $"{invoice.InvoiceNumber} · accounts receivable",
                DocumentDebitAmount: isCredit ? 0m : profile.GrossAmount,
                DocumentCreditAmount: isCredit ? profile.GrossAmount : 0m,
                DocumentCurrency: profile.DocumentCurrency, ExchangeRate: profile.ExchangeRate,
                ExchangeRateDate: profile.ExchangeRateDate, ExchangeRateConversionId: profile.ExchangeRateConversionId,
                ExchangeRateIdentity: profile.ExchangeRateIdentity,
                ConversionRoundingResidual: profile.ConversionRoundingResidual)
        };
        var ordered = profile.Lines.OrderBy(x => x.Sequence).ToArray();
        foreach (var line in ordered)
        {
            var revenue = line.NetBaseAmount + (line.Sequence == ordered[^1].Sequence ? profile.RoundingBaseAmount : 0m);
            var retainedTaxFacts = ParseTaxFacts(line.TaxFactsJson);
            retainedTaxFacts["documentCurrency"] = profile.DocumentCurrency;
            lines.Add(new(profile.RevenueAccountId, isCredit ? revenue : 0m, isCredit ? 0m : revenue,
                profile.BaseCurrency, line.Description, TaxFacts: retainedTaxFacts,
                DocumentDebitAmount: isCredit ? line.NetAmount : 0m,
                DocumentCreditAmount: isCredit ? 0m : line.NetAmount,
                DocumentCurrency: profile.DocumentCurrency, ExchangeRate: profile.ExchangeRate,
                ExchangeRateDate: profile.ExchangeRateDate, ExchangeRateConversionId: profile.ExchangeRateConversionId,
                ExchangeRateIdentity: profile.ExchangeRateIdentity));
            if (line.TaxBaseAmount > 0m && line.TaxPayableAccountId.HasValue)
                lines.Add(new(line.TaxPayableAccountId.Value, isCredit ? line.TaxBaseAmount : 0m,
                    isCredit ? 0m : line.TaxBaseAmount, profile.BaseCurrency, $"Tax · {line.Description}",
                    TaxFacts: retainedTaxFacts,
                    DocumentDebitAmount: isCredit ? line.TaxAmount : 0m,
                    DocumentCreditAmount: isCredit ? 0m : line.TaxAmount,
                    DocumentCurrency: profile.DocumentCurrency, ExchangeRate: profile.ExchangeRate,
                    ExchangeRateDate: profile.ExchangeRateDate, ExchangeRateConversionId: profile.ExchangeRateConversionId,
                    ExchangeRateIdentity: profile.ExchangeRateIdentity));
        }

        var evidence = new List<ProposedAccountingEvidence>();
        if (invoice.DocumentId.HasValue)
        {
            var document = await _dbContext.CompanyKnowledgeDocuments.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.CompanyId == profile.CompanyId && x.Id == invoice.DocumentId.Value, cancellationToken);
            if (document is not null && CustomerInvoicePdf.IsTestCopy(document.Metadata))
                throw new CustomerInvoiceAccountingException(CustomerInvoiceAccountingReasonCodes.OriginalEvidenceRequired,
                    CustomerInvoicePdf.OriginalEvidenceMessage);
            var checksum = CustomerInvoicePdf.AccountingChecksum(document);
            if (document is not null && !string.IsNullOrWhiteSpace(checksum)) evidence.Add(new(document.Id, checksum, document.Title));
        }
        Guid? originalLedgerEntryId = null;
        if (profile.OriginalInvoiceId.HasValue)
            originalLedgerEntryId = await _dbContext.CustomerInvoiceAccountingProfiles.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == profile.CompanyId && x.InvoiceId == profile.OriginalInvoiceId.Value)
                .Select(x => x.LedgerEntryId).SingleAsync(cancellationToken);

        var policyFacts = new Dictionary<string, string>
        {
            ["documentKind"] = invoice.DocumentKind,
            ["documentCurrency"] = profile.DocumentCurrency,
            ["exchangeRate"] = profile.ExchangeRate.ToString(CultureInfo.InvariantCulture),
            ["netAmount"] = profile.NetAmount.ToString(CultureInfo.InvariantCulture),
            ["taxAmount"] = profile.TaxAmount.ToString(CultureInfo.InvariantCulture),
            ["grossAmount"] = profile.GrossAmount.ToString(CultureInfo.InvariantCulture),
            ["currencyProvenance"] = profile.CurrencyProvenance,
            ["policyDefinitionHash"] = profile.PolicyDefinitionHash
        };
        AddOptionalFact(policyFacts, "exchangeRateDate",
            profile.ExchangeRateDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        AddOptionalFact(policyFacts, "exchangeRateIdentity", profile.ExchangeRateIdentity);
        AddOptionalFact(policyFacts, "exchangeRateConversionId", profile.ExchangeRateConversionId?.ToString("N"));
        AddOptionalFact(policyFacts, "conversionRoundingResidual",
            profile.ConversionRoundingResidual?.ToString(CultureInfo.InvariantCulture));

        return new(profile.CompanyId, profile.FiscalPeriodId, profile.VoucherSeriesCode,
            DateOnly.FromDateTime(invoice.IssuedUtc), DateOnly.FromDateTime(invoice.IssuedUtc),
            LedgerPostingTypeValues.SourceDocument, $"{(isCredit ? "Credit note" : "Customer invoice")} {invoice.InvoiceNumber}",
            "customer_invoice", invoice.Id.ToString("N"), profile.Version.ToString(CultureInfo.InvariantCulture),
            idempotencyKey.Trim(), lines, actorUserId, profile.ApprovalRequestId, true,
            policyFacts, isCredit ? "credit" : "post", profile.PayloadHash, evidence,
            originalLedgerEntryId, isCredit ? $"Credit note {invoice.InvoiceNumber} corrects invoice {profile.OriginalInvoiceId:N}." : null);
    }

    private static void AddOptionalFact(IDictionary<string, string> facts, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) facts[key] = value;
    }

    private async Task<CustomerInvoiceAccountingProfile> LoadProfileAsync(Guid companyId, Guid invoiceId, CancellationToken cancellationToken) =>
        await _dbContext.CustomerInvoiceAccountingProfiles.IgnoreQueryFilters()
            .Include(x => x.Lines).Include(x => x.ApprovalRequest)
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.InvoiceId == invoiceId, cancellationToken)
        ?? throw Error(CustomerInvoiceAccountingReasonCodes.RequiredFieldMissing, "Prepare the invoice accounting entry first.");

    private async Task<CustomerInvoiceAccountingStateDto> MapStateAsync(CustomerInvoiceAccountingProfile profile, CancellationToken cancellationToken)
    {
        var invoice = await _dbContext.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(x => x.CompanyId == profile.CompanyId && x.Id == profile.InvoiceId, cancellationToken);
        var accounts = await _dbContext.FinanceAccounts.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == profile.CompanyId &&
                (x.Id == profile.ReceivableAccountId || x.Id == profile.RevenueAccountId || profile.Lines.Select(l => l.TaxPayableAccountId).Contains(x.Id)))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        var journalLines = BuildStateJournalLines(profile, invoice, accounts);
        string? voucher = null;
        if (profile.LedgerEntryId.HasValue)
            voucher = await _dbContext.LedgerEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == profile.CompanyId && x.Id == profile.LedgerEntryId.Value)
                .Select(x => x.EntryNumber).SingleOrDefaultAsync(cancellationToken);
        var approval = profile.ApprovalRequest is null ? null : new CustomerInvoiceAccountingApprovalDto(
            profile.ApprovalRequest.Id, profile.ApprovalRequest.Status.ToStorageValue(), profile.Version,
            profile.PayloadHash, profile.ApprovalRequest.CreatedUtc, profile.ApprovalRequest.DecidedUtc);
        var status = profile.Status == CustomerInvoiceAccountingStatuses.AwaitingApproval && profile.ApprovalRequest?.Status == ApprovalRequestStatus.Approved
            ? CustomerInvoiceAccountingStatuses.ReadyToPost : profile.Status;
        return new(profile.InvoiceId, profile.Id, status, StatusLabel(status), true,
            status is CustomerInvoiceAccountingStatuses.NotReady or CustomerInvoiceAccountingStatuses.Blocked,
            status == CustomerInvoiceAccountingStatuses.ReadyToPost, status == CustomerInvoiceAccountingStatuses.Posted,
            profile.Version, profile.NetAmount, profile.TaxAmount, profile.GrossAmount, profile.DocumentCurrency,
            profile.ExchangeRate, profile.GrossBaseAmount, profile.BaseCurrency, profile.TaxMethod,
            profile.PolicyPackKey, profile.PolicyPackVersion, profile.LedgerEntryId, voucher,
            profile.OriginalInvoiceId, profile.BlockingReasonCode, profile.BlockingReason, approval,
            journalLines, profile.BlockingReason is null ? [] : [new(profile.BlockingReasonCode ?? "blocked", profile.BlockingReason)],
            profile.ExchangeRateDate, profile.ExchangeRateConversionId, profile.ExchangeRateIdentity,
            profile.ConversionRoundingResidual, profile.CurrencyProvenance);
    }

    private static IReadOnlyList<CustomerInvoiceAccountingJournalLineDto> BuildStateJournalLines(
        CustomerInvoiceAccountingProfile profile, FinanceInvoice invoice, IReadOnlyDictionary<Guid, FinanceAccount> accounts)
    {
        var isCredit = invoice.DocumentKind == FinanceDocumentKinds.CreditNote;
        var result = new List<CustomerInvoiceAccountingJournalLineDto>();
        if (!accounts.TryGetValue(profile.ReceivableAccountId, out var receivable) || !accounts.TryGetValue(profile.RevenueAccountId, out var revenue)) return result;
        result.Add(new(receivable.Id, "accounts_receivable", receivable.Code, receivable.Name,
            isCredit ? 0m : profile.GrossBaseAmount, isCredit ? profile.GrossBaseAmount : 0m,
            profile.BaseCurrency, "Accounts receivable", DocumentDebitAmount: isCredit ? 0m : profile.GrossAmount,
            DocumentCreditAmount: isCredit ? profile.GrossAmount : 0m, DocumentCurrency: profile.DocumentCurrency));
        var ordered = profile.Lines.OrderBy(x => x.Sequence).ToArray();
        foreach (var line in ordered)
        {
            var taxFacts = ParseTaxFacts(line.TaxFactsJson);
            var revenueAmount = line.NetBaseAmount + (line.Sequence == ordered[^1].Sequence ? profile.RoundingBaseAmount : 0m);
            result.Add(new(revenue.Id, "revenue", revenue.Code, revenue.Name,
                isCredit ? revenueAmount : 0m, isCredit ? 0m : revenueAmount,
                profile.BaseCurrency, line.Description, line.TaxRuleKey,
                taxFacts.GetValueOrDefault("taxRuleVersion"), ParseList(taxFacts.GetValueOrDefault("vatBoxes")),
                taxFacts.GetValueOrDefault("evidenceClassification"), isCredit ? line.NetAmount : 0m,
                isCredit ? 0m : line.NetAmount, profile.DocumentCurrency));
            if (line.TaxBaseAmount > 0m && line.TaxPayableAccountId.HasValue && accounts.TryGetValue(line.TaxPayableAccountId.Value, out var tax))
                result.Add(new(tax.Id, taxFacts.GetValueOrDefault("liabilityAccountRole") ?? "tax_payable", tax.Code, tax.Name,
                    isCredit ? line.TaxBaseAmount : 0m, isCredit ? 0m : line.TaxBaseAmount,
                    profile.BaseCurrency, "Tax payable", line.TaxRuleKey,
                    taxFacts.GetValueOrDefault("taxRuleVersion"), ParseList(taxFacts.GetValueOrDefault("vatBoxes")),
                    taxFacts.GetValueOrDefault("evidenceClassification"), isCredit ? line.TaxAmount : 0m,
                    isCredit ? 0m : line.TaxAmount, profile.DocumentCurrency));
        }
        return result;
    }

    private static CustomerInvoiceAccountingStateDto EmptyState(FinanceInvoice invoice) => new(
        invoice.Id, null, CustomerInvoiceAccountingStatuses.NotReady, "Not ready", true, IsApproved(invoice.Status),
        false, false, null, null, null, null, invoice.Currency, null, null, null, null, null, null,
        null, null, null, null, null, null, [], []);

    private static bool ApprovalMatches(CustomerInvoiceAccountingProfile profile)
    {
        var approval = profile.ApprovalRequest!;
        var version = approval.ThresholdContext.TryGetValue("sourceVersion", out var versionNode) ? versionNode?.ToString() : null;
        var hash = approval.ThresholdContext.TryGetValue("payloadHash", out var hashNode) ? hashNode?.ToString() : null;
        var rateIdentity = approval.ThresholdContext.TryGetValue("exchangeRateIdentity", out var rateNode) ? rateNode?.ToString() : null;
        var conversionId = approval.ThresholdContext.TryGetValue("exchangeRateConversionId", out var conversionNode) ? conversionNode?.ToString() : null;
        return approval.TargetEntityType == ApprovalTargetEntityType.CustomerInvoiceAccounting.ToStorageValue() &&
            approval.TargetEntityId == profile.Id && version == profile.Version.ToString(CultureInfo.InvariantCulture) &&
            string.Equals(hash, profile.PayloadHash, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(rateIdentity, profile.ExchangeRateIdentity, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(conversionId, profile.ExchangeRateConversionId?.ToString("N"), StringComparison.OrdinalIgnoreCase);
    }

    private static CustomerInvoiceAccountingInput ToInput(CustomerInvoiceAccountingProfile profile) => new(
        profile.FiscalPeriodId, profile.VoucherSeriesCode, CanonicalInputDecimal(profile.ExchangeRate),
        profile.Lines.OrderBy(line => line.Sequence).Select(line => new CustomerInvoiceAccountingLineInput(
            line.Description,
            CanonicalInputDecimal(line.TaxMethod == CustomerInvoiceTaxMethodValues.Inclusive
                ? line.GrossAmount
                : line.NetAmount),
            line.TaxRuleKey,
            ReadTaxFact(line.TaxFactsJson, "lineClassification"),
            ReadTaxFact(line.TaxFactsJson, "counterpartyJurisdiction"),
            ReadTaxFact(line.TaxFactsJson, "counterpartyVatStatus"),
            DeserializeEvidence(line.TaxFactsJson))).ToArray());

    private static decimal CanonicalInputDecimal(decimal value) => decimal.Parse(
        value.ToString("0.############################", CultureInfo.InvariantCulture),
        NumberStyles.Number,
        CultureInfo.InvariantCulture);

    private static bool IsApproved(string status) => status.Trim().ToLowerInvariant() is "approved" or "paid";
    private static string StatusLabel(string status) => status switch
    {
        CustomerInvoiceAccountingStatuses.NotReady => "Not ready",
        CustomerInvoiceAccountingStatuses.AwaitingApproval => "Waiting for approval",
        CustomerInvoiceAccountingStatuses.ReadyToPost => "Ready to post",
        CustomerInvoiceAccountingStatuses.Posted => "Posted",
        CustomerInvoiceAccountingStatuses.Reversed => "Reversed",
        CustomerInvoiceAccountingStatuses.Blocked => "Needs review",
        _ => "Unknown"
    };
    private static void ValidateActor(Guid companyId, Guid invoiceId, Guid actorId)
    {
        if (companyId == Guid.Empty || invoiceId == Guid.Empty || actorId == Guid.Empty)
            throw Error(CustomerInvoiceAccountingReasonCodes.InvoiceNotFound, "The customer invoice could not be found.");
    }
    private static string SerializeTaxFacts(CustomerInvoiceAccountingLinePlan line, CustomerInvoiceAccountingPlan plan, Guid actorUserId) =>
        JsonSerializer.Serialize(new Dictionary<string, string>
    {
        ["schemaVersion"] = "2.0",
        ["specificationKey"] = ResolveSpecificationKey(plan.PolicyPack),
        ["policyPackKey"] = plan.Configuration?.PolicyPackKey ?? "unknown",
        ["policyPackVersion"] = plan.Configuration?.PolicyPackVersion ?? "unknown",
        ["policyDefinitionHash"] = plan.PolicyPack?.DefinitionHash ?? "unknown",
        ["taxRuleKey"] = line.TaxRuleKey, ["taxRuleVersion"] = line.TaxRuleVersion,
        ["accountingDate"] = DateOnly.FromDateTime(plan.Invoice.IssuedUtc).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["direction"] = AccountingTaxDirectionValues.Sales,
        ["documentType"] = plan.Invoice.DocumentKind == FinanceDocumentKinds.CreditNote ? "customer_credit_note" : "customer_invoice",
        ["lineClassification"] = line.LineClassification,
        ["counterpartyJurisdiction"] = line.CounterpartyJurisdiction,
        ["counterpartyVatStatus"] = line.CounterpartyVatStatus,
        ["inputAmount"] = line.InputAmount.ToString(CultureInfo.InvariantCulture),
        ["documentCurrency"] = plan.Invoice.Currency,
        ["taxMethod"] = line.TaxMethod, ["taxTreatment"] = line.TaxTreatment,
        ["taxRate"] = line.TaxRate.ToString(CultureInfo.InvariantCulture),
        ["taxableBasis"] = line.NetAmount.ToString(CultureInfo.InvariantCulture),
        ["taxAmount"] = line.TaxAmount.ToString(CultureInfo.InvariantCulture),
        ["grossAmount"] = line.GrossAmount.ToString(CultureInfo.InvariantCulture),
        ["liabilityAccountRole"] = line.LiabilityAccountRoleKey ?? "none",
        ["recoverableAccountRole"] = line.RecoverableAccountRoleKey ?? "none",
        ["recoverability"] = line.Recoverability,
        ["vatBoxes"] = line.VatBoxMappings is { Count: > 0 } ? string.Join(",", line.VatBoxMappings) : "none",
        ["evidenceClassification"] = line.EvidenceClassification,
        ["evidence"] = JsonSerializer.Serialize(line.SuppliedEvidence ?? []),
        ["evidenceAttestedByUserId"] = actorUserId.ToString("N"),
        ["roundingPrecision"] = (plan.Configuration?.RoundingPrecision ?? 2).ToString(CultureInfo.InvariantCulture),
        ["roundingMode"] = plan.Configuration?.RoundingMode ?? AccountingRoundingModeValues.MidpointToEven
    });
    private static string ResolveSpecificationKey(IAccountingPolicyPack? pack) =>
        pack?.Definition.PolicyMetadata?.GetValueOrDefault("tax_specification") ?? "none";
    private static string? ReadTaxFact(string json, string key) =>
        ParseTaxFacts(json).GetValueOrDefault(key) is { Length: > 0 } value && value != "unknown" ? value : null;
    private static IReadOnlyList<AccountingTaxEvidenceInput> DeserializeEvidence(string json)
    {
        var raw = ParseTaxFacts(json).GetValueOrDefault("evidence");
        return string.IsNullOrWhiteSpace(raw)
            ? []
            : JsonSerializer.Deserialize<IReadOnlyList<AccountingTaxEvidenceInput>>(raw, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
    }
    private async Task RecordBlockedTaxDecisionAsync(Guid companyId, Guid invoiceId, Guid actorUserId,
        string? correlationId, CustomerInvoiceAccountingPlan plan, CustomerInvoiceAccountingIssueDto issue,
        CancellationToken cancellationToken)
    {
        await _audit.WriteAsync(new AuditEventWriteRequest(companyId, AuditActorTypes.User, actorUserId,
            AuditEventActions.AccountingTaxDecisionBlocked, AuditTargetTypes.CustomerInvoiceAccounting,
            invoiceId.ToString("N"), AuditEventOutcomes.Blocked,
            "Customer invoice accounting was blocked by the tax policy.",
            ["finance_invoice", "accounting_policy_pack"], new Dictionary<string, string?>
            {
                ["documentId"] = invoiceId.ToString("N"), ["direction"] = AccountingTaxDirectionValues.Sales,
                ["reasonCode"] = issue.PolicyReasonCode ?? issue.ReasonCode, ["policyPackKey"] = plan.Configuration?.PolicyPackKey,
                ["policyPackVersion"] = plan.Configuration?.PolicyPackVersion
            }, correlationId, _timeProvider.GetUtcNow().UtcDateTime), cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
    private static Dictionary<string, string> ParseTaxFacts(string json)
    {
        // Early native draft issuance retained only its evidence array. Preserve that evidence
        // when reading history without inventing the missing tax facts or rewriting issued data.
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Array
            ? new Dictionary<string, string> { ["evidence"] = json }
            : JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
    }
    private static IReadOnlyList<string> ParseList(string? value) =>
        string.IsNullOrWhiteSpace(value) || value == "none"
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static CustomerInvoiceAccountingException Error(string code, string message, bool conflict = false) => new(code, message, conflict);

    private sealed record RetainedDocumentCurrencyFacts(Guid? ConversionId, decimal RoundingResidual, string Provenance);
}
