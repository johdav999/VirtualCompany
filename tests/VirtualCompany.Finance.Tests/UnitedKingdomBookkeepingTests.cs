using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Auditing;
using VirtualCompany.Infrastructure.Finance;

namespace VirtualCompany.Finance.Tests;

public sealed partial class AccountingAdministrationServiceTests
{
    private static CompleteAccountingSetupCommand UkSetup(AdministrationFixture fixture) => fixture.CreateSetupCommand() with
    {
        BaseCurrency = "GBP", PolicyPackKey = UnitedKingdomBookkeepingPolicyPack.PackKey,
        PolicyPackVersion = UnitedKingdomBookkeepingPolicyPack.Version,
        ChartTemplateKey = UnitedKingdomBookkeepingPolicyPack.ChartKey
    };

    [Fact]
    public async Task Uk_vat_setup_requires_legal_facts_and_installs_tax_roles()
    {
        await using var f = await AdministrationFixture.CreateAsync();
        var command = UkSetup(f) with { PolicyPackKey = UnitedKingdomDomesticVatPolicyPack.PackKey,
            PolicyPackVersion = UnitedKingdomDomesticVatPolicyPack.Version, ChartTemplateKey = UnitedKingdomDomesticVatPolicyPack.ChartKey };
        await Assert.ThrowsAsync<AccountingConfigurationException>(() => f.Service.CompleteSetupAsync(command, default));
        var values = new CompanyStatutoryProfileValues("Example Ltd", null, "GB123456789", "registered", "1 High Street", null,
            "SW1A1AA", "London", "GB", null, null, null, null, null, "GB", "GBP", "calendar_year", "accrual",
            new(2020, 1, 1), new(2020, 1, 1), null, true, "unverified", "user_entry", "evidence", NowUtc, null, null)
            { CompanyRegistrationNumber = "12345678" };
        f.Context.CompanyStatutoryProfiles.Add(new CompanyStatutoryProfile(Guid.NewGuid(), f.CompanyId, values, f.ActorId, NowUtc));
        await f.Context.SaveChangesAsync();
        await f.Service.CompleteSetupAsync(command, default);
        Assert.Equal(47, await f.Context.FinanceAccounts.CountAsync());
        Assert.Contains(await f.Context.AccountingConfigurationAccountRoles.ToListAsync(), x => x.RoleKey == UnitedKingdomDomesticVatPolicyPack.OutputRole);
    }

    [Fact]
    public async Task Uk_guided_upgrade_preserves_old_selection_and_adds_reviewed_vat_roles()
    {
        await using var f = await AdministrationFixture.CreateAsync();
        await f.Service.CompleteSetupAsync(UkSetup(f), default);
        var effective = DateOnly.FromDateTime(NowUtc.AddDays(1));
        var output = await f.Service.CreateAccountAsync(new(f.CompanyId, "2201", "Output VAT", "liability", "credit", effective, f.ActorId), default);
        var input = await f.Service.CreateAccountAsync(new(f.CompanyId, "1103", "Input VAT", "asset", "debit", effective, f.ActorId), default);
        var roles = new Dictionary<string, Guid> { [UnitedKingdomDomesticVatPolicyPack.OutputRole] = output.Id, [AccountingAccountRoleKeys.TaxInput] = input.Id };
        var configuration = new AccountingConfigurationService(f.Context,
            new AccountingPolicyPackResolver([new UnitedKingdomBookkeepingPolicyPack(), new UnitedKingdomDomesticVatPolicyPack()]),
            new AuditEventWriter(f.Context), new FixedTimeProvider(new DateTimeOffset(NowUtc)));
        var query = new PreviewAccountingPolicyPackSelectionQuery(f.CompanyId, UnitedKingdomDomesticVatPolicyPack.PackKey, "1.0.0", effective, roles);
        Assert.False((await configuration.PreviewPolicyPackSelectionAsync(query, default)).IsAllowed);
        var values = new CompanyStatutoryProfileValues("Example Ltd", null, "GB123456789", "registered", "1 High Street", null,
            "SW1A1AA", "London", "GB", null, null, null, null, null, "GB", "GBP", "calendar_year", "accrual",
            new(2020, 1, 1), new(2020, 1, 1), null, true, "unverified", "user_entry", "reviewed original", NowUtc, null, null)
            { CompanyRegistrationNumber = "12345678" };
        f.Context.CompanyStatutoryProfiles.Add(new CompanyStatutoryProfile(Guid.NewGuid(), f.CompanyId, values, f.ActorId, NowUtc));
        await f.Context.SaveChangesAsync();
        Assert.True((await configuration.PreviewPolicyPackSelectionAsync(query, default)).IsAllowed);
        var current = await f.Context.AccountingConfigurations.SingleAsync();
        var result = await configuration.ApplyPolicyPackSelectionAsync(new(f.CompanyId, query.PackKey, query.PackVersion, effective, current.Version, roles, f.ActorId), default);
        Assert.Equal(UnitedKingdomDomesticVatPolicyPack.PackKey, result.Configuration!.PolicyPackKey);
        var history = await f.Context.AccountingPolicyPackSelections.OrderBy(x => x.EffectiveFrom).ToListAsync();
        Assert.Equal(2, history.Count); Assert.Equal(effective.AddDays(-1), history[0].EffectiveTo);
        Assert.Equal(UnitedKingdomBookkeepingPolicyPack.PackKey, history[0].PackKey);
        Assert.Equal(47, await f.Context.FinanceAccounts.CountAsync());
        Assert.Equal(output.Id, (await f.Context.AccountingConfigurationAccountRoles.SingleAsync(x => x.RoleKey == UnitedKingdomDomesticVatPolicyPack.OutputRole)).FinanceAccountId);
    }

