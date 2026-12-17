using System.Security.Claims;
using System.Diagnostics.Metrics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Auditing;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Finance.Tests;

public sealed class FinanceReportProviderTests
{
    private static readonly Guid Company = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Period = Guid.NewGuid();
    private static ReportParameters Parameters => new(new Dictionary<string, string> { ["fiscalPeriodId"] = Period.ToString() });

    [Fact]
    public async Task Profit_and_loss_preserves_authoritative_totals_and_native_evidence()
    {
        var source = Statement();
        var result = await Provider(source).GenerateAsync(Company, Actor, "finance.profit_loss", Parameters, default);
        var net = result.Sections.Single(x => x.Key == "statement").Rows.Single(x => x.Key == "net");
        Assert.Equal(560000m, net.Cells["amount"].Number);
        Assert.Equal("SEK", net.Cells["amount"].Currency);
        Assert.Equal(Period.ToString(), result.NativePayload!.Value.GetProperty("PeriodId").GetString());
        Assert.Equal(source.LayoutVersion, result.CalculationVersion);
        Assert.NotEmpty(result.Sources);
        Assert.Contains(result.Charts!, chart => chart.Kind == "waterfall" && chart.Series.Single().Points.Last().Value == net.Cells["amount"].Number);
    }

    [Fact]
    public async Task Swedish_profit_report_preserves_source_figures_and_renders_swedish_captions()
    {
        var original = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("sv-SE");
            var source = Statement();
            var result = await Provider(source).GenerateAsync(Company, Actor, "finance.profit_loss", Parameters, default);
            Assert.Equal("Resultaträkning", result.Title);
            var statement = Assert.Single(result.Sections, section => section.Key == "statement");
            Assert.Contains(statement.Columns, column => column.Key == "amount" && column.Label == "Belopp");
            var net = Assert.Single(statement.Rows, row => row.Key == "net");
            Assert.Equal(560000m, net.Cells["amount"].Number);
            Assert.Equal("SEK", net.Cells["amount"].Currency);

            // The period name and row evidence remain exactly as retained, even for
            // company-supplied names that happen to match a resource value.
            var retained = result with { Title = "Profit and loss",
                Sections = [statement with { Title = "Amount", Columns = [new("amount", "Amount", "money")] }] };
            var provider = Provider(source);
            var swedish = provider.LocalizeForExport(retained);
            Assert.Equal("Resultaträkning", swedish.Title);
            Assert.Equal("Amount", swedish.Sections[0].Title);
            Assert.Equal("Belopp", swedish.Sections[0].Columns[0].Label);
            Assert.Same(retained.Sections[0].Rows, swedish.Sections[0].Rows);
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("en-GB");
            var english = provider.LocalizeForExport(swedish);
            Assert.Equal("Amount", english.Sections[0].Columns[0].Label);
            Assert.Equal("Profit and loss", english.Title);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = original;
        }
    }

    [Fact]
    public async Task Cost_report_reverses_signed_expenses_and_preserves_comparison_availability()
    {
        var result = await Provider(Statement()).GenerateAsync(Company, Actor, "finance.cost_analysis", Parameters, default);
        var staff = result.Sections.Single(x => x.Key == "costs").Rows.Single(x => x.Key == "staff");
        Assert.Equal(1320000m, staff.Cells["amount"].Number);
        Assert.Null(staff.Cells["comparison"].Number);
        Assert.Null(staff.Cells["difference"].Number);
    }

    [Fact]
    public async Task Profitability_uses_statement_totals_and_explains_the_denominator()
    {
        var result = await Provider(Statement()).GenerateAsync(Company, Actor, "finance.profitability", Parameters, default);
        var metrics = result.Sections.Single().Rows;
        Assert.Equal(3120000m, metrics.Single(x => x.Key == "gross_profit").Cells["value"].Number);
        Assert.Equal(63.4146m, metrics.Single(x => x.Key == "gross_margin").Cells["value"].Number);
        Assert.Contains("positive operating income", metrics.Single(x => x.Key == "net_margin").Cells["formula"].Text);
    }

    [Fact]
    public async Task Zero_denominator_returns_unavailable_margin()
    {
        var source = Statement();
        source = source with { Rows = source.Rows.Select(x => x.Key == "revenue" ? x with { Amount = 0 } : x).ToArray() };
        var result = await Provider(source).GenerateAsync(Company, Actor, "finance.profitability", Parameters, default);
        Assert.Null(result.Sections.Single().Rows.Single(x => x.Key == "net_margin").Cells["value"].Number);
    }

    [Fact]
    public async Task Unclassified_statement_accounts_block_publication()
    {
        var source = Statement();
        source = source with { Rows = source.Rows.Append(new("unclassified", "", "Unclassified", "detail", 2m, null, null, [])).ToArray() };
        var result = await Provider(source).GenerateAsync(Company, Actor, "finance.profit_loss", Parameters, default);
        Assert.Contains(result.Blockers, x => x.Code == "statement_unclassified");
    }

    [Fact]
    public async Task Another_company_and_mismatched_actor_are_rejected_before_reading()
    {
        var provider = Provider(Statement());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => provider.GenerateAsync(Guid.NewGuid(), Actor, "finance.profit_loss", Parameters, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => provider.GenerateAsync(Company, Guid.NewGuid(), "finance.profit_loss", Parameters, default));
    }

    [Fact]
    public async Task Unsupported_filters_are_rejected_instead_of_ignored()
    {
        var values = new Dictionary<string, string>(Parameters.Values) { ["currency"] = "USD" };
        var error = await Assert.ThrowsAsync<ReportingException>(() => Provider(Statement()).GenerateAsync(Company, Actor, "finance.profit_loss", new(values), default));
        Assert.Equal("report_parameters_invalid", error.Code);
    }

    [Fact]
    public async Task Current_day_schedule_resolves_the_requested_local_date()
    {
        var provider = Provider(Statement());
        var filters = await provider.ResolveScheduledParametersAsync(Company, Actor, "finance.liquidity_forecast", new(new Dictionary<string, string>()), "current_day", new(2026, 11, 12), default);
        Assert.Equal("2026-11-12", filters.Values["asOfDate"]);
        await Assert.ThrowsAsync<ReportingException>(() => provider.ResolveScheduledParametersAsync(Company, Actor, "finance.profit_loss", Parameters, "current_day", new(2026, 11, 12), default));
    }

    [Fact]
    public async Task Real_posted_journal_suite_matches_provider_values_and_keeps_company_scope()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var companyContext = new CompanyContext();
        companyContext.SetCompanyId(null);
        await using var database = new VirtualCompanyDbContext(new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlite(connection).Options, companyContext);
        await database.Database.EnsureCreatedAsync();
        var now = new DateTime(2026, 1, 12, 0, 0, 0, DateTimeKind.Utc);
        void Seed(Guid company, Guid period, decimal amount)
        {
            database.Companies.Add(new Company(company, "Report test company"));
            database.FiscalPeriods.Add(new FiscalPeriod(period, company, "January", new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)));
            var bank = new FinanceAccount(Guid.NewGuid(), company, "1930", "Bank", "asset", "SEK", 0, now);
            var sales = new FinanceAccount(Guid.NewGuid(), company, "3001", "Sales", "revenue", "SEK", 0, now);
            database.FinanceAccounts.AddRange(bank, sales);
            var journal = new LedgerEntry(Guid.NewGuid(), company, period, "A1", now, LedgerEntryStatuses.Posted, "Report source", postingDate: new(2026, 1, 12));
            database.LedgerEntries.Add(journal);
            database.LedgerEntryLines.AddRange(new LedgerEntryLine(Guid.NewGuid(), company, journal.Id, bank.Id, amount, 0, "SEK"),
                new LedgerEntryLine(Guid.NewGuid(), company, journal.Id, sales.Id, 0, amount, "SEK"));
        }
        Seed(Company, Period, 125.55m);
        Seed(Guid.NewGuid(), Guid.NewGuid(), 999999m);
        await database.SaveChangesAsync();
        companyContext.SetCompanyId(Company);
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var telemetry = new FinancialReportSuiteTelemetry(services.GetRequiredService<IMeterFactory>(), NullLogger<FinancialReportSuiteTelemetry>.Instance);
        var suite = new FinancialReportSuiteService(database, new Membership(), new CurrentUser(), new AuditEventWriter(database), telemetry, TimeProvider.System);
        var direct = await suite.GetAsync(new(Company, Period, FinancialReportKinds.JournalRegister, PageSize: 1000), default);
        var provider = new FinanceReportProvider(database, new CurrentUser(), new Membership(), null!, null!, null!, suite, null!, null!, null!, TimeProvider.System);
        var result = await provider.GenerateAsync(Company, Actor, "finance.journal_register", Parameters, default);
        var rows = result.Sections.Single(x => x.Key == "lines").Rows;
        Assert.NotEmpty(direct.Lines);
        Assert.Equal(direct.Lines.Count, rows.Count);
        foreach (var line in direct.Lines)
            Assert.Equal(line.Amount, rows.Single(x => x.Key == line.LineKey).Cells["amount"].Number);
        Assert.Equal(direct.Checksum, result.NativePayload!.Value.GetProperty("Checksum").GetString());
        Assert.Equal(125.55m, direct.ControlTotals.TotalDebit);
        Assert.Equal(125.55m, direct.ControlTotals.TotalCredit);
        Assert.Single(result.Sources);
    }

    [Fact]
    public async Task Empty_statement_evidence_does_not_create_zero_profitability_claims()
    {
        var source = Statement() with { Rows = Statement().Rows.Select(x => x with { Accounts = [] }).ToArray() };
        var result = await Provider(source).GenerateAsync(Company, Actor, "finance.profitability", Parameters, default);
        Assert.Contains(result.Blockers, x => x.Code == "profitability_evidence_missing");
        Assert.All(result.Sections.Single().Rows, x => Assert.Null(x.Cells["value"].Number));
    }

    [Fact]
    public async Task Unclassified_balance_evidence_blocks_derived_financial_kpis()
    {
        var source = Statement();
        var balance = source with { Rows = source.Rows.Append(new("unclassified", "", "Unclassified", "detail", 50m, null, null, [])).ToArray() };
        var result = await Provider(source, balance).GenerateAsync(Company, Actor, "finance.kpis", Parameters, default);
        Assert.Contains(result.Blockers, x => x.Code == "balance_sheet_unclassified");
    }

    [Fact]
    public async Task Comparative_profitability_preserves_comparative_amounts()
    {
        var source = Statement();
        source = source with { ComparisonPeriodId = Guid.NewGuid(), Rows = source.Rows.Select(x => x with { ComparisonAmount = x.Amount / 2m }).ToArray() };
        var result = await Provider(source).GenerateAsync(Company, Actor, "finance.profitability", Parameters, default);
        var rows = result.Sections.Single().Rows;
        Assert.Equal(280000m, rows.Single(x => x.Key == "net_profit").Cells["comparison"].Number);
        Assert.Equal(rows.Single(x => x.Key == "net_margin").Cells["value"].Number, rows.Single(x => x.Key == "net_margin").Cells["comparison"].Number);
    }

    [Fact]
    public async Task Ledger_register_rejects_comparison_that_owning_report_does_not_calculate()
    {
        var parameters = new ReportParameters(new Dictionary<string, string>(Parameters.Values) { ["comparisonFiscalPeriodId"] = Guid.NewGuid().ToString() });
        var error = await Assert.ThrowsAsync<ReportingException>(() => Provider(Statement()).GenerateAsync(Company, Actor, "finance.journal_register", parameters, default));
        Assert.Equal("report_parameters_invalid", error.Code);
    }

    private static FinanceReportProvider Provider(StatementWorkspaceReport report, StatementWorkspaceReport? balance = null) => new(null!, new CurrentUser(), new Membership(),
        null!, new Statements(report, balance), null!, null!, null!, null!, null!, TimeProvider.System);

    private static StatementWorkspaceReport Statement() => new(Company, Period, "profit-loss", "January", new(2026, 1, 1), new(2026, 2, 1),
        "SEK", false, false, "posted_journals", null, null, null, null, null, null, FinancialStatementWorkspaceLayout.Version,
        FinancialStatementWorkspaceLayout.Build("profit-loss", FinancialStatementWorkspaceTests.ProfitLines(), null, new Bas2026AccountingChartCatalog()),
        [], null, [], [], "");

    private sealed class Statements(StatementWorkspaceReport report, StatementWorkspaceReport? balance) : IFinancialStatementWorkspaceService
    {
        public Task<StatementWorkspaceReport> GetAsync(GetStatementWorkspaceQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(query.ReportKind == "balance-sheet" ? balance ?? report : report);
    }
    private sealed class CurrentUser : ICurrentUserAccessor
    {
        public ClaimsPrincipal Principal { get; } = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Actor.ToString())], "test"));
        public bool IsAuthenticated => true;
        public Guid? UserId => Actor;
        public AuthenticatedUserIdentity Current => new(true, Actor, null);
    }
    private sealed class Membership : ICompanyMembershipContextResolver
    {
        public Task<ResolvedCompanyMembershipContext?> ResolveAsync(CancellationToken ct) => ResolveAsync(Company, ct);
        public Task<ResolvedCompanyMembershipContext?> ResolveAsync(Guid company, CancellationToken ct) =>
            Task.FromResult(company == Company ? new ResolvedCompanyMembershipContext(Guid.NewGuid(), Company, Actor, "Company", CompanyMembershipRole.Owner, CompanyMembershipStatus.Active) : null);
    }
    private sealed class CompanyContext : ICompanyContextAccessor
    {
        public Guid? CompanyId { get; private set; } = Company;
        public Guid? UserId => Actor;
        public bool IsResolved => true;
        public ResolvedCompanyMembershipContext? Membership => null;
        public void SetCompanyId(Guid? companyId) => CompanyId = companyId;
        public void SetCompanyContext(ResolvedCompanyMembershipContext? context) => CompanyId = context?.CompanyId;
    }
}
