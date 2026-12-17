using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class AccountingAdministrationService : IAccountingAdministrationService
{
    private static readonly IReadOnlyList<AccountingVoucherSeriesPreviewDto> DefaultVoucherSeries =
    [
        new("G", "General journal", "G"),
        new("CI", "Customer invoices", "CI"),
        new("SB", "Supplier bills", "SB"),
        new("B", "Bank", "B"),
        new("CR", "Corrections", "CR")
    ];

    private readonly VirtualCompanyDbContext _dbContext;
    private readonly IAccountingPolicyPackResolver _packResolver;
    private readonly IAccountingChartCatalogResolver _chartCatalogResolver;
    private readonly IAccountingConfigurationService _configurationService;
    private readonly IAuditEventWriter _auditEventWriter;
    private readonly TimeProvider _timeProvider;

    public AccountingAdministrationService(
        VirtualCompanyDbContext dbContext,
        IAccountingPolicyPackResolver packResolver,
        IAccountingChartCatalogResolver chartCatalogResolver,
        IAccountingConfigurationService configurationService,
        IAuditEventWriter auditEventWriter,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext;
        _packResolver = packResolver;
        _chartCatalogResolver = chartCatalogResolver;
        _configurationService = configurationService;
        _auditEventWriter = auditEventWriter;
        _timeProvider = timeProvider;
    }

    public Task<IReadOnlyList<AccountingPolicyPackOptionDto>> GetPolicyPacksAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<AccountingPolicyPackOptionDto> result = _packResolver.GetAll()
            .Select(pack => new AccountingPolicyPackOptionDto(
                pack.Definition.PackKey,
                pack.Definition.Version,
                pack.Definition.DisplayName,
                pack.Definition.CountryOrRegion,
                pack.Definition.IsCountryNeutral,
                pack.Definition.IsStatutoryComplianceValidated,
                pack.Definition.ComplianceNotice,
                pack.Definition.ChartTemplates.Select(template => new AccountingChartTemplateOptionDto(
                    template.Key,
                    template.DisplayName,
                    template.Accounts.Count)).ToArray()))
            .OrderBy(option => option.IsCountryNeutral ? 0 : 1)
            .ThenBy(option => option.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return Task.FromResult(result);
    }

    public async Task<AccountingSetupPreviewDto> PreviewSetupAsync(
        PreviewAccountingSetupQuery query,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(query.CompanyId);
        var currency = NormalizeCurrency(query.BaseCurrency);
        var pack = _packResolver.Resolve(query.PolicyPackKey, query.PolicyPackVersion);
        var templateChart = ResolveChart(pack, query.ChartTemplateKey);
        var periods = BuildMonthlyPeriods(query.FiscalYearStart);
        var issues = new List<AccountingConfigurationIssueDto>();
        if (UnitedKingdomBookkeepingPolicyPack.CurrencyIssue(pack, currency) is { } currencyIssue)
            issues.Add(currencyIssue);
        var warnings = new List<AccountingConfigurationIssueDto>();
        var chart = await ResolveSetupChartAsync(
            query.CompanyId,
            currency,
            templateChart,
            warnings,
            cancellationToken);
        var roleAssignments = BuildRoleAssignments(pack, chart, query.AccountRoleCodeAssignments, issues);
        var endExclusive = query.FiscalYearStart.AddYears(1);
        var statutoryProfile = await _dbContext.CompanyStatutoryProfiles.AsNoTracking()
            .SingleOrDefaultAsync(profile => profile.CompanyId == query.CompanyId, cancellationToken);
        var statutoryStatus = CompanyStatutoryProfileService.BuildStatus(query.CompanyId, statutoryProfile);
        var isSwedishPack = (string.Equals(pack.Definition.CountryOrRegion, "SE", StringComparison.OrdinalIgnoreCase) || pack.Definition.PackKey == UnitedKingdomDomesticVatPolicyPack.PackKey);
        if (isSwedishPack)
        {
            issues.AddRange(statutoryStatus.MissingFacts.Select(fact => new AccountingConfigurationIssueDto(
                CompanyStatutoryProfileReasonCodes.InvalidProfile,
                "Complete the statutory profile fact before selecting the selected country pack.",
                fact)));
            if (statutoryProfile is not null &&
                !string.Equals(statutoryProfile.AccountingCurrency, currency, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new AccountingConfigurationIssueDto(
                    CompanyStatutoryProfileReasonCodes.InvalidProfile,
                    "The setup currency must match the statutory profile accounting currency.",
                    StatutoryProfileFactKeys.AccountingCurrency));
            }
            if (pack.Definition.PolicyMetadata?.ContainsKey("tax_specification") == true && statutoryProfile is not null &&
                statutoryProfile.BookkeepingMethod != StatutoryBookkeepingMethodValues.Accrual)
            {
                issues.Add(new AccountingConfigurationIssueDto(
                    CompanyStatutoryProfileReasonCodes.InvalidProfile,
                    "The Swedish VAT launch policy supports only the invoice/accrual bookkeeping method.",
                    StatutoryProfileFactKeys.BookkeepingMethod));
            }
        }

        if (pack.Definition.PackKey == UnitedKingdomDomesticVatPolicyPack.PackKey &&
            (statutoryProfile is null || !statutoryProfile.IsFormatComplete || statutoryProfile.CountryCode != "GB" ||
             statutoryProfile.VatRegistrationStatus != "registered" || !statutoryProfile.IsUserAttested))
            issues.Add(new(CompanyStatutoryProfileReasonCodes.InvalidProfile,
                "Complete and attest a VAT-registered GB legal profile with GBP accrual accounting."));

        var existingConfiguration = await _dbContext.AccountingConfigurations
            .AsNoTracking()
            .AnyAsync(configuration => configuration.CompanyId == query.CompanyId, cancellationToken);

        var existingPeriods = await _dbContext.FiscalPeriods
            .AsNoTracking()
            .Where(period =>
                period.CompanyId == query.CompanyId &&
                period.StartUtc < ToUtc(endExclusive) &&
                period.EndUtc > ToUtc(query.FiscalYearStart))
            .ToListAsync(cancellationToken);
        AddPeriodConflicts(periods, existingPeriods, issues);

        var defaultSeriesCodes = DefaultVoucherSeries.Select(series => series.Code).ToArray();
        var existingSeries = await _dbContext.VoucherSeries
            .AsNoTracking()
            .Where(series => series.CompanyId == query.CompanyId && defaultSeriesCodes.Contains(series.Code))
            .ToListAsync(cancellationToken);
        foreach (var series in DefaultVoucherSeries)
        {
            var existing = existingSeries.FirstOrDefault(item => string.Equals(item.Code, series.Code, StringComparison.OrdinalIgnoreCase));
            if (existing is not null &&
                (!string.Equals(existing.DisplayName, series.DisplayName, StringComparison.Ordinal) ||
                 !string.Equals(existing.NumberPrefix, series.NumberPrefix, StringComparison.OrdinalIgnoreCase)))
            {
                issues.Add(new AccountingConfigurationIssueDto(
                    AccountingConfigurationReasonCodes.SetupConflict,
                    $"Voucher series {series.DisplayName} already exists with different numbering settings.",
                    series.Code));
            }
        }

        if (!pack.Definition.IsStatutoryComplianceValidated)
        {
            warnings.Add(new AccountingConfigurationIssueDto(
                AccountingConfigurationReasonCodes.CountrySpecificCapabilityUnavailable,
                pack.Definition.ComplianceNotice,
                IsBlocking: false));
        }

        var roleByCode = roleAssignments
            .GroupBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Key).First(), StringComparer.OrdinalIgnoreCase);
        var previewAccounts = chart.Accounts.Select(account =>
        {
            var roleKey = roleByCode.GetValueOrDefault(account.Code);
            var role = pack.Definition.AccountRoles.FirstOrDefault(candidate =>
                string.Equals(candidate.Key, roleKey, StringComparison.OrdinalIgnoreCase));
            return new AccountingSetupAccountPreviewDto(
                account.Code,
                account.Label,
                DisplayAccountClass(account.AccountClass),
                DisplayNormalBalance(account.NormalBalance),
                role?.DisplayName,
                role?.IsControlAccount == true,
                account.ReportingClassification?.Replace('_', ' ') ?? ResolveReportingPlacement(pack, account.AccountClass));
        }).ToArray();

        return new AccountingSetupPreviewDto(
            query.CompanyId,
            currency,
            query.FiscalYearStart,
            endExclusive.AddDays(-1),
            pack.Definition.DisplayName,
            templateChart.DisplayName,
            pack.Definition.IsCountryNeutral,
            pack.Definition.IsStatutoryComplianceValidated,
            pack.Definition.ComplianceNotice,
            pack.Definition.TaxRules.Count == 0 ? "No tax rules are configured." : $"{pack.Definition.TaxRules.Count} policy-pack tax rules will be applied.",
            issues.All(issue => !issue.IsBlocking),
            existingConfiguration,
            previewAccounts,
            pack.Definition.TaxRules.Select(rule => new AccountingSetupTaxPreviewDto(rule.DisplayName, rule.Rate, rule.EffectiveFrom)).ToArray(),
            periods,
            DefaultVoucherSeries,
            issues,
            warnings,
            statutoryStatus,
            pack.Definition.IsStatutoryComplianceValidated ? "reviewer_validated" : isSwedishPack ? "review_pending" : "general_only",
            isSwedishPack ? statutoryStatus.MissingFacts : [],
            isSwedishPack
                ? statutoryStatus.NextActions
                : ["Confirm the general bookkeeping setup. Country-specific statutory capabilities remain unavailable."]);
    }

    public async Task<AccountingSetupCompletionDto> CompleteSetupAsync(
        CompleteAccountingSetupCommand command,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(command.CompanyId);
        ValidateActor(command.ActorUserId);
        var preview = await PreviewSetupAsync(
            new PreviewAccountingSetupQuery(
                command.CompanyId,
                command.BaseCurrency,
                command.FiscalYearStart,
                command.PolicyPackKey,
                command.PolicyPackVersion,
                command.ChartTemplateKey,
                command.AccountRoleCodeAssignments),
            cancellationToken);
        var blockingIssue = preview.Issues.FirstOrDefault(issue => issue.IsBlocking);
        if (blockingIssue is not null)
        {
            throw new AccountingConfigurationException(blockingIssue.ReasonCode, blockingIssue.Explanation, isConflict: true);
        }

        if (preview.IsAlreadyConfigured)
        {
            if (await MatchesCompletedSetupAsync(command, cancellationToken))
            {
                return await BuildCompletionAsync(command.CompanyId, wasAlreadyApplied: true, cancellationToken);
            }

            throw SetupConflict("Accounting is already configured with different setup choices. Review the existing setup before making changes.");
        }

        var pack = _packResolver.Resolve(command.PolicyPackKey, command.PolicyPackVersion);
        var templateChart = ResolveChart(pack, command.ChartTemplateKey);
        var chart = await ResolveSetupChartAsync(
            command.CompanyId,
            preview.BaseCurrency,
            templateChart,
            warnings: null,
            cancellationToken);
        var roleIssues = new List<AccountingConfigurationIssueDto>();
        var roleAssignments = BuildRoleAssignments(pack, chart, command.AccountRoleCodeAssignments, roleIssues);
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;

        // SQL Server retrying execution strategies require explicit transactions to be
        // created inside the retriable delegate. This keeps the complete setup write
        // atomic while allowing transient SQL failures to be retried safely.
        var executionStrategy = _dbContext.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
            var chartCodes = chart.Accounts.Select(account => account.Code).ToArray();
            var accounts = await _dbContext.FinanceAccounts
                .Where(account => account.CompanyId == command.CompanyId && chartCodes.Contains(account.Code))
                .ToListAsync(cancellationToken);
            var mappings = await _dbContext.FinancialStatementMappings
                .Where(mapping => mapping.CompanyId == command.CompanyId && chartCodes.Contains(mapping.FinanceAccount.Code))
                .ToListAsync(cancellationToken);

            foreach (var template in chart.Accounts)
            {
                var account = accounts.FirstOrDefault(item => string.Equals(item.Code, template.Code, StringComparison.OrdinalIgnoreCase));
                if (account is null)
                {
                    var role = pack.Definition.AccountRoles.FirstOrDefault(candidate =>
                        string.Equals(candidate.Key, template.DefaultRoleKey, StringComparison.OrdinalIgnoreCase));
                    account = new FinanceAccount(
                        Guid.NewGuid(),
                        command.CompanyId,
                        template.Code,
                        template.Label,
                        template.AccountClass,
                        preview.BaseCurrency,
                        0m,
                        ToUtc(command.FiscalYearStart),
                        nowUtc,
                        nowUtc,
                        template.AccountClass,
                        template.NormalBalance,
                        command.FiscalYearStart,
                        null,
                        isPostingEnabled: true,
                        role?.Key,
                        restrictManualPosting: role?.IsControlAccount == true);
                    accounts.Add(account);
                    _dbContext.FinanceAccounts.Add(account);
                }
                else
                {
                    var role = pack.Definition.AccountRoles.FirstOrDefault(candidate =>
                        string.Equals(candidate.Key, template.DefaultRoleKey, StringComparison.OrdinalIgnoreCase));
                    account.ApplyAccountingSemantics(
                        template.AccountClass,
                        template.NormalBalance,
                        account.EffectiveFrom ?? command.FiscalYearStart,
                        account.EffectiveTo,
                        isPostingEnabled: true,
                        role?.Key,
                        restrictManualPosting: role?.IsControlAccount == true,
                        nowUtc);
                }

                if (!mappings.Any(mapping => mapping.FinanceAccountId == account.Id && mapping.IsActive))
                {
                    var mapping = CreateDefaultStatementMapping(command.CompanyId, account, nowUtc, template.ReportingClassification);
                    mappings.Add(mapping);
                    _dbContext.FinancialStatementMappings.Add(mapping);
                }
            }

            await AddMissingDefaultVoucherSeriesAsync(command.CompanyId, nowUtc, cancellationToken);

            var expectedPeriods = BuildMonthlyPeriods(command.FiscalYearStart);
            var existingPeriods = await LoadPeriodsInFiscalYearAsync(command.CompanyId, command.FiscalYearStart, cancellationToken);
            foreach (var period in expectedPeriods)
            {
                if (existingPeriods.All(existing => !MatchesPeriod(period, existing)))
                {
                    _dbContext.FiscalPeriods.Add(CreatePeriodEntity(command.CompanyId, period, nowUtc));
                }
            }

            await _dbContext.SaveChangesAsync(cancellationToken);

            var accountByCode = accounts.ToDictionary(account => account.Code, account => account.Id, StringComparer.OrdinalIgnoreCase);
            var accountRoleIds = roleAssignments.ToDictionary(
                assignment => assignment.Key,
                assignment => accountByCode[assignment.Value],
                StringComparer.OrdinalIgnoreCase);
            var setupStatus = await _configurationService.CreateInitialAsync(
                new CreateInitialAccountingConfigurationCommand(
                    command.CompanyId,
                    preview.BaseCurrency,
                    command.FiscalYearStart.Month,
                    command.FiscalYearStart.Day,
                    pack.Definition.PackKey,
                    pack.Definition.Version,
                    command.FiscalYearStart,
                    2,
                    pack.Definition.PackKey == UnitedKingdomDomesticVatPolicyPack.PackKey ? AccountingRoundingModeValues.AwayFromZero : AccountingRoundingModeValues.MidpointToEven,
                    accountRoleIds,
                    command.ActorUserId,
                    command.CorrelationId),
                cancellationToken);

            await WriteAuditAsync(
                command.CompanyId,
                command.ActorUserId,
                AuditEventActions.AccountingFiscalYearCreated,
                AuditTargetTypes.FiscalPeriod,
                command.FiscalYearStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                "The initial fiscal year and monthly accounting periods were created.",
                command.CorrelationId,
                nowUtc,
                new Dictionary<string, string?>
                {
                    ["fiscalYearStart"] = command.FiscalYearStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["periodCount"] = expectedPeriods.Count.ToString(CultureInfo.InvariantCulture),
                    ["idempotencyKey"] = NormalizeOptional(command.IdempotencyKey, 128)
                },
                cancellationToken);
            await WriteAuditAsync(
                command.CompanyId,
                command.ActorUserId,
                AuditEventActions.AccountingSetupCompleted,
                AuditTargetTypes.AccountingConfiguration,
                setupStatus.Configuration!.Id.ToString("D"),
                "Native accounting setup was completed and validated.",
                command.CorrelationId,
                nowUtc,
                new Dictionary<string, string?>
                {
                    ["baseCurrency"] = preview.BaseCurrency,
                    ["chartTemplate"] = chart.Key,
                    ["accountCount"] = chart.Accounts.Count.ToString(CultureInfo.InvariantCulture),
                    ["voucherSeriesCount"] = DefaultVoucherSeries.Count.ToString(CultureInfo.InvariantCulture),
                    ["countryNeutral"] = pack.Definition.IsCountryNeutral ? "true" : "false",
                    ["idempotencyKey"] = NormalizeOptional(command.IdempotencyKey, 128)
                },
                cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new AccountingSetupCompletionDto(
                setupStatus,
                chart.Accounts.Count,
                expectedPeriods.Count,
                DefaultVoucherSeries.Count,
                WasAlreadyApplied: false);
            }
            catch (Exception exception) when (exception is DbUpdateException or AccountingConfigurationException)
            {
                await transaction.RollbackAsync(cancellationToken);
                _dbContext.ChangeTracker.Clear();
                if (await MatchesCompletedSetupAsync(command, cancellationToken))
                {
                    return await BuildCompletionAsync(command.CompanyId, wasAlreadyApplied: true, cancellationToken);
                }

                if (exception is AccountingConfigurationException configurationException &&
                    configurationException.ReasonCode != AccountingConfigurationReasonCodes.ConfigurationAlreadyExists)
                {
                    throw;
                }

                throw SetupConflict("Accounting setup conflicted with another change. Reload the setup preview and try again.");
            }
        });
    }

    public async Task<AccountingSetupCompletionDto> CompleteExistingSetupAsync(
        CompleteExistingAccountingSetupCommand command,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(command.CompanyId);
        ValidateActor(command.ActorUserId);
        var executionStrategy = _dbContext.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var companyId = command.CompanyId;
                var configuration = await _dbContext.AccountingConfigurations
                    .SingleOrDefaultAsync(item => item.CompanyId == companyId, cancellationToken)
                    ?? throw new AccountingConfigurationException(AccountingConfigurationReasonCodes.ConfigurationNotFound,
                        "Save the accounting configuration first.", isConflict: true);
                var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
                var today = DateOnly.FromDateTime(nowUtc);
                var currentAuthority = await _dbContext.AccountingAuthorityPeriods
                    .Where(period => period.CompanyId == companyId && period.EffectiveFrom <= today &&
                        (period.EffectiveTo == null || period.EffectiveTo >= today))
                    .OrderByDescending(period => period.EffectiveFrom)
                    .Select(period => period.Authority)
                    .FirstOrDefaultAsync(cancellationToken);
                if (configuration.Authority != AccountingAuthorityValues.InternalLedger ||
                    (currentAuthority ?? configuration.Authority) != AccountingAuthorityValues.InternalLedger)
                    throw SetupConflict("This setup action requires the internal ledger to be the accounting authority.");

                if (configuration.SetupState == AccountingSetupStateValues.Ready)
                    return await BuildCompletionAsync(companyId, wasAlreadyApplied: true, cancellationToken);

                if (configuration.Version != command.ExpectedVersion)
                    throw new AccountingConfigurationException(AccountingConfigurationReasonCodes.ConcurrencyConflict,
                        "Accounting setup changed. Refresh the setup page and try again.", isConflict: true);

                var status = await _configurationService.GetSetupStatusAsync(new GetAccountingSetupStatusQuery(companyId), cancellationToken);
                if (status.Issues.FirstOrDefault(issue => issue.IsBlocking) is { } issue)
                    throw new AccountingConfigurationException(issue.ReasonCode, issue.Explanation, isConflict: true);

                var requiredRoles = status.Configuration!.AccountRoles.Where(role => role.IsRequired)
                    .Select(role => role.RoleKey).ToArray();
                var usableRoleCount = await _dbContext.AccountingConfigurationAccountRoles.CountAsync(role =>
                    role.CompanyId == companyId && role.AccountingConfigurationId == configuration.Id &&
                    requiredRoles.Contains(role.RoleKey) && role.FinanceAccount.CompanyId == companyId &&
                    role.FinanceAccount.Currency == configuration.BaseCurrency && role.FinanceAccount.IsPostingEnabled &&
                    role.FinanceAccount.AccountClass != null &&
                    (role.FinanceAccount.EffectiveFrom == null || role.FinanceAccount.EffectiveFrom <= today) &&
                    (role.FinanceAccount.EffectiveTo == null || role.FinanceAccount.EffectiveTo >= today), cancellationToken);
                if (usableRoleCount != requiredRoles.Length)
                    throw new AccountingConfigurationException(AccountingConfigurationReasonCodes.InvalidAccountRole,
                        "Every required account role must be assigned to an active posting account in the ledger currency.", isConflict: true);

                if (!await _dbContext.FiscalPeriods.AnyAsync(period => period.CompanyId == companyId && !period.IsClosed && !period.IsReportingLocked, cancellationToken))
                    throw new AccountingConfigurationException(AccountingConfigurationReasonCodes.PeriodNotFound,
                        "An open accounting period is required to complete setup.", isConflict: true);

                var existingSeries = await _dbContext.VoucherSeries.Where(series => series.CompanyId == companyId)
                    .Select(series => series.IsActive).ToListAsync(cancellationToken);
                if (existingSeries.Count == 0)
                    await AddMissingDefaultVoucherSeriesAsync(companyId, nowUtc, cancellationToken);
                else if (!existingSeries.Contains(true))
                    throw new AccountingConfigurationException(AccountingConfigurationReasonCodes.IncompleteConfiguration,
                        "An active voucher series is required to complete setup.", isConflict: true);

                if (status.Configuration.PolicyPackHistory.Count == 0)
                {
                    var pack = _packResolver.Resolve(configuration.PolicyPackKey, configuration.PolicyPackVersion);
                    _dbContext.AccountingPolicyPackSelections.Add(new AccountingPolicyPackSelection(
                        Guid.NewGuid(), companyId, configuration.Id, configuration.PolicyPackKey, configuration.PolicyPackVersion,
                        pack.DefinitionHash, pack.Definition.IsStatutoryComplianceValidated, configuration.PolicyPackEffectiveFrom,
                        command.ActorUserId, nowUtc));
                }

                configuration.SetSetupState(AccountingSetupStateValues.Ready, command.ActorUserId, nowUtc);
                await WriteAuditAsync(companyId, command.ActorUserId, AuditEventActions.AccountingSetupCompleted,
                    AuditTargetTypes.AccountingConfiguration, configuration.Id.ToString("D"),
                    "The saved accounting setup was validated and completed.", command.CorrelationId, nowUtc,
                    new Dictionary<string, string?>
                    {
                        ["previousSetupState"] = AccountingSetupStateValues.Incomplete,
                        ["setupState"] = AccountingSetupStateValues.Ready
                    }, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return await BuildCompletionAsync(companyId, wasAlreadyApplied: false, cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                _dbContext.ChangeTracker.Clear();
                throw new AccountingConfigurationException(AccountingConfigurationReasonCodes.ConcurrencyConflict,
                    "Accounting setup changed. Refresh the setup page and try again.", isConflict: true);
            }
            catch
            {
                _dbContext.ChangeTracker.Clear();
                throw;
            }
        });
    }

    private async Task AddMissingDefaultVoucherSeriesAsync(Guid companyId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var codes = await _dbContext.VoucherSeries.Where(series => series.CompanyId == companyId)
            .Select(series => series.Code).ToListAsync(cancellationToken);
        foreach (var definition in DefaultVoucherSeries.Where(definition => !codes.Contains(definition.Code, StringComparer.OrdinalIgnoreCase)))
        {
            _dbContext.VoucherSeries.Add(new VoucherSeries(
                Guid.NewGuid(), companyId, definition.Code, definition.DisplayName, definition.NumberPrefix, isActive: true, nowUtc));
        }
    }

    public async Task<IReadOnlyList<AccountingAccountListItemDto>> GetAccountsAsync(
        GetAccountingAccountsQuery query,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(query.CompanyId);
        var accountsQuery = _dbContext.FinanceAccounts
            .AsNoTracking()
            .Where(account => account.CompanyId == query.CompanyId && account.AccountClass != null && account.NormalBalance != null);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            accountsQuery = accountsQuery.Where(account => account.Code.Contains(search) || account.Name.Contains(search));
        }

        if (!string.IsNullOrWhiteSpace(query.AccountClass))
        {
            var accountClass = FinanceAccountClassValues.NormalizeOptional(query.AccountClass);
            accountsQuery = accountsQuery.Where(account => account.AccountClass == accountClass);
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            accountsQuery = query.Status.Trim().ToLowerInvariant() switch
            {
                "active" => accountsQuery.Where(account => account.IsPostingEnabled),
                "inactive" => accountsQuery.Where(account => !account.IsPostingEnabled),
                _ => throw new ArgumentOutOfRangeException(nameof(query.Status), "Account status must be active or inactive.")
            };
        }

        var accounts = await accountsQuery.OrderBy(account => account.Code).ToListAsync(cancellationToken);
        var context = await LoadAccountPresentationContextAsync(query.CompanyId, accounts.Select(account => account.Id), cancellationToken);
        return accounts.Select(account => BuildAccountListItem(account, context)).ToArray();
    }

    public async Task<AccountingAccountDetailDto> GetAccountAsync(
        GetAccountingAccountQuery query,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(query.CompanyId);
        var account = await _dbContext.FinanceAccounts
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == query.CompanyId && item.Id == query.AccountId, cancellationToken)
            ?? throw MissingAccount();
        var context = await LoadAccountPresentationContextAsync(query.CompanyId, [account.Id], cancellationToken);
        return BuildAccountDetail(account, context);
    }

    public async Task<AccountingChartCatalogPageDto> GetChartCatalogAsync(
        GetAccountingChartCatalogQuery query,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(query.CompanyId);
        cancellationToken.ThrowIfCancellationRequested();
        if (query.Skip < 0)
            throw new ArgumentOutOfRangeException(nameof(query.Skip), "Chart catalogue skip cannot be negative.");
        if (query.Take is < 1 or > 250)
            throw new ArgumentOutOfRangeException(nameof(query.Take), "Chart catalogue take must be between 1 and 250.");

        var catalog = _chartCatalogResolver.Resolve(query.CatalogKey, query.CatalogVersion);
        var existingCodeValues = await _dbContext.FinanceAccounts
            .AsNoTracking()
            .Where(account => account.CompanyId == query.CompanyId)
            .Select(account => account.Code)
            .ToArrayAsync(cancellationToken);
        var existingCodes = existingCodeValues.ToHashSet(StringComparer.Ordinal);
        IEnumerable<AccountingChartCatalogAccountDefinition> filtered = catalog.Accounts;
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            filtered = filtered.Where(account =>
                account.Code.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                account.NameVariantsSv.Any(name => name.Contains(search, StringComparison.OrdinalIgnoreCase)) ||
                account.GroupNameSv.Contains(search, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(query.GroupCode))
        {
            var groupCode = query.GroupCode.Trim();
            filtered = filtered.Where(account => string.Equals(account.GroupCode, groupCode, StringComparison.Ordinal));
        }
        if (query.K2Only)
            filtered = filtered.Where(account => account.IsK2Allowed);
        if (query.ExcludeExisting)
            filtered = filtered.Where(account => !existingCodes.Contains(account.Code));

        var matches = filtered.OrderBy(account => account.Code, StringComparer.Ordinal).ToArray();
        var page = matches.Skip(query.Skip).Take(query.Take)
            .Select(account => MapCatalogAccount(account, existingCodes.Contains(account.Code)))
            .ToArray();
        var groups = catalog.Accounts
            .Select(account => new AccountingChartCatalogGroupDto(account.GroupCode, account.GroupNameSv))
            .DistinctBy(group => group.Code)
            .OrderBy(group => group.Code, StringComparer.Ordinal)
            .ToArray();
        return new AccountingChartCatalogPageDto(
            catalog.CatalogKey,
            catalog.CatalogVersion,
            catalog.DisplayName,
            catalog.Locale,
            catalog.SourceFileName,
            catalog.SourceSha256,
            catalog.Accounts.Count,
            matches.Length,
            query.Skip,
            query.Take,
            catalog.Limitations,
            groups,
            page);
    }

    public async Task<AccountingAccountDetailDto> CreateAccountFromCatalogAsync(
        CreateAccountingAccountFromCatalogCommand command,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(command.CompanyId);
        ValidateActor(command.ActorUserId);
        var catalog = _chartCatalogResolver.Resolve(command.CatalogKey, command.CatalogVersion);
        if (!catalog.TryGetAccount(command.Code, out var catalogAccount) || catalogAccount is null)
        {
            throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.ChartCatalogAccountNotFound,
                $"Account code '{command.Code?.Trim()}' is not present in chart catalogue '{catalog.CatalogKey}' version '{catalog.CatalogVersion}'.");
        }

        var requestedName = string.IsNullOrWhiteSpace(command.NameSv) ? null : command.NameSv.Trim();
        if (catalogAccount.NameVariantsSv.Count > 1 && requestedName is null)
        {
            throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.ChartCatalogNameSelectionRequired,
                $"BAS account {catalogAccount.Code} has multiple names in the source workbook. Select one of: {string.Join(", ", catalogAccount.NameVariantsSv)}.");
        }
        if (requestedName is not null && !catalogAccount.NameVariantsSv.Contains(requestedName, StringComparer.Ordinal))
        {
            throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.ChartCatalogNameSelectionRequired,
                $"The selected Swedish name is not a source value for BAS account {catalogAccount.Code}.");
        }

        if (!command.AccountingSemanticsConfirmed)
        {
            throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.ChartCatalogSemanticsConfirmationRequired,
                "Confirm that the selected account class and normal balance are appropriate. These values are application suggestions, not BAS-supplied metadata.");
        }
        if (!command.CompanySuitabilityConfirmed)
        {
            throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.ChartCatalogCompanySuitabilityConfirmationRequired,
                "Confirm that this BAS account is suitable for the company. The free BAS workbook does not provide organization-type applicability.");
        }

        var accountClass = FinanceAccountClassValues.NormalizeOptional(command.AccountClass)
            ?? catalogAccount.SuggestedAccountClass;
        var normalBalance = FinanceNormalBalanceValues.NormalizeOptional(command.NormalBalance)
            ?? catalogAccount.SuggestedNormalBalance;
        if (accountClass is null || normalBalance is null)
        {
            throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.ChartCatalogSemanticsRequired,
                $"BAS account {catalogAccount.Code} has no reliable class and normal-balance default in the source workbook. An accountant must supply both values.");
        }

        return await CreateAccountAsync(new CreateAccountingAccountCommand(
            command.CompanyId,
            catalogAccount.Code,
            requestedName ?? catalogAccount.NameSv,
            accountClass,
            normalBalance,
            command.EffectiveFrom,
            command.ActorUserId,
            command.CorrelationId,
            catalog.CatalogKey,
            catalog.CatalogVersion,
            catalog.SourceSha256,
            command.AccountingSemanticsConfirmed,
            command.CompanySuitabilityConfirmed), cancellationToken);
    }

    public async Task<AccountingAccountDetailDto> CreateAccountAsync(
        CreateAccountingAccountCommand command,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(command.CompanyId);
        ValidateActor(command.ActorUserId);
        var configuration = await RequireConfigurationAsync(command.CompanyId, cancellationToken);
        var accountClass = FinanceAccountClassValues.NormalizeOptional(command.AccountClass)
            ?? throw new ArgumentException("Account class is required.", nameof(command.AccountClass));
        var normalBalance = FinanceNormalBalanceValues.NormalizeOptional(command.NormalBalance)
            ?? throw new ArgumentException("Normal balance is required.", nameof(command.NormalBalance));
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        if (await _dbContext.FinanceAccounts.AnyAsync(
                account => account.CompanyId == command.CompanyId && account.Code == command.Code.Trim(),
                cancellationToken))
        {
            throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.AccountCodeConflict,
                "An account with this code already exists.",
                isConflict: true);
        }

        var account = new FinanceAccount(
            Guid.NewGuid(),
            command.CompanyId,
            command.Code,
            command.Name,
            accountClass,
            configuration.BaseCurrency,
            0m,
            ToUtc(command.EffectiveFrom),
            nowUtc,
            nowUtc,
            accountClass,
            normalBalance,
            command.EffectiveFrom,
            null,
            isPostingEnabled: true);
        _dbContext.FinanceAccounts.Add(account);
        _dbContext.FinancialStatementMappings.Add(CreateDefaultStatementMapping(command.CompanyId, account, nowUtc));
        _dbContext.AccountingAccountLifecycleHistory.Add(CreateLifecycleHistory(
            account, AccountingAccountLifecycleChangeTypes.Created, "Account created for governed accounting use.", command.ActorUserId, nowUtc));
        await WriteAuditAsync(
            command.CompanyId,
            command.ActorUserId,
            AuditEventActions.AccountingAccountCreated,
            AuditTargetTypes.FinanceAccount,
            account.Id.ToString("D"),
            $"Account {account.Code} was created for future postings.",
            command.CorrelationId,
            nowUtc,
            new Dictionary<string, string?>
            {
                ["code"] = account.Code,
                ["name"] = account.Name,
                ["accountClass"] = account.AccountClass,
                ["sourceCatalogKey"] = command.SourceCatalogKey,
                ["sourceCatalogVersion"] = command.SourceCatalogVersion,
                ["sourceCatalogSha256"] = command.SourceCatalogSha256,
                ["accountingSemanticsConfirmed"] = command.SourceCatalogKey is null ? null : command.AccountingSemanticsConfirmed.ToString().ToLowerInvariant(),
                ["companySuitabilityConfirmed"] = command.SourceCatalogKey is null ? null : command.CompanySuitabilityConfirmed.ToString().ToLowerInvariant()
            },
            cancellationToken);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.AccountCodeConflict,
                "An account with this code already exists.",
                isConflict: true);
        }

        return await GetAccountAsync(new GetAccountingAccountQuery(command.CompanyId, account.Id), cancellationToken);
    }

    private static AccountingChartCatalogAccountDto MapCatalogAccount(
        AccountingChartCatalogAccountDefinition account,
        bool isAlreadyAdded) => new(
        account.Code,
        account.NameSv,
        account.NameVariantsSv,
        account.NameVariantsSv.Count > 1,
        account.IsK2Allowed,
        account.IsSubAccount,
        account.ParentAccountCode,
        account.GroupCode,
        account.GroupNameSv,
        account.SuggestedAccountClass,
        account.SuggestedNormalBalance,
        true,
        true,
        isAlreadyAdded);

    public async Task<AccountingAccountDetailDto> RenameAccountAsync(
        RenameAccountingAccountCommand command,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(command.CompanyId);
        ValidateActor(command.ActorUserId);
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var account = await LoadAccountForMutationAsync(command.CompanyId, command.AccountId, cancellationToken);
        EnsureExpectedVersion(account, command.ExpectedUpdatedUtc);
        var previousName = account.Name;
        account.Rename(command.Name, nowUtc);
        _dbContext.AccountingAccountLifecycleHistory.Add(CreateLifecycleHistory(
            account, AccountingAccountLifecycleChangeTypes.Renamed, $"Account renamed from {previousName}.", command.ActorUserId, nowUtc));
        await WriteAuditAsync(
            command.CompanyId,
            command.ActorUserId,
            AuditEventActions.AccountingAccountRenamed,
            AuditTargetTypes.FinanceAccount,
            account.Id.ToString("D"),
            $"Account {account.Code} was renamed.",
            command.CorrelationId,
            nowUtc,
            new Dictionary<string, string?> { ["previousName"] = previousName, ["name"] = account.Name },
            cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetAccountAsync(new GetAccountingAccountQuery(command.CompanyId, account.Id), cancellationToken);
    }

    public async Task<AccountingAccountDetailDto> DeactivateAccountAsync(
        DeactivateAccountingAccountCommand command,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(command.CompanyId);
        ValidateActor(command.ActorUserId);
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var account = await LoadAccountForMutationAsync(command.CompanyId, command.AccountId, cancellationToken);
        EnsureExpectedVersion(account, command.ExpectedUpdatedUtc);

        var configuredRole = await _dbContext.AccountingConfigurationAccountRoles
            .AsNoTracking()
            .AnyAsync(role => role.CompanyId == command.CompanyId && role.FinanceAccountId == account.Id, cancellationToken);
        if (configuredRole || !string.IsNullOrWhiteSpace(account.ControlAccountRole))
        {
            throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.AccountProtected,
                "This account is required by the accounting setup. Assign the role to another compatible account before deactivating it.",
                isConflict: true);
        }

        var hasPostedHistory = await HasPostedHistoryAsync(command.CompanyId, account.Id, cancellationToken);
        if (hasPostedHistory)
        {
            throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.AccountHasPostedHistory,
                "This account has posted history and cannot be deactivated. Create a replacement account for future postings.",
                isConflict: true);
        }

        account.Deactivate(command.EffectiveTo, nowUtc);
        await WriteAuditAsync(
            command.CompanyId,
            command.ActorUserId,
            AuditEventActions.AccountingAccountDeactivated,
            AuditTargetTypes.FinanceAccount,
            account.Id.ToString("D"),
            $"Account {account.Code} was deactivated for future postings.",
            command.CorrelationId,
            nowUtc,
            new Dictionary<string, string?> { ["effectiveTo"] = command.EffectiveTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetAccountAsync(new GetAccountingAccountQuery(command.CompanyId, account.Id), cancellationToken);
    }

    public async Task<AccountingAccountLifecyclePreviewDto> PreviewAccountLifecycleAsync(
        PreviewAccountingAccountLifecycleQuery query, CancellationToken cancellationToken)
    {
        ValidateCompanyId(query.CompanyId);
        var account = await _dbContext.FinanceAccounts.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == query.CompanyId && x.Id == query.AccountId, cancellationToken)
            ?? throw MissingAccount();
        var dependencies = await LoadAccountDependenciesAsync(query.CompanyId, query.AccountId, cancellationToken);
        var hasPostedHistory = dependencies.Any(x => x.DependencyType == "posted_journals" && x.Count > 0);
        var issues = new List<AccountingConfigurationIssueDto>();
        var restriction = FinanceAccountPostingRestrictionValues.Normalize(query.PostingRestriction);
        _ = FinanceAccountClassValues.NormalizeOptional(query.AccountClass)
            ?? throw new ArgumentException("Account class is required.", nameof(query.AccountClass));
        _ = FinanceNormalBalanceValues.NormalizeOptional(query.NormalBalance)
            ?? throw new ArgumentException("Normal balance is required.", nameof(query.NormalBalance));

        var retirementRequested = query.EffectiveTo.HasValue || restriction == FinanceAccountPostingRestrictionValues.All;
        if (retirementRequested && hasPostedHistory && !query.ReplacementAccountId.HasValue)
            issues.Add(new(AccountingGovernanceReasonCodes.ReplacementRequired,
                "Choose a compatible replacement account before retiring an account with posted history.", account.Code));
        if (query.ReplacementAccountId.HasValue)
        {
            var replacement = await _dbContext.FinanceAccounts.AsNoTracking().SingleOrDefaultAsync(x =>
                x.CompanyId == query.CompanyId && x.Id == query.ReplacementAccountId.Value, cancellationToken);
            if (replacement is null || replacement.Id == account.Id || !replacement.IsPostingEnabled ||
                replacement.AccountClass != FinanceAccountClassValues.NormalizeOptional(query.AccountClass))
                issues.Add(new(AccountingGovernanceReasonCodes.ReplacementInvalid,
                    "The replacement must be a different active account in the same account class.", account.Code));
        }
        if (query.EffectiveTo.HasValue && query.EffectiveTo.Value < query.EffectiveFrom)
            issues.Add(new(AccountingGovernanceReasonCodes.LifecycleConflict,
                "The retirement date cannot be earlier than the lifecycle effective date.", account.Code));

        return new AccountingAccountLifecyclePreviewDto(account.Id, account.Code, hasPostedHistory,
            retirementRequested && hasPostedHistory, issues.Count == 0, dependencies, issues);
    }

    public async Task<AccountingAccountDetailDto> ApplyAccountLifecycleAsync(
        ApplyAccountingAccountLifecycleCommand command, CancellationToken cancellationToken)
    {
        ValidateCompanyId(command.CompanyId); ValidateActor(command.ActorUserId);
        var preview = await PreviewAccountLifecycleAsync(new(command.CompanyId, command.AccountId,
            command.EffectiveFrom, command.EffectiveTo, command.ReplacementAccountId, command.AccountClass,
            command.NormalBalance, command.IsReportable, command.PostingRestriction), cancellationToken);
        if (!preview.CanApply)
        {
            var issue = preview.Issues[0];
            throw new AccountingConfigurationException(issue.ReasonCode, issue.Explanation, isConflict: true);
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var account = await LoadAccountForMutationAsync(command.CompanyId, command.AccountId, cancellationToken);
        if (account.LifecycleVersion != command.ExpectedLifecycleVersion)
            throw new AccountingConfigurationException(AccountingGovernanceReasonCodes.LifecycleConflict,
                "This account lifecycle changed after it was loaded. Reload the impact preview and try again.", isConflict: true);
        account.ApplyGovernedLifecycle(command.Name, command.AccountClass, command.NormalBalance,
            command.IsReportable, command.PostingRestriction, command.EffectiveFrom, command.EffectiveTo,
            command.ReplacementAccountId, command.Reason, nowUtc);
        var changeType = command.EffectiveTo.HasValue || account.PostingRestriction == FinanceAccountPostingRestrictionValues.All
            ? AccountingAccountLifecycleChangeTypes.Retired : AccountingAccountLifecycleChangeTypes.Governed;
        _dbContext.AccountingAccountLifecycleHistory.Add(CreateLifecycleHistory(account, changeType, command.Reason, command.ActorUserId, nowUtc));
        await WriteAuditAsync(command.CompanyId, command.ActorUserId, "accounting.account.lifecycle_changed",
            AuditTargetTypes.FinanceAccount, account.Id.ToString("D"), command.Reason, command.CorrelationId, nowUtc,
            new Dictionary<string, string?> { ["effectiveFrom"] = command.EffectiveFrom.ToString("yyyy-MM-dd"),
                ["effectiveTo"] = command.EffectiveTo?.ToString("yyyy-MM-dd"), ["replacementAccountId"] = command.ReplacementAccountId?.ToString("D"),
                ["postingRestriction"] = account.PostingRestriction, ["isReportable"] = account.IsReportable.ToString().ToLowerInvariant() }, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken); await transaction.CommitAsync(cancellationToken);
        AccountingGovernanceTelemetry.LifecycleChanged(changeType);
        return await GetAccountAsync(new(command.CompanyId, account.Id), cancellationToken);
    }

    public async Task<IReadOnlyList<AccountingSeriesPolicyDto>> GetSeriesPoliciesAsync(Guid companyId, CancellationToken cancellationToken)
    {
        ValidateCompanyId(companyId);
        var policies = await _dbContext.AccountingSeriesPolicies.AsNoTracking().Where(x => x.CompanyId == companyId)
            .OrderBy(x => x.SeriesKind).ThenBy(x => x.SourceType).ThenBy(x => x.TransactionType).ToListAsync(cancellationToken);
        var voucherSeries = await _dbContext.VoucherSeries.AsNoTracking().Where(x => x.CompanyId == companyId).ToDictionaryAsync(x => x.Id, cancellationToken);
        var documentSeries = await _dbContext.StatutoryDocumentSeries.AsNoTracking().Where(x => x.CompanyId == companyId).ToDictionaryAsync(x => x.Id, cancellationToken);
        var results = new List<AccountingSeriesPolicyDto>(policies.Count);
        foreach (var policy in policies)
        {
            var code = policy.SeriesKind == AccountingSeriesKinds.Voucher && voucherSeries.TryGetValue(policy.SeriesId, out var voucher) ? voucher.Code
                : documentSeries.TryGetValue(policy.SeriesId, out var document) ? document.Code : "?";
            var name = policy.SeriesKind == AccountingSeriesKinds.Voucher && voucherSeries.TryGetValue(policy.SeriesId, out voucher) ? voucher.DisplayName
                : documentSeries.TryGetValue(policy.SeriesId, out document) ? document.DocumentType : "Missing series";
            var gaps = policy.SeriesKind == AccountingSeriesKinds.Voucher
                ? await CountUnexplainedVoucherGapsAsync(companyId, policy.SeriesId, policy.FiscalYear, cancellationToken) : 0;
            results.Add(new(policy.Id, policy.SeriesKind, policy.SeriesId, code, name, policy.SourceType,
                policy.TransactionType, policy.FiscalYear, policy.LocationDimensionMemberId, policy.Jurisdiction,
                policy.PolicyPackKey, policy.PolicyPackVersion, policy.ProviderKey, policy.ProviderSeriesCode,
                policy.IsActive, policy.Version, gaps));
        }
        var configuration = await RequireConfigurationAsync(companyId, cancellationToken);
        foreach (var voucher in voucherSeries.Values.Where(x => policies.All(p => p.SeriesKind != AccountingSeriesKinds.Voucher || p.SeriesId != x.Id)))
            results.Add(new(Guid.Empty, AccountingSeriesKinds.Voucher, voucher.Id, voucher.Code, voucher.DisplayName,
                "*", "*", null, null, null, configuration.PolicyPackKey, configuration.PolicyPackVersion,
                null, null, voucher.IsActive, 0, await CountUnexplainedVoucherGapsAsync(companyId, voucher.Id, null, cancellationToken)));
        foreach (var document in documentSeries.Values.Where(x => policies.All(p => p.SeriesKind != AccountingSeriesKinds.StatutoryDocument || p.SeriesId != x.Id)))
            results.Add(new(Guid.Empty, AccountingSeriesKinds.StatutoryDocument, document.Id, document.Code, document.DocumentType,
                "*", document.DocumentType, document.FiscalYearStart.Year, null, null, configuration.PolicyPackKey,
                configuration.PolicyPackVersion, null, null, document.IsActive, 0, 0));
        return results;
    }

    public async Task<AccountingSeriesPolicyDto> SaveSeriesPolicyAsync(SaveAccountingSeriesPolicyCommand command, CancellationToken cancellationToken)
    {
        ValidateCompanyId(command.CompanyId); ValidateActor(command.ActorUserId);
        var config = await RequireConfigurationAsync(command.CompanyId, cancellationToken);
        if (command.LocationDimensionMemberId.HasValue && !await _dbContext.AccountingDimensionMembers.AsNoTracking()
                .AnyAsync(x => x.CompanyId == command.CompanyId && x.Id == command.LocationDimensionMemberId.Value, cancellationToken))
            throw new AccountingConfigurationException(AccountingGovernanceReasonCodes.SeriesPolicyConflict, "The selected location dimension member was not found.");
        var validSeries = command.SeriesKind switch
        {
            AccountingSeriesKinds.Voucher => await _dbContext.VoucherSeries.AsNoTracking().AnyAsync(x => x.CompanyId == command.CompanyId && x.Id == command.SeriesId, cancellationToken),
            AccountingSeriesKinds.StatutoryDocument => await _dbContext.StatutoryDocumentSeries.AsNoTracking().AnyAsync(x => x.CompanyId == command.CompanyId && x.Id == command.SeriesId, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(command.SeriesKind), "Series kind is not supported.")
        };
        if (!validSeries) throw new AccountingConfigurationException(AccountingGovernanceReasonCodes.SeriesPolicyConflict, "The selected accounting series was not found.");
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        AccountingSeriesPolicy policy;
        if (command.PolicyId.HasValue)
        {
            policy = await _dbContext.AccountingSeriesPolicies.SingleOrDefaultAsync(x => x.CompanyId == command.CompanyId && x.Id == command.PolicyId.Value, cancellationToken)
                ?? throw new AccountingConfigurationException(AccountingGovernanceReasonCodes.SeriesPolicyConflict, "The series policy was not found.");
            if (command.ExpectedVersion != policy.Version) throw new AccountingConfigurationException(AccountingGovernanceReasonCodes.SeriesPolicyConflict, "The series policy changed after it was loaded.", isConflict: true);
            if (policy.SeriesId != command.SeriesId || policy.SeriesKind != command.SeriesKind) throw new AccountingConfigurationException(AccountingGovernanceReasonCodes.SeriesPolicyConflict, "A policy cannot be moved to another issued series.", isConflict: true);
            policy.Update(command.SourceType, command.TransactionType, command.FiscalYear, command.LocationDimensionMemberId,
                command.Jurisdiction, config.PolicyPackKey, config.PolicyPackVersion, command.ProviderKey,
                command.ProviderSeriesCode, command.IsActive, command.ActorUserId, nowUtc);
        }
        else
        {
            policy = new AccountingSeriesPolicy(Guid.NewGuid(), command.CompanyId, command.SeriesKind, command.SeriesId,
                command.SourceType, command.TransactionType, command.FiscalYear, command.LocationDimensionMemberId,
                command.Jurisdiction, config.PolicyPackKey, config.PolicyPackVersion, command.ProviderKey,
                command.ProviderSeriesCode, command.IsActive, command.ActorUserId, nowUtc);
            _dbContext.AccountingSeriesPolicies.Add(policy);
        }
        await WriteAuditAsync(command.CompanyId, command.ActorUserId, "accounting.series.policy_saved", "accounting_series_policy",
            policy.Id.ToString("D"), "Accounting series policy saved.", command.CorrelationId, nowUtc,
            new Dictionary<string, string?> { ["seriesKind"] = policy.SeriesKind, ["seriesId"] = policy.SeriesId.ToString("D"),
                ["sourceType"] = policy.SourceType, ["transactionType"] = policy.TransactionType, ["fiscalYear"] = policy.FiscalYear?.ToString(CultureInfo.InvariantCulture) }, cancellationToken);
        var operation = command.PolicyId.HasValue ? "updated" : "created";
        try { await _dbContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException) { throw new AccountingConfigurationException(AccountingGovernanceReasonCodes.SeriesPolicyConflict, "Another policy already governs this source, transaction, fiscal year, and location.", isConflict: true); }
        AccountingGovernanceTelemetry.SeriesPolicyChanged(policy.SeriesKind, operation);
        return (await GetSeriesPoliciesAsync(command.CompanyId, cancellationToken)).Single(x => x.Id == policy.Id);
    }

    public async Task<AccountingSeriesPolicyDto> RecordVoucherGapEvidenceAsync(RecordVoucherGapEvidenceCommand command, CancellationToken cancellationToken)
    {
        ValidateCompanyId(command.CompanyId); ValidateActor(command.ActorUserId);
        var sequence = await _dbContext.VoucherSequences.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == command.CompanyId && x.VoucherSeriesId == command.VoucherSeriesId && x.FiscalYear == command.FiscalYear, cancellationToken);
        var issued = await _dbContext.LedgerEntries.AsNoTracking().AnyAsync(x => x.CompanyId == command.CompanyId && x.VoucherSeriesId == command.VoucherSeriesId && x.VoucherFiscalYear == command.FiscalYear && x.VoucherSequenceNumber == command.MissingNumber, cancellationToken);
        if (sequence is null || command.MissingNumber > sequence.LastAllocatedNumber || issued)
            throw new AccountingConfigurationException(AccountingGovernanceReasonCodes.VoucherGapNotFound, "The requested voucher number is not an unexplained gap.");
        var evidence = new AccountingVoucherGapEvidence(Guid.NewGuid(), command.CompanyId, command.VoucherSeriesId,
            command.FiscalYear, command.MissingNumber, command.Reason, command.ActorUserId, _timeProvider.GetUtcNow().UtcDateTime);
        _dbContext.AccountingVoucherGapEvidence.Add(evidence);
        await WriteAuditAsync(command.CompanyId, command.ActorUserId, "accounting.voucher.gap_explained",
            "accounting_voucher_gap", evidence.Id.ToString("D"), command.Reason, command.CorrelationId,
            evidence.RecordedUtc, new Dictionary<string, string?>
            {
                ["voucherSeriesId"] = command.VoucherSeriesId.ToString("D"),
                ["fiscalYear"] = command.FiscalYear.ToString(CultureInfo.InvariantCulture),
                ["missingNumber"] = command.MissingNumber.ToString(CultureInfo.InvariantCulture)
            }, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
        AccountingGovernanceTelemetry.GapExplained();
        return (await GetSeriesPoliciesAsync(command.CompanyId, cancellationToken)).First(x => x.SeriesKind == AccountingSeriesKinds.Voucher && x.SeriesId == command.VoucherSeriesId);
    }

    public Task<CommerceAccountingCapabilityDto> GetCommerceCapabilityAsync(Guid companyId, CancellationToken cancellationToken)
    {
        ValidateCompanyId(companyId); cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new CommerceAccountingCapabilityDto("unsupported", "finance-commerce.v1", false, false, false,
            ["sale.finalized", "sale.reversed", "purchase.received"],
            "Finance accepts versioned commerce facts for integration traceability, but inventory quantity, valuation, and COGS accounting remain external and are blocked."));
    }

    public async Task<CommerceAccountingEventResultDto> SubmitCommerceEventAsync(SubmitCommerceAccountingEventCommand command, CancellationToken cancellationToken)
    {
        ValidateCompanyId(command.CompanyId); ValidateActor(command.ActorUserId);
        if (command.RequiresInventoryAccounting)
        {
            AccountingGovernanceTelemetry.CommerceEvent("rejected", AccountingGovernanceReasonCodes.InventoryUnsupported);
            throw new AccountingConfigurationException(AccountingGovernanceReasonCodes.InventoryUnsupported,
                "Inventory quantity, valuation, and COGS accounting are not supported by Finance. Keep quantity state in the commerce system and integrate only supported accounting documents.");
        }
        var capability = await GetCommerceCapabilityAsync(command.CompanyId, cancellationToken);
        var eventType = command.EventType?.Trim().ToLowerInvariant();
        if (!string.Equals(command.ContractVersion, capability.ContractVersion, StringComparison.Ordinal) || !capability.AcceptedEventTypes.Contains(eventType!, StringComparer.Ordinal))
        {
            AccountingGovernanceTelemetry.CommerceEvent("rejected", AccountingGovernanceReasonCodes.CommerceContractUnsupported);
            throw new AccountingConfigurationException(AccountingGovernanceReasonCodes.CommerceContractUnsupported, "The commerce event contract version or event type is not supported.");
        }
        var existing = await _dbContext.AccountingCommerceEventReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == command.CompanyId && x.EventId == command.EventId && x.EventVersion == command.EventVersion, cancellationToken);
        if (existing is not null)
        {
            AccountingGovernanceTelemetry.CommerceEvent("replayed", "none");
            return new(existing.EventId, existing.EventVersion, "accepted", "The versioned commerce event was already accepted; no inventory quantity state was created.");
        }
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        _dbContext.AccountingCommerceEventReceipts.Add(new(Guid.NewGuid(), command.CompanyId, command.EventId,
            command.EventVersion, command.ContractVersion, eventType!, command.SourceSystem, command.OccurredUtc, "accepted", nowUtc));
        await WriteAuditAsync(command.CompanyId, command.ActorUserId, "accounting.commerce.event_accepted", "accounting_commerce_event",
            $"{command.EventId:D}:{command.EventVersion}", "Versioned commerce event accepted without creating inventory quantity state.", command.CorrelationId, nowUtc,
            new Dictionary<string, string?> { ["eventType"] = eventType, ["sourceSystem"] = command.SourceSystem, ["contractVersion"] = command.ContractVersion }, cancellationToken);
        try { await _dbContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException) { _dbContext.ChangeTracker.Clear(); }
        AccountingGovernanceTelemetry.CommerceEvent("accepted", "none");
        return new(command.EventId, command.EventVersion, "accepted", "The commerce fact was accepted for integration traceability; inventory quantity and valuation remain external.");
    }

    public async Task<IReadOnlyList<AccountingFiscalYearDto>> GetFiscalYearsAsync(
        GetAccountingPeriodsQuery query,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(query.CompanyId);
        var configuration = await RequireConfigurationAsync(query.CompanyId, cancellationToken);
        var periods = await _dbContext.FiscalPeriods
            .AsNoTracking()
            .Where(period => period.CompanyId == query.CompanyId)
            .OrderBy(period => period.StartUtc)
            .ToListAsync(cancellationToken);

        return periods
            .GroupBy(period => ResolveFiscalYearStart(DateOnly.FromDateTime(period.StartUtc), configuration.FiscalYearStartMonth, configuration.FiscalYearStartDay))
            .OrderByDescending(group => group.Key)
            .Select(group => BuildFiscalYear(group.Key, group.OrderBy(period => period.StartUtc).ToArray()))
            .ToArray();
    }

    public async Task<AccountingPeriodDto> GetPeriodAsync(
        GetAccountingPeriodQuery query,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(query.CompanyId);
        var period = await _dbContext.FiscalPeriods
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == query.CompanyId && item.Id == query.PeriodId, cancellationToken)
            ?? throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.PeriodNotFound,
                "The accounting period was not found.");
        return MapPeriod(period);
    }

    public async Task<AccountingFiscalYearPreviewDto> PreviewFiscalYearAsync(
        PreviewAccountingFiscalYearQuery query,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(query.CompanyId);
        await RequireConfigurationAsync(query.CompanyId, cancellationToken);
        var periods = BuildMonthlyPeriods(query.FiscalYearStart);
        var existing = await LoadPeriodsInFiscalYearAsync(query.CompanyId, query.FiscalYearStart, cancellationToken);
        var issues = new List<AccountingConfigurationIssueDto>();
        AddPeriodConflicts(periods, existing, issues);
        return new AccountingFiscalYearPreviewDto(
            query.CompanyId,
            query.FiscalYearStart,
            query.FiscalYearStart.AddYears(1).AddDays(-1),
            issues.All(issue => !issue.IsBlocking),
            periods,
            issues);
    }

    public async Task<AccountingFiscalYearCreationDto> CreateFiscalYearAsync(
        CreateAccountingFiscalYearCommand command,
        CancellationToken cancellationToken)
    {
        ValidateCompanyId(command.CompanyId);
        ValidateActor(command.ActorUserId);
        var preview = await PreviewFiscalYearAsync(
            new PreviewAccountingFiscalYearQuery(command.CompanyId, command.FiscalYearStart),
            cancellationToken);
        var blocking = preview.Issues.FirstOrDefault(issue => issue.IsBlocking);
        if (blocking is not null)
        {
            throw new AccountingConfigurationException(blocking.ReasonCode, blocking.Explanation, isConflict: true);
        }

        var existing = await LoadPeriodsInFiscalYearAsync(command.CompanyId, command.FiscalYearStart, cancellationToken);
        var missingPeriods = preview.Periods
            .Where(period => existing.All(item => !MatchesPeriod(period, item)))
            .ToArray();
        if (missingPeriods.Length == 0)
        {
            return new AccountingFiscalYearCreationDto(BuildFiscalYear(command.FiscalYearStart, existing), WasAlreadyPresent: true);
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        foreach (var period in missingPeriods)
        {
            _dbContext.FiscalPeriods.Add(CreatePeriodEntity(command.CompanyId, period, nowUtc));
        }

        await WriteAuditAsync(
            command.CompanyId,
            command.ActorUserId,
            AuditEventActions.AccountingFiscalYearCreated,
            AuditTargetTypes.FiscalPeriod,
            command.FiscalYearStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "A fiscal year and its monthly accounting periods were created.",
            command.CorrelationId,
            nowUtc,
            new Dictionary<string, string?>
            {
                ["fiscalYearStart"] = command.FiscalYearStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["periodCount"] = missingPeriods.Length.ToString(CultureInfo.InvariantCulture),
                ["idempotencyKey"] = NormalizeOptional(command.IdempotencyKey, 128)
            },
            cancellationToken);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            _dbContext.ChangeTracker.Clear();
            existing = await LoadPeriodsInFiscalYearAsync(command.CompanyId, command.FiscalYearStart, cancellationToken);
            if (preview.Periods.All(period => existing.Any(item => MatchesPeriod(period, item))))
            {
                return new AccountingFiscalYearCreationDto(BuildFiscalYear(command.FiscalYearStart, existing), WasAlreadyPresent: true);
            }

            throw SetupConflict("The fiscal year conflicted with another change. Reload periods and try again.");
        }

        var created = await LoadPeriodsInFiscalYearAsync(command.CompanyId, command.FiscalYearStart, cancellationToken);
        return new AccountingFiscalYearCreationDto(BuildFiscalYear(command.FiscalYearStart, created), WasAlreadyPresent: false);
    }

    private async Task<AccountingSetupCompletionDto> BuildCompletionAsync(
        Guid companyId,
        bool wasAlreadyApplied,
        CancellationToken cancellationToken)
    {
        var status = await _configurationService.GetSetupStatusAsync(new GetAccountingSetupStatusQuery(companyId), cancellationToken);
        var accountCount = await _dbContext.FinanceAccounts.CountAsync(account => account.CompanyId == companyId && account.AccountClass != null, cancellationToken);
        var periodCount = await _dbContext.FiscalPeriods.CountAsync(period => period.CompanyId == companyId, cancellationToken);
        var seriesCount = await _dbContext.VoucherSeries.CountAsync(series => series.CompanyId == companyId, cancellationToken);
        return new AccountingSetupCompletionDto(status, accountCount, periodCount, seriesCount, wasAlreadyApplied);
    }

    private async Task<bool> MatchesCompletedSetupAsync(
        CompleteAccountingSetupCommand command,
        CancellationToken cancellationToken)
    {
        var configuration = await _dbContext.AccountingConfigurations
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == command.CompanyId, cancellationToken);
        if (configuration is null ||
            !string.Equals(configuration.BaseCurrency, NormalizeCurrency(command.BaseCurrency), StringComparison.OrdinalIgnoreCase) ||
            configuration.FiscalYearStartMonth != command.FiscalYearStart.Month ||
            configuration.FiscalYearStartDay != command.FiscalYearStart.Day ||
            !string.Equals(configuration.PolicyPackKey, command.PolicyPackKey, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(configuration.PolicyPackVersion, command.PolicyPackVersion, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var pack = _packResolver.Resolve(command.PolicyPackKey, command.PolicyPackVersion);
        var templateChart = ResolveChart(pack, command.ChartTemplateKey);
        var chart = await ResolveSetupChartAsync(
            command.CompanyId,
            NormalizeCurrency(command.BaseCurrency),
            templateChart,
            warnings: null,
            cancellationToken);
        var codes = chart.Accounts.Select(account => account.Code).ToArray();
        var accountCount = await _dbContext.FinanceAccounts.CountAsync(
            account => account.CompanyId == command.CompanyId && codes.Contains(account.Code),
            cancellationToken);
        var periods = await LoadPeriodsInFiscalYearAsync(command.CompanyId, command.FiscalYearStart, cancellationToken);
        var seriesCodes = DefaultVoucherSeries.Select(series => series.Code).ToArray();
        var seriesCount = await _dbContext.VoucherSeries.CountAsync(
            series => series.CompanyId == command.CompanyId && seriesCodes.Contains(series.Code),
            cancellationToken);
        return accountCount == chart.Accounts.Count &&
               BuildMonthlyPeriods(command.FiscalYearStart).All(period => periods.Any(item => MatchesPeriod(period, item))) &&
               seriesCount == DefaultVoucherSeries.Count;
    }

    private async Task<AccountingConfiguration> RequireConfigurationAsync(Guid companyId, CancellationToken cancellationToken) =>
        await _dbContext.AccountingConfigurations
            .AsNoTracking()
            .SingleOrDefaultAsync(configuration => configuration.CompanyId == companyId, cancellationToken)
        ?? throw new AccountingConfigurationException(
            AccountingConfigurationReasonCodes.ConfigurationNotFound,
            "Complete accounting setup before administering accounts or periods.");

    private async Task<FinanceAccount> LoadAccountForMutationAsync(Guid companyId, Guid accountId, CancellationToken cancellationToken) =>
        await _dbContext.FinanceAccounts.SingleOrDefaultAsync(
            account => account.CompanyId == companyId && account.Id == accountId,
            cancellationToken) ?? throw MissingAccount();

    private static void EnsureExpectedVersion(FinanceAccount account, DateTime expectedUpdatedUtc)
    {
        if (expectedUpdatedUtc == default || account.UpdatedUtc != expectedUpdatedUtc)
        {
            throw new AccountingConfigurationException(
                AccountingConfigurationReasonCodes.ConcurrencyConflict,
                "This account changed after it was loaded. Reload the account and try again.",
                isConflict: true);
        }
    }

    private async Task<AccountPresentationContext> LoadAccountPresentationContextAsync(
        Guid companyId,
        IEnumerable<Guid> accountIds,
        CancellationToken cancellationToken)
    {
        var ids = accountIds.Distinct().ToArray();
        var postedCounts = await _dbContext.LedgerEntryLines
            .AsNoTracking()
            .Where(line => line.CompanyId == companyId && ids.Contains(line.FinanceAccountId) && line.LedgerEntry.Status == LedgerEntryStatuses.Posted)
            .GroupBy(line => line.FinanceAccountId)
            .Select(group => new { AccountId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(x => x.AccountId, x => x.Count, cancellationToken);
        var roles = await _dbContext.AccountingConfigurationAccountRoles
            .AsNoTracking()
            .Where(role => role.CompanyId == companyId && ids.Contains(role.FinanceAccountId))
            .ToListAsync(cancellationToken);
        var mappings = await _dbContext.FinancialStatementMappings
            .AsNoTracking()
            .Where(mapping => mapping.CompanyId == companyId && ids.Contains(mapping.FinanceAccountId) && mapping.IsActive)
            .ToListAsync(cancellationToken);
        var configuration = await _dbContext.AccountingConfigurations.AsNoTracking().SingleOrDefaultAsync(item => item.CompanyId == companyId, cancellationToken);
        var histories = await _dbContext.AccountingAccountLifecycleHistory.AsNoTracking()
            .Where(x => x.CompanyId == companyId && ids.Contains(x.FinanceAccountId))
            .OrderByDescending(x => x.Version).ToListAsync(cancellationToken);
        var replacementIds = await _dbContext.FinanceAccounts.AsNoTracking()
            .Where(x => x.CompanyId == companyId && ids.Contains(x.Id) && x.ReplacementAccountId.HasValue)
            .Select(x => x.ReplacementAccountId!.Value).Distinct().ToArrayAsync(cancellationToken);
        var replacementCodes = await _dbContext.FinanceAccounts.AsNoTracking()
            .Where(x => x.CompanyId == companyId && replacementIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Code, cancellationToken);
        var roleNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (configuration is not null && _packResolver.TryResolve(configuration.PolicyPackKey, configuration.PolicyPackVersion, out var pack) && pack is not null)
        {
            foreach (var role in pack.Definition.AccountRoles)
            {
                roleNames[role.Key] = role.DisplayName;
            }
        }

        var dependencyCounts = ids.ToDictionary(id => id, id => postedCounts.GetValueOrDefault(id)
            + roles.Count(x => x.FinanceAccountId == id) + mappings.Count(x => x.FinanceAccountId == id));
        return new AccountPresentationContext(postedCounts.Keys.ToHashSet(), roles, mappings, roleNames,
            histories, replacementCodes, dependencyCounts);
    }

    private static AccountingAccountListItemDto BuildAccountListItem(FinanceAccount account, AccountPresentationContext context)
    {
        var protection = ResolveProtection(account, context);
        return new AccountingAccountListItemDto(
            account.Id,
            account.Code,
            account.Name,
            DisplayAccountClass(account.AccountClass),
            DisplayNormalBalance(account.NormalBalance),
            account.Currency,
            account.EffectiveFrom,
            account.EffectiveTo,
            account.IsPostingEnabled,
            context.PostedAccountIds.Contains(account.Id),
            protection.IsProtected,
            protection.Reason,
            ResolveRoleName(account, context),
            ResolveReportingPlacement(account.Id, context.Mappings),
            account.UpdatedUtc,
            account.IsReportable,
            account.PostingRestriction,
            account.ReplacementAccountId,
            ResolveLifecycleStatus(account),
            account.LifecycleVersion,
            context.DependencyCounts.GetValueOrDefault(account.Id));
    }

    private static AccountingAccountDetailDto BuildAccountDetail(FinanceAccount account, AccountPresentationContext context)
    {
        var protection = ResolveProtection(account, context);
        return new AccountingAccountDetailDto(
            account.Id,
            account.Code,
            account.Name,
            DisplayAccountClass(account.AccountClass),
            DisplayNormalBalance(account.NormalBalance),
            account.Currency,
            account.EffectiveFrom,
            account.EffectiveTo,
            account.IsPostingEnabled,
            account.RestrictManualPosting,
            context.PostedAccountIds.Contains(account.Id),
            protection.IsProtected,
            protection.Reason,
            ResolveRoleName(account, context),
            ResolveReportingPlacement(account.Id, context.Mappings),
            account.CreatedUtc,
            account.UpdatedUtc,
            account.IsReportable,
            account.PostingRestriction,
            account.ReplacementAccountId,
            account.ReplacementAccountId.HasValue ? context.ReplacementCodes.GetValueOrDefault(account.ReplacementAccountId.Value) : null,
            ResolveLifecycleStatus(account),
            account.LifecycleVersion,
            context.Histories.Where(x => x.FinanceAccountId == account.Id).Select(x => new AccountingAccountLifecycleHistoryDto(
                x.Version, x.ChangeType, x.Name, x.AccountClass, x.NormalBalance, x.IsReportable,
                x.PostingRestriction, x.EffectiveFrom, x.EffectiveTo, x.ReplacementAccountId, x.Reason,
                x.ActorUserId, x.RecordedUtc)).ToArray());
    }

    private static (bool IsProtected, string? Reason) ResolveProtection(FinanceAccount account, AccountPresentationContext context)
    {
        if (context.PostedAccountIds.Contains(account.Id))
        {
            return (true, "This account has posted history and cannot be deleted or deactivated.");
        }

        if (context.Roles.Any(role => role.FinanceAccountId == account.Id) || !string.IsNullOrWhiteSpace(account.ControlAccountRole))
        {
            return (true, "This account is required by the accounting setup. Assign its role elsewhere before deactivating it.");
        }

        return (false, null);
    }

    private static string? ResolveRoleName(FinanceAccount account, AccountPresentationContext context)
    {
        var roleKey = context.Roles.FirstOrDefault(role => role.FinanceAccountId == account.Id)?.RoleKey ?? account.ControlAccountRole;
        return string.IsNullOrWhiteSpace(roleKey)
            ? null
            : context.RoleNames.GetValueOrDefault(roleKey) ?? Humanize(roleKey);
    }

    private static string? ResolveReportingPlacement(Guid accountId, IReadOnlyList<FinancialStatementMapping> mappings)
    {
        var mapping = mappings.FirstOrDefault(item => item.FinanceAccountId == accountId && item.IsActive);
        return mapping is null
            ? null
            : $"{DisplayStatement(mapping.StatementType)} — {Humanize(mapping.ReportSection.ToStorageValue())}";
    }

    private async Task<bool> HasPostedHistoryAsync(Guid companyId, Guid accountId, CancellationToken cancellationToken) =>
        await _dbContext.LedgerEntryLines.AsNoTracking().AnyAsync(
            line => line.CompanyId == companyId && line.FinanceAccountId == accountId && line.LedgerEntry.Status == LedgerEntryStatuses.Posted,
            cancellationToken);

    private async Task<IReadOnlyList<AccountingAccountDependencyDto>> LoadAccountDependenciesAsync(
        Guid companyId, Guid accountId, CancellationToken cancellationToken)
    {
        var posted = await _dbContext.LedgerEntryLines.AsNoTracking().CountAsync(x => x.CompanyId == companyId &&
            x.FinanceAccountId == accountId && x.LedgerEntry.Status == LedgerEntryStatuses.Posted, cancellationToken);
        var mappings = await _dbContext.FinancialStatementMappings.AsNoTracking().CountAsync(x => x.CompanyId == companyId && x.FinanceAccountId == accountId && x.IsActive, cancellationToken);
        var roles = await _dbContext.AccountingConfigurationAccountRoles.AsNoTracking().CountAsync(x => x.CompanyId == companyId && x.FinanceAccountId == accountId, cancellationToken);
        var schedules = await _dbContext.AccountingScheduleLines.AsNoTracking().CountAsync(x => x.CompanyId == companyId && x.FinanceAccountId == accountId, cancellationToken);
        var dimensionPolicies = await _dbContext.AccountingDimensionAccountPolicies.AsNoTracking().CountAsync(x => x.CompanyId == companyId && x.FinanceAccountId == accountId, cancellationToken);
        var assets = await _dbContext.FixedAssetClasses.AsNoTracking().CountAsync(x => x.CompanyId == companyId &&
            (x.CostAccountId == accountId || x.AccumulatedDepreciationAccountId == accountId || x.DepreciationExpenseAccountId == accountId ||
             x.AccumulatedImpairmentAccountId == accountId || x.ImpairmentExpenseAccountId == accountId ||
             x.DisposalGainAccountId == accountId || x.DisposalLossAccountId == accountId), cancellationToken);
        return
        [
            new("posted_journals", "Posted journal lines", posted, false),
            new("account_roles", "Accounting roles", roles, roles > 0),
            new("reporting_mappings", "Reporting mappings", mappings, false),
            new("accounting_schedules", "Recurring schedules", schedules, schedules > 0),
            new("dimension_policies", "Dimension policies", dimensionPolicies, false),
            new("fixed_asset_classes", "Fixed-asset classes", assets, assets > 0)
        ];
    }

    private async Task<int> CountUnexplainedVoucherGapsAsync(Guid companyId, Guid seriesId, int? fiscalYear, CancellationToken cancellationToken)
    {
        var sequences = await _dbContext.VoucherSequences.AsNoTracking().Where(x => x.CompanyId == companyId &&
            x.VoucherSeriesId == seriesId && (!fiscalYear.HasValue || x.FiscalYear == fiscalYear.Value)).ToListAsync(cancellationToken);
        var total = 0L;
        foreach (var sequence in sequences)
        {
            var issued = await _dbContext.LedgerEntries.AsNoTracking().LongCountAsync(x => x.CompanyId == companyId &&
                x.VoucherSeriesId == seriesId && x.VoucherFiscalYear == sequence.FiscalYear && x.VoucherSequenceNumber <= sequence.LastAllocatedNumber, cancellationToken);
            var explained = await _dbContext.AccountingVoucherGapEvidence.AsNoTracking().LongCountAsync(x => x.CompanyId == companyId &&
                x.VoucherSeriesId == seriesId && x.FiscalYear == sequence.FiscalYear && x.MissingNumber <= sequence.LastAllocatedNumber, cancellationToken);
            total += Math.Max(0L, sequence.LastAllocatedNumber - issued - explained);
        }
        return (int)Math.Min(int.MaxValue, total);
    }

    private static AccountingAccountLifecycleHistory CreateLifecycleHistory(FinanceAccount account, string changeType,
        string reason, Guid? actorUserId, DateTime nowUtc) => new(Guid.NewGuid(), account.CompanyId, account.Id,
        account.LifecycleVersion, changeType, account.Name, account.AccountClass ?? account.AccountType,
        account.NormalBalance ?? (account.AccountClass is FinanceAccountClassValues.Liability or FinanceAccountClassValues.Equity or FinanceAccountClassValues.Income
            ? FinanceNormalBalanceValues.Credit : FinanceNormalBalanceValues.Debit), account.IsReportable,
        account.PostingRestriction, account.EffectiveFrom ?? DateOnly.FromDateTime(account.OpenedUtc), account.EffectiveTo,
        account.ReplacementAccountId, reason, actorUserId, nowUtc);

    private static string ResolveLifecycleStatus(FinanceAccount account)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (!account.IsPostingEnabled || account.PostingRestriction == FinanceAccountPostingRestrictionValues.All || account.EffectiveTo < today) return "retired";
        if (account.EffectiveTo.HasValue) return "retirement_scheduled";
        if (account.PostingRestriction == FinanceAccountPostingRestrictionValues.Manual || account.RestrictManualPosting) return "restricted";
        return "active";
    }

    private static AccountingChartTemplateDefinition ResolveChart(IAccountingPolicyPack pack, string chartTemplateKey) =>
        pack.Definition.ChartTemplates.FirstOrDefault(template =>
            string.Equals(template.Key, chartTemplateKey, StringComparison.OrdinalIgnoreCase))
        ?? throw new AccountingConfigurationException(
            AccountingConfigurationReasonCodes.InvalidChartTemplate,
            "The selected chart template is not available for this accounting policy.");

    private async Task<AccountingChartTemplateDefinition> ResolveSetupChartAsync(
        Guid companyId,
        string currency,
        AccountingChartTemplateDefinition template,
        List<AccountingConfigurationIssueDto>? warnings,
        CancellationToken cancellationToken)
    {
        var existingAccounts = await _dbContext.FinanceAccounts
            .AsNoTracking()
            .Where(account => account.CompanyId == companyId)
            .ToListAsync(cancellationToken);
        var accountsByCode = existingAccounts.ToDictionary(account => account.Code, StringComparer.OrdinalIgnoreCase);
        var resolvedAccounts = new List<AccountingChartAccountTemplate>(template.Accounts.Count);

        foreach (var templateAccount in template.Accounts)
        {
            if (!accountsByCode.TryGetValue(templateAccount.Code, out var existing) ||
                IsCompatibleSetupAccount(existing, templateAccount, currency))
            {
                resolvedAccounts.Add(templateAccount);
                continue;
            }

            var resolvedCode = ResolveAvailableSetupCode(templateAccount, currency, accountsByCode);
            resolvedAccounts.Add(templateAccount with { Code = resolvedCode });
            warnings?.Add(new AccountingConfigurationIssueDto(
                AccountingConfigurationReasonCodes.SetupConflict,
                $"Account {templateAccount.Code} is already used by {existing.Name}. It will be preserved, and {templateAccount.Label} will use account {resolvedCode}.",
                templateAccount.Code,
                IsBlocking: false));
        }

        return template with { Accounts = resolvedAccounts };
    }

    private static string ResolveAvailableSetupCode(
        AccountingChartAccountTemplate template,
        string currency,
        IReadOnlyDictionary<string, FinanceAccount> accountsByCode)
    {
        var baseCode = $"VC-{template.Code}";
        for (var suffix = 1; ; suffix++)
        {
            var candidate = suffix == 1 ? baseCode : $"{baseCode}-{suffix}";
            if (!accountsByCode.TryGetValue(candidate, out var existing) ||
                IsCompatibleSetupAccount(existing, template, currency))
            {
                return candidate;
            }
        }
    }

    private static bool IsCompatibleSetupAccount(
        FinanceAccount account,
        AccountingChartAccountTemplate template,
        string currency)
    {
        if (!string.Equals(account.Currency, currency, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var expectedClass = FinanceAccountClassValues.NormalizeOptional(template.AccountClass);
        var existingClass = FinanceAccountClassValues.NormalizeOptional(account.AccountClass);
        if (existingClass is null)
        {
            existingClass = TryNormalizeAccountClass(account.AccountType);
        }

        var expectedBalance = FinanceNormalBalanceValues.NormalizeOptional(template.NormalBalance);
        return string.Equals(existingClass, expectedClass, StringComparison.OrdinalIgnoreCase) &&
               (account.NormalBalance is null ||
                string.Equals(account.NormalBalance, expectedBalance, StringComparison.OrdinalIgnoreCase));
    }

    private static string? TryNormalizeAccountClass(string? value)
    {
        try
        {
            return FinanceAccountClassValues.NormalizeOptional(value);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static Dictionary<string, string> BuildRoleAssignments(
        IAccountingPolicyPack pack,
        AccountingChartTemplateDefinition chart,
        IReadOnlyDictionary<string, string>? overrides,
        List<AccountingConfigurationIssueDto> issues)
    {
        var assignments = chart.Accounts
            .Where(account => !string.IsNullOrWhiteSpace(account.DefaultRoleKey))
            .ToDictionary(account => account.DefaultRoleKey!, account => account.Code, StringComparer.OrdinalIgnoreCase);
        if (overrides is not null)
        {
            foreach (var assignment in overrides)
            {
                assignments[assignment.Key.Trim()] = assignment.Value.Trim();
            }
        }

        foreach (var role in pack.Definition.AccountRoles.Where(role => role.IsRequired))
        {
            if (!assignments.TryGetValue(role.Key, out var accountCode) || string.IsNullOrWhiteSpace(accountCode))
            {
                issues.Add(new AccountingConfigurationIssueDto(
                    AccountingConfigurationReasonCodes.MissingRequiredAccountRole,
                    $"Choose an account for {role.DisplayName}.",
                    role.Key));
                continue;
            }

            if (chart.Accounts.All(account => !string.Equals(account.Code, accountCode, StringComparison.OrdinalIgnoreCase)))
            {
                issues.Add(new AccountingConfigurationIssueDto(
                    AccountingConfigurationReasonCodes.InvalidAccountRole,
                    $"The selected account for {role.DisplayName} is not in this chart template.",
                    role.Key));
            }
        }

        return assignments;
    }

    private static FinancialStatementMapping CreateDefaultStatementMapping(Guid companyId, FinanceAccount account, DateTime nowUtc,
        string? reportingClassification = null)
    {
        var accountClass = FinanceAccountClassValues.NormalizeOptional(account.AccountClass)
            ?? throw new InvalidOperationException("An accounting account requires a class before it can be mapped.");
        var (statement, section, line) = accountClass switch
        {
            FinanceAccountClassValues.Asset => (FinancialStatementType.BalanceSheet, FinancialStatementReportSection.BalanceSheetAssets, FinancialStatementLineClassification.CurrentAsset),
            FinanceAccountClassValues.Liability => (FinancialStatementType.BalanceSheet, FinancialStatementReportSection.BalanceSheetLiabilities, FinancialStatementLineClassification.CurrentLiability),
            FinanceAccountClassValues.Equity => (FinancialStatementType.BalanceSheet, FinancialStatementReportSection.BalanceSheetEquity, FinancialStatementLineClassification.Equity),
            FinanceAccountClassValues.Income => (FinancialStatementType.ProfitAndLoss, FinancialStatementReportSection.ProfitAndLossRevenue, FinancialStatementLineClassification.Revenue),
            FinanceAccountClassValues.Expense => (FinancialStatementType.ProfitAndLoss, FinancialStatementReportSection.ProfitAndLossOperatingExpenses, FinancialStatementLineClassification.OperatingExpense),
            _ => throw new ArgumentOutOfRangeException(nameof(account.AccountClass), "Account class is not supported for financial reporting.")
        };
        if (reportingClassification is not null)
        {
            line = FinancialStatementLineClassificationValues.Parse(reportingClassification);
            section = line switch
            {
                FinancialStatementLineClassification.CostOfSales => FinancialStatementReportSection.ProfitAndLossCostOfSales,
                FinancialStatementLineClassification.NonOperatingIncome or FinancialStatementLineClassification.NonOperatingExpense
                    => FinancialStatementReportSection.ProfitAndLossOtherIncomeExpense,
                FinancialStatementLineClassification.IncomeTax => FinancialStatementReportSection.ProfitAndLossTaxes,
                _ => section
            };
        }
        return new FinancialStatementMapping(Guid.NewGuid(), companyId, account.Id, statement, section, line, true, nowUtc, nowUtc);
    }

    private static IReadOnlyList<AccountingSetupPeriodPreviewDto> BuildMonthlyPeriods(DateOnly fiscalYearStart)
    {
        var periods = new List<AccountingSetupPeriodPreviewDto>(12);
        for (var index = 0; index < 12; index++)
        {
            var start = fiscalYearStart.AddMonths(index);
            var endExclusive = fiscalYearStart.AddMonths(index + 1);
            periods.Add(new AccountingSetupPeriodPreviewDto(
                start.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                start,
                endExclusive.AddDays(-1)));
        }

        return periods;
    }

    private static void AddPeriodConflicts(
        IReadOnlyList<AccountingSetupPeriodPreviewDto> expected,
        IReadOnlyList<FiscalPeriod> existing,
        List<AccountingConfigurationIssueDto> issues)
    {
        foreach (var period in existing)
        {
            if (expected.Any(item => MatchesPeriod(item, period)))
            {
                continue;
            }

            issues.Add(new AccountingConfigurationIssueDto(
                AccountingConfigurationReasonCodes.PeriodOverlap,
                $"The proposed fiscal year overlaps the existing period {period.Name}. Choose dates that do not overlap.",
                period.Id.ToString("D")));
        }
    }

    private async Task<List<FiscalPeriod>> LoadPeriodsInFiscalYearAsync(
        Guid companyId,
        DateOnly fiscalYearStart,
        CancellationToken cancellationToken)
    {
        var startUtc = ToUtc(fiscalYearStart);
        var endUtc = ToUtc(fiscalYearStart.AddYears(1));
        return await _dbContext.FiscalPeriods
            .AsNoTracking()
            .Where(period => period.CompanyId == companyId && period.StartUtc < endUtc && period.EndUtc > startUtc)
            .OrderBy(period => period.StartUtc)
            .ToListAsync(cancellationToken);
    }

    private static FiscalPeriod CreatePeriodEntity(Guid companyId, AccountingSetupPeriodPreviewDto period, DateTime nowUtc) =>
        new(
            Guid.NewGuid(),
            companyId,
            period.Name,
            ToUtc(period.StartDate),
            ToUtc(period.EndDate.AddDays(1)),
            createdUtc: nowUtc,
            updatedUtc: nowUtc);

    private static bool MatchesPeriod(AccountingSetupPeriodPreviewDto expected, FiscalPeriod actual) =>
        actual.StartUtc == ToUtc(expected.StartDate) && actual.EndUtc == ToUtc(expected.EndDate.AddDays(1));

    private static AccountingFiscalYearDto BuildFiscalYear(DateOnly startDate, IReadOnlyList<FiscalPeriod> periods)
    {
        var mapped = periods.OrderBy(period => period.StartUtc).Select(MapPeriod).ToArray();
        return new AccountingFiscalYearDto(
            startDate,
            startDate.AddYears(1).AddDays(-1),
            mapped.Count(period => !period.IsClosed && !period.IsReportingLocked),
            mapped.Count(period => period.IsClosed),
            mapped.Count(period => period.IsReportingLocked),
            mapped);
    }

    private static AccountingPeriodDto MapPeriod(FiscalPeriod period) =>
        new(
            period.Id,
            period.Name,
            DateOnly.FromDateTime(period.StartUtc),
            DateOnly.FromDateTime(period.EndUtc).AddDays(-1),
            period.IsClosed,
            period.IsReportingLocked,
            period.ClosedUtc,
            period.ReportingLockedUtc,
            period.LastCloseValidatedUtc,
            period.CreatedUtc,
            period.UpdatedUtc);

    private static DateOnly ResolveFiscalYearStart(DateOnly date, int startMonth, int startDay)
    {
        var day = Math.Min(startDay, DateTime.DaysInMonth(date.Year, startMonth));
        var boundary = new DateOnly(date.Year, startMonth, day);
        if (date < boundary)
        {
            var previousDay = Math.Min(startDay, DateTime.DaysInMonth(date.Year - 1, startMonth));
            return new DateOnly(date.Year - 1, startMonth, previousDay);
        }

        return boundary;
    }

    private static string ResolveReportingPlacement(IAccountingPolicyPack pack, string accountClass)
    {
        var mapping = pack.Definition.ReportingMappings.FirstOrDefault(item =>
            string.Equals(item.AccountClass, accountClass, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(FinanceAccountClassValues.NormalizeOptional(item.AccountClass), FinanceAccountClassValues.NormalizeOptional(accountClass), StringComparison.OrdinalIgnoreCase));
        return mapping is null ? "Not mapped" : $"{Humanize(mapping.Statement)} — {Humanize(mapping.SectionKey)}";
    }

    private static string DisplayAccountClass(string? value) =>
        FinanceAccountClassValues.NormalizeOptional(value) switch
        {
            FinanceAccountClassValues.Asset => "Asset",
            FinanceAccountClassValues.Liability => "Liability",
            FinanceAccountClassValues.Equity => "Equity",
            FinanceAccountClassValues.Income => "Income",
            FinanceAccountClassValues.Expense => "Expense",
            _ => "Not classified"
        };

    private static string DisplayNormalBalance(string? value) =>
        FinanceNormalBalanceValues.NormalizeOptional(value) switch
        {
            FinanceNormalBalanceValues.Debit => "Debit",
            FinanceNormalBalanceValues.Credit => "Credit",
            _ => "Not set"
        };

    private static string DisplayStatement(FinancialStatementType type) =>
        type switch
        {
            FinancialStatementType.BalanceSheet => "Balance sheet",
            FinancialStatementType.ProfitAndLoss => "Profit and loss",
            FinancialStatementType.CashFlow => "Cash flow",
            _ => "Financial statement"
        };

    private static string Humanize(string value) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.Replace('_', ' ').Replace('-', ' ').ToLowerInvariant());

    private static string NormalizeCurrency(string value)
    {
        var currency = string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToUpperInvariant();
        if (currency.Length != 3 || currency.Any(character => !char.IsAsciiLetter(character)))
        {
            throw new ArgumentException("Base currency must be a three-letter currency code.", nameof(value));
        }

        return currency;
    }

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength];
    }

    private static DateTime ToUtc(DateOnly value) => value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    private static void ValidateCompanyId(Guid companyId)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("CompanyId is required.", nameof(companyId));
        }
    }

    private static void ValidateActor(Guid actorUserId)
    {
        if (actorUserId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("A resolved company user is required for accounting administration.");
        }
    }

    private static AccountingConfigurationException MissingAccount() =>
        new(AccountingConfigurationReasonCodes.AccountNotFound, "The accounting account was not found.");

    private static AccountingConfigurationException SetupConflict(string message) =>
        new(AccountingConfigurationReasonCodes.SetupConflict, message, isConflict: true);

    private Task WriteAuditAsync(
        Guid companyId,
        Guid actorUserId,
        string action,
        string targetType,
        string targetId,
        string rationale,
        string? correlationId,
        DateTime occurredUtc,
        IReadOnlyDictionary<string, string?> metadata,
        CancellationToken cancellationToken) =>
        _auditEventWriter.WriteAsync(
            new AuditEventWriteRequest(
                companyId,
                AuditActorTypes.User,
                actorUserId,
                action,
                targetType,
                targetId,
                AuditEventOutcomes.Succeeded,
                rationale,
                DataSources: ["native_accounting"],
                Metadata: metadata,
                CorrelationId: correlationId,
                OccurredUtc: occurredUtc),
            cancellationToken);

    private sealed record AccountPresentationContext(
        HashSet<Guid> PostedAccountIds,
        IReadOnlyList<AccountingConfigurationAccountRole> Roles,
        IReadOnlyList<FinancialStatementMapping> Mappings,
        IReadOnlyDictionary<string, string> RoleNames,
        IReadOnlyList<AccountingAccountLifecycleHistory> Histories,
        IReadOnlyDictionary<Guid, string> ReplacementCodes,
        IReadOnlyDictionary<Guid, int> DependencyCounts);
}