    [Fact]
    public async Task Uk_setup_persists_chart_roles_management_mappings_and_replays_without_duplicates()
    {
        await using var fixture = await AdministrationFixture.CreateAsync();
        var command = UkSetup(fixture);
        var options = await fixture.Service.GetPolicyPacksAsync(CancellationToken.None);
        Assert.Contains(options, p => p.PackKey == command.PolicyPackKey && p.CountryOrRegion == "GB");
        var preview = await fixture.Service.PreviewSetupAsync(new(command.CompanyId, command.BaseCurrency,
            command.FiscalYearStart, command.PolicyPackKey, command.PolicyPackVersion, command.ChartTemplateKey), CancellationToken.None);
        Assert.True(preview.IsValid);
        Assert.Empty(preview.TaxRules);
        Assert.Contains(preview.Accounts, a => a.Code == "0010" && a.ReportingPlacement == "non current asset");

        var result = await fixture.Service.CompleteSetupAsync(command, CancellationToken.None);
        var replay = await fixture.Service.CompleteSetupAsync(command, CancellationToken.None);
        Assert.True(result.SetupStatus.IsReady);
        Assert.False(result.SetupStatus.IsCountrySpecificComplianceConfigured);
        Assert.True(replay.WasAlreadyApplied);
        Assert.Empty(await fixture.Context.CompanyStatutoryProfiles.ToListAsync());
        Assert.Equal(45, await fixture.Context.FinanceAccounts.CountAsync());
        Assert.Equal(45, await fixture.Context.FinancialStatementMappings.CountAsync());
        Assert.Equal(12, await fixture.Context.FiscalPeriods.CountAsync());
        Assert.All(await fixture.Context.FinanceAccounts.ToListAsync(), a => Assert.Equal("GBP", a.Currency));
        var resolver = new AccountingAccountRoleResolver(fixture.Context);
        Assert.Equal("1200", (await resolver.ResolveRequiredAsync(fixture.CompanyId, "bank", CancellationToken.None)).AccountCode);
        Assert.Equal("1100", (await resolver.ResolveRequiredAsync(fixture.CompanyId, "accounts_receivable", CancellationToken.None)).AccountCode);
        Assert.Null(await resolver.ResolveOptionalAsync(Guid.NewGuid(), "bank", CancellationToken.None));
        var mappings = await fixture.Context.FinancialStatementMappings.Include(m => m.FinanceAccount)
            .ToDictionaryAsync(m => m.FinanceAccount.Code);
        Assert.Equal(FinancialStatementLineClassification.NonCurrentAsset, mappings["0010"].LineClassification);
        Assert.Equal(FinancialStatementLineClassification.NonCurrentAsset, mappings["0011"].LineClassification);
        Assert.Equal(FinancialStatementLineClassification.NonCurrentLiability, mappings["2500"].LineClassification);
        Assert.Equal(FinancialStatementReportSection.ProfitAndLossCostOfSales, mappings["5000"].ReportSection);
        Assert.Equal(FinancialStatementLineClassification.DepreciationAndAmortization, mappings["7800"].LineClassification);
        Assert.Equal(FinancialStatementReportSection.ProfitAndLossOtherIncomeExpense, mappings["4900"].ReportSection);
        Assert.Equal(FinancialStatementReportSection.ProfitAndLossTaxes, mappings["9000"].ReportSection);
        Assert.Contains(await fixture.Context.AuditEvents.ToListAsync(), a => a.Action == "accounting.setup.completed");
    }

