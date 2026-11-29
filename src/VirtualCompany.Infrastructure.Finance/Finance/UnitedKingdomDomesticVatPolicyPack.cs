using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VirtualCompany.Application.Finance;

namespace VirtualCompany.Infrastructure.Finance;

/// <summary>Versioned, deliberately bounded GB VAT candidate; never an HMRC submission capability.</summary>
public sealed class UnitedKingdomDomesticVatPolicyPack : IAccountingPolicyPack
{
    public const string PackKey = "uk-domestic-vat-candidate";
    public const string Version = "1.0.0";
    public const string ChartKey = "uk-domestic-vat-starter";
    public const string SalesRule = "gb_domestic_sales_20";
    public const string PurchaseRule = "gb_domestic_purchase_20_full_recovery";
    public const string OutputRole = "tax_output_20";
    public const string DomesticEvidence = "gb_domestic_standard_20";
    public const string TaxPointEvidence = "invoice_date_is_tax_point_no_advance_payment";
    public const string EntityEvidence = "gb_private_limited_company_standard_accrual_vat";

    public UnitedKingdomDomesticVatPolicyPack()
    {
        var baseline = new UnitedKingdomBookkeepingPolicyPack().Definition;
        Definition = baseline with
        {
            PackKey = PackKey, Version = Version,
            DisplayName = "Great Britain · domestic VAT candidate",
            ComplianceNotice = "Review pending: GBP accrual, VAT-registered private limited companies in Great Britain only. Domestic standard-rate 20% invoices, full-recovery purchases and draft VAT returns. No Northern Ireland, cross-border, reduced/zero rates, partial exemption, special schemes or HMRC submission. Obtain qualified UK review before production tax use.",
            ChartTemplates = [new(ChartKey, "UK starter chart with domestic VAT", [.. baseline.ChartTemplates[0].Accounts,
                new("2201", "Output VAT 20%", "liability", "credit", OutputRole) { ReportingClassification = "current_liability" },
                new("1103", "Recoverable input VAT", "asset", "debit", AccountingAccountRoleKeys.TaxInput) { ReportingClassification = "current_asset" }])],
            AccountRoles = [.. baseline.AccountRoles, new(OutputRole, "Output VAT 20%", true, true),
                new(AccountingAccountRoleKeys.TaxInput, "Recoverable input VAT", true, true)],
            TaxRules = [
                new(SalesRule, "GB domestic standard-rate sales 20%", new(2026, 1, 1), .20m, OutputRole, null,
                    CustomerInvoiceTaxMethodValues.Exclusive, Direction: AccountingTaxDirectionValues.Sales,
                    Treatment: AccountingTaxTreatmentValues.Taxable, RuleVersion: "2026.1", Jurisdiction: "GB",
                    CounterpartyJurisdictions: ["GB"], DocumentTypes: ["customer_invoice", "customer_credit_note"],
                    LineClassifications: ["standard_goods_or_services"], VatBoxMappings: ["1", "6"],
                    Recoverability: AccountingTaxRecoverabilityValues.None,
                    RequiredEvidence: [DomesticEvidence, TaxPointEvidence, EntityEvidence]),
                new(PurchaseRule, "GB domestic purchases 20%, full recovery", new(2026, 1, 1), .20m, null, AccountingAccountRoleKeys.TaxInput,
                    CustomerInvoiceTaxMethodValues.Inclusive, Direction: AccountingTaxDirectionValues.Purchase,
                    Treatment: AccountingTaxTreatmentValues.Taxable, RuleVersion: "2026.1", Jurisdiction: "GB",
                    CounterpartyJurisdictions: ["GB"], CounterpartyVatStatuses: ["registered"],
                    DocumentTypes: ["supplier_invoice", "supplier_credit_note"], LineClassifications: ["expense", "asset"],
                    VatBoxMappings: ["4", "7"], Recoverability: AccountingTaxRecoverabilityValues.Full,
                    RequiredEvidence: [DomesticEvidence, TaxPointEvidence, EntityEvidence, "business_use_full_recovery", "valid_supplier_vat_invoice"])
            ],
            InvoicePolicy = new(true, ["seller_legal_identity", "document_number", "issue_date", "counterparty", "currency", "line_items"], ["invoice", "credit_note"]),
            SupportedCapabilities = [.. baseline.SupportedCapabilities, AccountingPolicyCapabilityKeys.CountrySpecificTax,
                AccountingPolicyCapabilityKeys.CountrySpecificReporting, "native_statutory_invoice_issuance", "uk_statutory_profile"],
            PolicyMetadata = new Dictionary<string, string>(baseline.PolicyMetadata!)
            {
                ["chart_template"] = ChartKey, ["review_state"] = "review_pending",
                ["vat_rounding"] = "line_nearest_penny_half_up", ["uk_tax_specification"] = "gb-domestic-vat-2026.1", ["reporting_scope"] = "draft_vat_return",
                ["source"] = "https://www.gov.uk/guidance/how-to-fill-in-and-submit-your-vat-return-vat-notice-70012"
            },
            CapabilityStates = new Dictionary<string, string>(baseline.CapabilityStates!)
            {
                [AccountingPolicyCapabilityKeys.CountrySpecificTax] = "supported_unvalidated_limited_scope",
                [AccountingPolicyCapabilityKeys.CountrySpecificReporting] = "draft_only",
                ["native_statutory_invoice_issuance"] = "supported_unvalidated_limited_scope"
            }
        };
        DefinitionHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Definition)))).ToLowerInvariant();
    }
    public AccountingPolicyPackDefinition Definition { get; }
    public string DefinitionHash { get; }
}
