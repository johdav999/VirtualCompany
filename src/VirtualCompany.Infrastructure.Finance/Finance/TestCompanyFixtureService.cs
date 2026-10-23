using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class TestCompanyFixtureService(VirtualCompanyDbContext db, ICompanyStatutoryProfileService statutory, ITestCompanyExecutionBoundary execution, ITestCompanyTemplateRegistry templates) : ITestCompanyFixtureService
{
    public async Task<IReadOnlyList<string>> GetSetupRequirementsAsync(Guid companyId, CancellationToken ct)
    {
        var requirements = new List<string>();
        var config = await db.AccountingConfigurations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        if (config?.SetupState != AccountingSetupStateValues.Ready)
            requirements.Add("Accounting setup remains incomplete until reviewed through ordinary Finance setup.");
        var status = await statutory.GetAsync(new(companyId), ct);
        if (status.Profile?.SwedishOrganisationNumber is null)
            requirements.Add("Fictional identity has no real organisation or VAT registration; statutory invoice readiness is not asserted.");
        requirements.AddRange(status.NextActions);
        return requirements.Distinct().ToArray();
    }

    public async Task ValidateBaselineAsync(Guid companyId, CancellationToken ct)
    {
        if (await db.FinanceAccounts.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.AccountingConfigurations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.FinanceBalances.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.FinanceTransactions.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.FinanceInvoices.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.FinanceBills.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.FinancePolicyConfigurations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.FiscalPeriods.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.StatutoryDocumentSeries.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.CompanyStatutoryProfiles.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct))
            throw new TestCompanyException(TestCompanyPopulationReasonCodes.Baseline,
                "This company already has a financial baseline. Create a fresh test company; population never resets or replaces financial setup.");
    }

    public async Task ValidateAdditionalAsync(Guid companyId, PopulateTestCompanyRequest p, string currency, CancellationToken ct)
    {
        var definition = templates.Resolve(p.TemplateVersion);
        var generation = TestCompanyExecutionContext.Current?.CompanyId == companyId ? TestCompanyExecutionContext.Current.Generation : 0;
        var accounts = await db.FinanceAccounts.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId).ToListAsync(ct);
        foreach (var code in new[] { "1000", "1100", "2000", "3000", "4000", "5000" })
        {
            var id = definition.Id(companyId, generation, "account:" + code);
            var account = accounts.SingleOrDefault(x => x.Id == id);
            var opening = code == "1000" ? definition.OpeningCash : code == "3000" ? -definition.OpeningCash : 0m;
            if (account is null || account.Code != code || account.Currency != currency || account.OpeningBalance != opening)
                throw new TestCompanyException(TestCompanyPopulationReasonCodes.Baseline,
                    "The fixture chart or opening balances have changed. Additional history cannot be safely added to this baseline; preserve this company and create a fresh test company.");
        }
        var config = await db.AccountingConfigurations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        if (config is null || config.BaseCurrency != currency || config.Authority != AccountingAuthorityValues.InternalLedger)
            throw new TestCompanyException(TestCompanyPopulationReasonCodes.Baseline, "Additional fixtures require the baseline currency and internal accounting authority.");
        var start = p.StartDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = p.EndDate.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc);
        if (await db.FiscalPeriods.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId &&
            x.StartUtc <= end && x.EndUtc >= start && (x.IsClosed || x.IsReportingLocked), ct))
            throw new TestCompanyException(TestCompanyPopulationReasonCodes.Baseline, "Additional fixture dates overlap a closed or reporting-locked accounting period. Choose an open later period.");
    }

    public async Task<IReadOnlyList<TestCompanyRunRecordDto>> ApplyAsync(Guid companyId, Guid actorId,
        PopulateTestCompanyRequest p, string currency, string stepKey, CancellationToken ct)
    {
        return await execution.ExecuteAsync(new(companyId, TestCompanyExecutionContext.Current?.CompanyId == companyId ? TestCompanyExecutionContext.Current.Generation : 0, actorId, "fixture:" + p.IdempotencyKey + ":" + stepKey), "generation", ct => ApplyAsyncCoreAsync(companyId, actorId, p, currency, stepKey, ct), ct);
    }

    private async Task<IReadOnlyList<TestCompanyRunRecordDto>> ApplyAsyncCoreAsync(Guid companyId, Guid actorId,
        PopulateTestCompanyRequest p, string currency, string stepKey, CancellationToken ct)
    {
        db.RetainTestCompanyFixtureExecution(new(companyId, TestCompanyExecutionContext.Current?.Generation ?? 0, actorId, "fixture:" + p.IdempotencyKey + ":" + stepKey));
        var records = new List<TestCompanyRunRecordDto>();
        p = templates.Normalize(p);
        var definition = templates.Resolve(p.TemplateVersion);
        var counts = definition.Counts(p.Size);
        Guid Id(string key) => definition.Id(companyId, TestCompanyExecutionContext.Current?.Generation ?? 0, key);
        DateTime Utc(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        void Add(object entity, string type, Guid id, string purpose = "historical_fixture")
        {
            db.Add(entity);
            records.Add(new(type, id, purpose));
        }
        if (stepKey == "finance_setup")
        {
            await ValidateBaselineAsync(companyId, ct);
            var config = new AccountingConfiguration(Id("accounting"), companyId, currency, 1, 1,
                AccountingPolicyPackDefaults.CountryNeutralPackKey, AccountingPolicyPackDefaults.CountryNeutralVersion,
                p.StartDate, 2, AccountingRoundingModeValues.MidpointToEven, actorId, Utc(p.StartDate));
            Add(config, "accounting_configuration", config.Id, "fixture_setup");
            var policy = new FinancePolicyConfiguration(Id("finance-policy"), companyId, currency, 10000m, 6000m, true, -15000m, 20000m, 90, 30);
            Add(policy, "finance_policy_configuration", policy.Id, "fixture_setup");
            var chart = new[]
            {
                ("1000", "Cash", "asset", "debit", "cash", definition.OpeningCash),
                ("1100", "Receivables", "asset", "debit", "accounts_receivable", 0m),
                ("2000", "Payables", "liability", "credit", "accounts_payable", 0m),
                ("3000", "Equity", "equity", "credit", "equity", -definition.OpeningCash),
                ("4000", definition.RevenueName, "revenue", "credit", "revenue", 0m),
                ("5000", "Operating expenses", "expense", "debit", "operating_expense", 0m)
            };
            foreach (var (code, name, type, normal, role, opening) in chart)
            {
                var account = new FinanceAccount(Id("account:" + code), companyId, code, name, type, currency, opening,
                    Utc(p.StartDate), accountClass: type, normalBalance: normal, effectiveFrom: p.StartDate, isPostingEnabled: true);
                Add(account, "finance_account", account.Id, "opening_baseline");
                Add(new AccountingConfigurationAccountRole(Id("role:" + role), companyId, config.Id, role, account.Id, Utc(p.StartDate)),
                    "accounting_role", Id("role:" + role), "fixture_setup");
                Add(new FinanceBalance(Id("opening:" + code), companyId, account.Id, Utc(p.StartDate).AddTicks(-1), opening, currency),
                    "finance_balance", Id("opening:" + code), "opening_baseline");
            }
            for (var year = p.StartDate.Year; year <= p.EndDate.AddDays(definition.PaymentDays).Year; year++)
                AddYear(year);
            var company = await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == companyId, ct);
            var values = new CompanyStatutoryProfileValues(company.Name + " (fictional test company)", null, null,
                StatutoryVatRegistrationStatusValues.NotRegistered, "1 Fictional Lane", null, "00000", "Test City", "SE",
                null, null, null, null, null, "SE", currency, StatutoryFiscalYearBasisValues.CalendarYear,
                StatutoryBookkeepingMethodValues.Accrual, null, null, null, false, StatutoryVerificationStatusValues.Unverified,
                StatutoryProfileSourceKindValues.UserEntry, p.TemplateVersion + " fixture; no real registration", Utc(p.StartDate), null, null);
            Add(new CompanyStatutoryProfile(Id("statutory"), companyId, values, actorId, Utc(p.StartDate)),
                "company_statutory_profile", Id("statutory"), "unverified_test_identity");
        }
        else if (stepKey == "master_data")
        {
            foreach (var kind in new[] { "customer", "supplier" })
                for (var i = 0; i < (kind == "customer" ? counts.Customers : counts.Suppliers); i++)
                {
                    var key = $"{kind}:{i}"; var name = $"{(kind == "customer" ? definition.CustomerPrefix : definition.SupplierPrefix)} {i + 1:00}"; var email = $"{kind}{i + 1}@example.invalid";
                    Add(new FinanceCounterparty(Id(key), companyId, name, kind, email, "Net" + definition.PaymentDays, createdUtc: Utc(p.StartDate)),
                        "finance_counterparty", Id(key), "fixture_master_data");
                    if (kind == "customer")
                    {
                        var values = new CustomerBillingProfileValues(name, name, CustomerBillingPartyKinds.Organization,
                            null, null, CustomerBillingValidationStates.FormatValid, "1 Fictional Lane", null, "00000", "Test City", null, "SE",
                            null, null, null, null, null, null, "en", currency, CustomerBillingPaymentTermKinds.FixedDays, definition.PaymentDays,
                            "bank_transfer", CustomerBillingDeliveryChannels.Email, email, null, null, null, 0,
                            CustomerBillingCreditStatuses.Active, "1100", null, p.StartDate, null, CustomerBillingSourceKinds.Migration,
                            p.TemplateVersion + " historical fixture", null, null, null);
                        var profile = new CustomerBillingProfile(Id("billing:" + i), companyId, Id(key), values, actorId, Utc(p.StartDate));
                        Add(profile, "customer_billing_profile", profile.Id, "unverified_test_identity");
                        var snapshot = System.Text.Json.JsonSerializer.Serialize(CustomerBillingProfileService.ToInput(values), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
                        var versionId = Id("billing-version:" + i);
                        Add(new CustomerBillingProfileVersion(versionId, companyId, profile.Id, profile.CounterpartyId, 1,
                            profile.SourceKind, profile.SourceReference, "initial_fixture_profile", snapshot,
                            TestCompanyPopulationTemplateV1.Hash(snapshot), actorId, Utc(p.StartDate)), "customer_billing_profile_version", versionId, "unverified_test_identity");
                    }
                }
        }
        else if (stepKey == "history")
        {
            await ValidateAdditionalAsync(companyId, p, currency, ct);
            // Additional history uses the same chart and master data and adds no opening balances.
            for (var year = p.StartDate.Year; year <= p.EndDate.AddDays(definition.PaymentDays).Year; year++)
            {
                var periodId = Id("period:" + year);
                if (!await db.FiscalPeriods.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id == periodId, ct)) AddYear(year);
            }
            var dataset = TestCompanyPopulationTemplateV1.DatasetKey(p);
            decimal movement = 0;
            for (var i = 0; i < counts.History; i++)
            {
                var date = p.StartDate.AddDays(i * (p.EndDate.DayNumber - p.StartDate.DayNumber) / Math.Max(1, counts.History - 1));
                var amount = definition.Price(p.Seed, "product:" + i % counts.Products);
                var invoiceId = Id(dataset + ":invoice:" + i); var billId = Id(dataset + ":bill:" + i);
                var number = TestCompanyPopulationTemplateV1.Hash(dataset)[..12] + $"-{i + 1:000}";
                Add(new FinanceInvoice(invoiceId, companyId, Id("customer:" + i % counts.Customers), "FIX-I-" + number,
                    Utc(date), Utc(date.AddDays(definition.PaymentDays)), amount, currency, "paid", paidAmount: amount,
                    postingStatus: FinanceDocumentPostingStatuses.Booked), "finance_invoice", invoiceId, TestCompanyHistoricalInvoicePolicy.CompletedPurpose);
                Add(new FinanceBill(billId, companyId, Id("supplier:" + i % counts.Suppliers), "FIX-B-" + number,
                    Utc(date), Utc(date.AddDays(definition.PaymentDays)), amount / 2m, currency, "draft", postingStatus: FinanceDocumentPostingStatuses.Draft), "finance_bill", billId);
                var cash = i % 2 == 0 ? amount : -amount / 2m; movement += cash;
                var transactionId = Id(dataset + ":cash:" + i);
                Add(new FinanceTransaction(transactionId, companyId, Id("account:1000"),
                    Id((cash > 0 ? "customer:" : "supplier:") + i % (cash > 0 ? counts.Customers : counts.Suppliers)), null, null,
                    Utc(date).AddHours(12), cash > 0 ? definition.RevenueCategory : "office_supplies", cash, currency,
                    "Historical fixture cash activity (independent sample transactions)", "FIX-T-" + number), "finance_transaction", transactionId);
            }
            var cashAccountId = Id("account:1000");
            var closingUtc = Utc(p.EndDate).AddDays(1).AddTicks(-1);
            var earlier = await db.FinanceTransactions.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.AccountId == cashAccountId && x.TransactionUtc <= closingUtc).Select(x => x.Amount).ToListAsync(ct);
            var balanceId = Id(dataset + ":closing");
            Add(new FinanceBalance(balanceId, companyId, Id("account:1000"), closingUtc,
                definition.OpeningCash + earlier.Sum() + movement, currency), "finance_balance", balanceId);
            var company = await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == companyId, ct);
            FinanceSeedingMetadata.MarkSeeded(company, p.TemplateVersion, p.Seed);
        }
        else throw new InvalidOperationException("Unknown fixture step.");
        return records;

        void AddYear(int year)
        {
            var from = new DateOnly(year, 1, 1); var to = new DateOnly(year, 12, 31);
            Add(new FiscalPeriod(Id("period:" + year), companyId, "Fixture " + year, Utc(from), Utc(to).AddDays(1).AddTicks(-1)),
                "fiscal_period", Id("period:" + year), "fixture_setup");
            var seriesId = Id("invoice-series:" + year);
            Add(new StatutoryDocumentSeries(seriesId, companyId, "TEST-" + year, "customer_invoice", from, to, "TEST-" + year + "-", 6, 1, actorId, Utc(p.StartDate)),
                "statutory_document_series", seriesId, "fixture_setup");
        }
    }
}
