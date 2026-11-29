using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VirtualCompany.Application.Finance;

namespace VirtualCompany.Infrastructure.Finance;

/// <summary>A product-owned starter chart, not an official national chart or statutory certification.</summary>
public sealed class UnitedKingdomBookkeepingPolicyPack : IAccountingPolicyPack
{
    public const string PackKey = "uk-limited-company-bookkeeping";
    public const string Version = "1.0.0";
    public const string ChartKey = "uk-limited-company-starter";

    public UnitedKingdomBookkeepingPolicyPack()
    {
        var baseline = new CountryNeutralBankingAccountingPolicyPack().Definition;
        Definition = baseline with
        {
            PackKey = PackKey,
            Version = Version,
            DisplayName = "United Kingdom · limited company bookkeeping",
            CountryOrRegion = "GB",
            IsCountryNeutral = false,
            ComplianceNotice = "UK private limited-company accrual bookkeeping in GBP. This starter chart is configurable and is not an official national chart. Reports are management reports, not statutory accounts. UK VAT calculation, tax-aware invoice and bill posting, HMRC filing, corporation tax, payroll compliance and FRS 102/105 statutory reporting are unavailable.",
            ChartTemplates = [new(ChartKey, "UK limited-company starter chart", Accounts())],
            AccountRoles =
            [
                new(AccountingAccountRoleKeys.Cash, "Petty cash", true, true),
                new(AccountingAccountRoleKeys.Bank, "Business bank account", true, true),
                new(AccountingAccountRoleKeys.AccountsReceivable, "Trade debtors", true, true),
                new(AccountingAccountRoleKeys.AccountsPayable, "Trade creditors", true, true),
                new("equity", "Share capital", true, true),
                new("revenue", "Sales", true, false),
                new("operating_expense", "General expenses", true, false),
                new(AccountingAccountRoleKeys.Suspense, "Suspense account", true, true),
                new(AccountingAccountRoleKeys.BankFee, "Bank charges", true, false),
                new(AccountingAccountRoleKeys.RoundingDifference, "Rounding differences", true, false),
                new(AccountingAccountRoleKeys.ExchangeGain, "Exchange gains", true, false),
                new(AccountingAccountRoleKeys.ExchangeLoss, "Exchange losses", true, false),
                new(AccountingAccountRoleKeys.SettlementDiscount, "Settlement discounts", true, false)
            ],
            // An empty rule set deliberately blocks automatic tax decisions, including guessed zero VAT.
            TaxRules = [],
            InvoicePolicy = baseline.InvoicePolicy with { SupportedDocumentTypes = [] },
            Terminology = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["customer_document"] = "Sales invoice", ["supplier_document"] = "Purchase invoice",
                ["journal"] = "Journal entry", ["credit_document"] = "Credit note"
            },
            RetentionAndLockPolicy = new(null, true, false,
                "No UK statutory retention or reopening policy is certified by this bookkeeping pack."),
            PolicyMetadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["jurisdiction"] = "GB", ["entity_type"] = "private_limited_company",
                ["bookkeeping_method"] = "accrual", ["accounting_currency"] = "GBP",
                ["chart_template"] = ChartKey, ["chart_source"] = "Virtual Company product-owned starter chart",
                ["reporting_scope"] = "management_only", ["review_state"] = "bookkeeping_only"
            },
            CapabilityStates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [AccountingPolicyCapabilityKeys.CountrySpecificTax] = "unsupported",
                [AccountingPolicyCapabilityKeys.CountrySpecificReporting] = "unsupported",
                [AccountingPolicyCapabilityKeys.StatutoryExport] = "unsupported",
                ["native_statutory_invoice_issuance"] = "unsupported",
                ["hmrc_mtd_vat"] = "unsupported"
            }
        };
        DefinitionHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Definition))))
            .ToLowerInvariant();
    }

    public AccountingPolicyPackDefinition Definition { get; }
    public string DefinitionHash { get; }

    internal static AccountingConfigurationIssueDto? CurrencyIssue(IAccountingPolicyPack pack, string? currency) =>
        pack.Definition.PackKey is PackKey or UnitedKingdomDomesticVatPolicyPack.PackKey && !string.Equals(currency?.Trim(), "GBP", StringComparison.OrdinalIgnoreCase)
            ? new("unsupported_uk_accounting_currency", "The UK limited-company bookkeeping pack currently supports GBP accounting only.", "base_currency")
            : null;

    private static AccountingChartAccountTemplate[] Accounts() =>
    [
        Account("0010", "Plant and equipment", "asset", "debit", classification: "non_current_asset"),
        Account("0011", "Accumulated depreciation - plant and equipment", "asset", "credit", classification: "non_current_asset"),
        Account("0020", "Office equipment", "asset", "debit", classification: "non_current_asset"),
        Account("0021", "Accumulated depreciation - office equipment", "asset", "credit", classification: "non_current_asset"),
        Account("1000", "Stock", "asset", "debit"),
        Account("1100", "Trade debtors", "asset", "debit", AccountingAccountRoleKeys.AccountsReceivable),
        Account("1101", "Other debtors", "asset", "debit"),
        Account("1102", "Prepayments", "asset", "debit"),
        Account("1200", "Business bank account", "asset", "debit", AccountingAccountRoleKeys.Bank),
        Account("1230", "Petty cash", "asset", "debit", AccountingAccountRoleKeys.Cash),
        Account("1999", "Suspense account", "asset", "debit", AccountingAccountRoleKeys.Suspense),
        Account("2100", "Trade creditors", "liability", "credit", AccountingAccountRoleKeys.AccountsPayable),
        Account("2101", "Accruals", "liability", "credit"),
        Account("2102", "Other creditors", "liability", "credit"),
        Account("2200", "VAT liability - manual bookkeeping only", "liability", "credit"),
        Account("2210", "PAYE and National Insurance payable", "liability", "credit"),
        Account("2220", "Net wages payable", "liability", "credit"),
        Account("2300", "Corporation tax payable", "liability", "credit"),
        Account("2400", "Director's loan payable", "liability", "credit"),
        Account("2500", "Long-term borrowings", "liability", "credit", classification: "non_current_liability"),
        Account("3000", "Share capital", "equity", "credit", "equity"),
        Account("3100", "Share premium", "equity", "credit"),
        Account("3200", "Retained earnings", "equity", "credit"),
        Account("4000", "Sales", "revenue", "credit", "revenue"),
        Account("4900", "Interest received", "revenue", "credit", classification: "non_operating_income"),
        Account("4910", "Exchange gains", "revenue", "credit", AccountingAccountRoleKeys.ExchangeGain, "non_operating_income"),
        Account("5000", "Cost of goods sold", "expense", "debit", classification: "cost_of_sales"),
        Account("6000", "Wages and salaries", "expense", "debit"),
        Account("6010", "Employer's National Insurance", "expense", "debit"),
        Account("6020", "Employer pension contributions", "expense", "debit"),
        Account("7000", "Rent", "expense", "debit"),
        Account("7100", "Utilities", "expense", "debit"),
        Account("7200", "Insurance", "expense", "debit"),
        Account("7300", "Travel and subsistence", "expense", "debit"),
        Account("7400", "Professional fees", "expense", "debit"),
        Account("7500", "Software and subscriptions", "expense", "debit"),
        Account("7600", "Advertising and marketing", "expense", "debit"),
        Account("7700", "Bank charges", "expense", "debit", AccountingAccountRoleKeys.BankFee),
        Account("7800", "Depreciation", "expense", "debit", classification: "depreciation_and_amortization"),
        Account("7900", "General expenses", "expense", "debit", "operating_expense"),
        Account("7901", "Rounding differences", "expense", "debit", AccountingAccountRoleKeys.RoundingDifference),
        Account("7902", "Settlement discounts", "expense", "debit", AccountingAccountRoleKeys.SettlementDiscount),
        Account("8000", "Interest payable", "expense", "debit", classification: "non_operating_expense"),
        Account("8010", "Exchange losses", "expense", "debit", AccountingAccountRoleKeys.ExchangeLoss, "non_operating_expense"),
        Account("9000", "Corporation tax expense", "expense", "debit", classification: "income_tax")
    ];

    private static AccountingChartAccountTemplate Account(string code, string name, string accountClass,
        string balance, string? role = null, string? classification = null) =>
        new(code, name, accountClass, balance, role) { ReportingClassification = classification };
}