    [Fact]
    public async Task Uk_setup_blocks_other_currencies_without_partial_writes_and_direct_configuration_cannot_bypass_it()
    {
        await using var fixture = await AdministrationFixture.CreateAsync();
        var command = UkSetup(fixture) with { BaseCurrency = "SEK" };
        var preview = await fixture.Service.PreviewSetupAsync(new(command.CompanyId, command.BaseCurrency,
            command.FiscalYearStart, command.PolicyPackKey, command.PolicyPackVersion, command.ChartTemplateKey), CancellationToken.None);
        Assert.False(preview.IsValid);
        Assert.Contains(preview.Issues, i => i.ReasonCode == "unsupported_uk_accounting_currency");
        await Assert.ThrowsAsync<AccountingConfigurationException>(() => fixture.Service.CompleteSetupAsync(command, CancellationToken.None));
        var service = UkConfigurationService(fixture);
        await Assert.ThrowsAsync<AccountingConfigurationException>(() => service.CreateInitialAsync(new(
            fixture.CompanyId, "USD", 1, 1, command.PolicyPackKey, command.PolicyPackVersion, InitialFiscalYearStart,
            2, AccountingRoundingModeValues.MidpointToEven, new Dictionary<string, Guid>(), fixture.ActorId), CancellationToken.None));
        Assert.Empty(await fixture.Context.AccountingConfigurations.ToListAsync());
        Assert.Empty(await fixture.Context.FinanceAccounts.ToListAsync());
        Assert.Empty(await fixture.Context.FiscalPeriods.ToListAsync());
        Assert.Empty(await fixture.Context.AuditEvents.ToListAsync());
    }

    [Fact]
    public async Task Uk_custom_nominal_codes_and_import_collisions_preserve_account_identity_and_scope()
    {
        await using var fixture = await AdministrationFixture.CreateAsync();
        fixture.Context.FinanceAccounts.Add(ImportedAccount(fixture.CompanyId, "0010", "Imported income", "revenue"));
        await fixture.Context.SaveChangesAsync();
        await fixture.Service.CompleteSetupAsync(UkSetup(fixture), CancellationToken.None);
        Assert.Equal("revenue", (await fixture.Context.FinanceAccounts.SingleAsync(a => a.Code == "0010")).AccountType);
        var fixedAsset = await fixture.Context.FinanceAccounts.SingleAsync(a => a.Code == "VC-0010");
        Assert.Equal(FinancialStatementLineClassification.NonCurrentAsset,
            (await fixture.Context.FinancialStatementMappings.SingleAsync(m => m.FinanceAccountId == fixedAsset.Id)).LineClassification);
        var custom = await fixture.Service.CreateAccountAsync(new(fixture.CompanyId, "OPS-SOFTWARE", "Hosting costs",
            "expense", "debit", InitialFiscalYearStart, fixture.ActorId), CancellationToken.None);
        Assert.Equal("OPS-SOFTWARE", custom.Code);
        var outsider = Guid.NewGuid();
        Assert.Empty(await fixture.Service.GetAccountsAsync(new(outsider), CancellationToken.None));
        await Assert.ThrowsAsync<AccountingConfigurationException>(() => fixture.Service.RenameAccountAsync(
            new(outsider, custom.Id, "Wrong company", custom.UpdatedUtc, fixture.ActorId), CancellationToken.None));
        Assert.Equal("Hosting costs", (await fixture.Context.FinanceAccounts.SingleAsync(a => a.Id == custom.Id)).Name);
    }

    [Fact]
    public async Task Uk_capabilities_expose_bookkeeping_but_block_tax_filing_and_statutory_reports()
    {
        await using var fixture = await AdministrationFixture.CreateAsync();
        await fixture.Service.CompleteSetupAsync(UkSetup(fixture), CancellationToken.None);
        var service = UkConfigurationService(fixture);
        foreach (var capability in new[] { "double_entry_bookkeeping", "generic_financial_statements", "bank_reconciliation" })
            Assert.True((await service.GetCapabilityAsync(new(fixture.CompanyId, capability), CancellationToken.None)).IsAvailable);
        foreach (var capability in new[] { "country_specific_tax", "country_specific_reporting", "statutory_export", "hmrc_mtd_vat", "native_statutory_invoice_issuance" })
            Assert.False((await service.GetCapabilityAsync(new(fixture.CompanyId, capability), CancellationToken.None)).IsAvailable);
    }

    private static AccountingConfigurationService UkConfigurationService(AdministrationFixture fixture) =>
        new(fixture.Context, new AccountingPolicyPackResolver([new CountryNeutralAccountingPolicyPack(), new UnitedKingdomBookkeepingPolicyPack()]),
            new AuditEventWriter(fixture.Context), new FixedTimeProvider(new DateTimeOffset(NowUtc)));

    [Fact]
    public async Task Uk_ledger_posts_balanced_gbp_entries_with_retained_pack_identity_and_idempotent_replay()
    {
        await using var fixture = await AdministrationFixture.CreateAsync();
        await fixture.Service.CompleteSetupAsync(UkSetup(fixture), CancellationToken.None);
        fixture.Context.Users.Add(new User(fixture.ActorId, "uk-owner@example.com", "UK owner", "test", fixture.ActorId.ToString("N")));
        fixture.Context.CompanyMemberships.Add(new CompanyMembership(Guid.NewGuid(), fixture.CompanyId, fixture.ActorId,
            CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        await fixture.Context.SaveChangesAsync();
        var period = await fixture.Context.FiscalPeriods.SingleAsync(p => p.StartUtc.Month == 8);
        var expense = await fixture.Context.FinanceAccounts.SingleAsync(a => a.Code == "7500");
        var creditor = await fixture.Context.FinanceAccounts.SingleAsync(a => a.Code == "2102");
        var posting = new AccountingPostingService(fixture.Context, new AccountingJournalReadService(fixture.Context),
            new AuditEventWriter(fixture.Context), new FixedTimeProvider(new DateTimeOffset(NowUtc)),
            dimensionPolicy: new AccountingDimensionPostingPolicy(fixture.Context));
        var date = DateOnly.FromDateTime(NowUtc);
        var entry = new ProposedAccountingEntry(fixture.CompanyId, period.Id, "G", date, date,
            LedgerPostingTypeValues.SourceDocument, "Externally determined hosting expense", "test_source", "uk-expense-1", "1", "uk-expense-1:1",
            [new(expense.Id, 100m, 0m, "GBP"), new(creditor.Id, 0m, 100m, "GBP")], fixture.ActorId,
            PolicyFacts: new Dictionary<string, string> { ["taxTreatment"] = "none" });
        var result = await posting.PostAsync(new(entry), CancellationToken.None);
        var replay = await posting.PostAsync(new(entry), CancellationToken.None);
        Assert.True(replay.IsIdempotentReplay);
        Assert.Equal(result.Journal.Id, replay.Journal.Id);
        var stored = await fixture.Context.LedgerEntries.Include(e => e.Lines).SingleAsync();
        Assert.Equal(UnitedKingdomBookkeepingPolicyPack.PackKey, stored.PolicyPackKey);
        Assert.Equal(UnitedKingdomBookkeepingPolicyPack.Version, stored.PolicyPackVersion);
        Assert.Equal(100m, stored.Lines.Sum(l => l.DebitAmount));
        Assert.Equal(100m, stored.Lines.Sum(l => l.CreditAmount));
        Assert.All(stored.Lines, l => Assert.Equal("GBP", l.Currency));
    }
}

public sealed class UnitedKingdomBookkeepingPolicyTests
{
    [Theory]
    [InlineData("uk_standard_20")]
    [InlineData("generic-exempt")]
    [InlineData("uk_zero_rate")]
    public void Uk_tax_requests_are_blocked_without_guessing_zero_vat(string rule)
    {
        var pack = new UnitedKingdomBookkeepingPolicyPack();
        var policy = new AccountingTaxDecisionPolicy();
        Assert.Empty(policy.Validate(pack));
        var result = policy.Decide(pack, new(rule, new DateOnly(2026, 11, 5), AccountingTaxDirectionValues.Sales,
            "customer_invoice", "standard_goods_or_services", 100m, 2, AccountingRoundingModeValues.MidpointToEven,
            "registered", "GB", CompanyCountryCode: "GB", AccountingCurrency: "GBP", DocumentCurrency: "GBP"));
        Assert.False(result.IsAllowed);
        Assert.Equal(AccountingTaxDecisionReasonCodes.RuleUnavailable, result.ReasonCode);
        Assert.Contains("No zero-rate or exemption", result.Explanation);
    }

    [Fact]
    public void New_optional_mapping_metadata_does_not_change_existing_pack_serialization()
    {
        Assert.DoesNotContain("ReportingClassification", JsonSerializer.Serialize(new SwedishCandidateAccountingPolicyPack().Definition));
        Assert.DoesNotContain("ReportingClassification", JsonSerializer.Serialize(new CountryNeutralAccountingPolicyPack().Definition));
        var pack = new UnitedKingdomBookkeepingPolicyPack();
        Assert.Equal(pack.DefinitionHash, new UnitedKingdomBookkeepingPolicyPack().DefinitionHash);
        Assert.Contains("ReportingClassification", JsonSerializer.Serialize(pack.Definition));
    }
}
