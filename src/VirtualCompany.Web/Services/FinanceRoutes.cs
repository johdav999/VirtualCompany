using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using VirtualCompany.Shared;

namespace VirtualCompany.Web.Services;

public sealed record FinanceRouteDefinition(
    string Title,
    string Path,
    string Description,
    bool RequiresSandboxAdminAccess = false,
    IReadOnlyList<string>? ActivePathPrefixes = null,
    string? TitleResourceKey = null)
{
    public string BuildPath(Guid? companyId) => FinanceRoutes.WithCompanyContext(Path, companyId);
    public bool IsVisibleTo(string? membershipRole) => !RequiresSandboxAdminAccess || FinanceAccess.CanAccessSandboxAdmin(membershipRole);
}

public static class FinanceRoutes
{
    public const string FinanceProviderManagement = "/system/admin/finance-providers";
    public const string CompanyIdQueryKey = "companyId";
    public const string Home = "/finance";
    public const string AgentWorkbench = "/finance/workbench";
    public const string CashPosition = "/finance/cash-position";
    public const string Activity = "/finance/activity";
    public const string Transactions = "/finance/transactions";
    public const string StatementImports = "/finance/transactions/imports";
    public const string Payments = "/finance/payments";
    public const string PaymentDetail = "/finance/payments/{PaymentId:guid}";
    public const string PaymentBatches = "/finance/payments/batches";
    public const string PaymentBatchDetail = "/finance/payments/batches/{BatchId:guid}";
    public const string SupplierBills = "/finance/supplier-bills";
    public const string SupplierBillsReview = "/finance/supplier-bills/review";
    public const string SupplierSubscriptions = "/finance/supplier-subscriptions";
    public const string SupplierBillDetail = "/finance/supplier-bills/{BillId:guid}";
    public const string SupplierBillsReviewDetail = "/finance/supplier-bills/review/{BillId:guid}";
    public const string Bills = "/finance/bills";
    public const string BillDetail = "/finance/bills/{BillId:guid}";
    public const string ActivityDetail = "/finance/activity/{TransactionId:guid}";
    public const string TransactionDetail = "/finance/transactions/{TransactionId:guid}";
    public const string BillInbox = "/finance/bill-inbox";
    public const string BillInboxDetail = "/finance/bill-inbox/{BillId:guid}";
    public const string Invoices = "/finance/invoices";
    public const string InvoiceDraftNew = "/finance/invoices/new";
    public const string InvoiceDraft = "/finance/invoices/drafts/{DraftId:guid}";
    public const string Receivables = "/finance/receivables";
    public const string CustomerBilling = "/finance/customers/{CustomerId:guid}";
    public const string Reviews = "/finance/reviews";
    public const string ReviewDetail = "/finance/reviews/{InvoiceId:guid}";
    public const string InvoiceDetail = "/finance/invoices/{InvoiceId:guid}";
    public const string Counterparties = "/finance/counterparties";
    public const string Mailbox = "/finance/mailbox";
    public const string Balances = "/finance/balances";
    public const string MonthlySummary = "/finance/monthly-summary";
    public const string Reports = "/finance/reports";
    public const string Issues = "/finance/issues";
    public const string IssueDetail = "/finance/issues/{AnomalyId:guid}";
    public const string Anomalies = "/finance/anomalies";
    public const string AnomalyDetail = "/finance/anomalies/{AnomalyId:guid}";
    public const string TransparencyEvents = "/system/admin/transparency-events";
    public const string TransparencyEventDetail = "/system/admin/transparency-events/{EventId:guid}";
    public const string TransparencyToolRegistry = "/system/admin/tool-registry";
    public const string TransparencyToolExecutions = "/system/admin/tool-executions";
    public const string TransparencyToolExecutionDetail = "/system/admin/tool-executions/{ExecutionId:guid}";
    public const string EmailProviderSettings = "/system/admin/integrations/email-providers";
    public const string SandboxAdmin = "/simulation-lab";
    public const string Settings = "/finance/settings";
    public const string AccountingSetup = "/finance/accounting/setup";
    public const string AccountingCloseWorkspace = "/finance/accounting/close-workspace";
    public const string AccountingAccounts = "/finance/accounting/accounts";
    public const string AccountingPeriods = "/finance/accounting/periods";
    public const string AccountingJournal = "/finance/accounting/journals";
    public const string AccountingReconciliation = "/finance/accounting/reconciliation";
    public const string AccountingReports = "/finance/accounting/reports";
    public const string AccountingComplianceCalendar = "/finance/accounting/compliance-calendar";
    public const string AccountingAuditPackages = "/finance/accounting/audit-packages";
    public const string AccountingReportDefinitions = "/finance/accounting/report-definitions";
    public const string AccountingYearEnd = "/finance/accounting/year-end";
    public const string AccountingAdvanced = "/finance/accounting/advanced";
    public const string AccountingCurrencyRates = "/finance/accounting/currency-rates";
    public const string AccountingDimensions = "/finance/accounting/dimensions";
    public const string AccountingSchedules = "/finance/accounting/schedules";
    public const string AccountingFixedAssets = "/finance/accounting/fixed-assets";
    public const string AccountingRevaluation = "/finance/accounting/revaluation";
    public const string AccountingConnections = "/finance/accounting/connections";
    public const string AccountingManualJournal = "/finance/accounting/journals/new";
    public const string AccountingManualJournalDraft = "/finance/accounting/journals/drafts/{DraftId:guid}";
    public const string EmailSettings = "/finance/settings/email-settings";
    public const string FinanceIntegrationSettings = "/finance/settings/integrations";
    public const string BankConnections = "/finance/settings/bank-connections";
    public const string AlertDetail = "/finance/alerts/{AlertId:guid}";

    public static FinanceRouteDefinition HomePage { get; } =
        new("Finance", Home, "Open the finance workspace.", TitleResourceKey: "ContextWorkflowFinance");

    public static IReadOnlyList<FinanceRouteDefinition> SummaryPages { get; } =
        [
            new("Cash & liquidity", CashPosition, "Track company cash coverage and liquidity.", TitleResourceKey: "CashLiquidity"),
            new("Balances", Balances, "Browse account balances for the active company.", TitleResourceKey: "Balances"),
            new("Monthly summary", MonthlySummary, "Summarize the current month's finance posture for the active company.", TitleResourceKey: "MonthlySummary"),
            new("Issues", Issues, "Review finance items that need attention.", ActivePathPrefixes: [Issues, Anomalies], TitleResourceKey: "FinanceSecondaryIssues")
        ];

    public static IReadOnlyList<FinanceRouteDefinition> SectionPages { get; } =
        [
            new("Overview", Home, "Review key finance actions and open the operational finance workspace.", TitleResourceKey: "Overview"),
            new("Ask Laura", AgentWorkbench, "Supervise evidence-backed Finance requests from plan to outcome.", TitleResourceKey: "AskLaura"),
            new("Reports", Reports, "Generate financial reports, review saved results, and manage schedules.", TitleResourceKey: "ReportingTitle"),
            new("Cash", CashPosition, "Track cash, liquidity, balances, and monthly results.", ActivePathPrefixes: [CashPosition, Balances, MonthlySummary], TitleResourceKey: "ReportingColumn_cash_evidence_amount"),
            new("Customer invoices", Invoices, "Track invoice review and collection workflows.", ActivePathPrefixes: [Invoices, Reviews, Receivables, "/finance/customers"], TitleResourceKey: "CustomerInvoices"),
            new("Supplier bills", SupplierBills, "Review supplier bills and bill intake work.", ActivePathPrefixes: [SupplierBills, Bills, BillInbox], TitleResourceKey: "SupplierBills"),
            new("Subscriptions", SupplierSubscriptions, "Track recurring supplier agreements and bill matching.", TitleResourceKey: "FinanceSecondarySubscriptions"),
            new("Payments", Payments, "Track money coming in and going out.", ActivePathPrefixes: [Payments, PaymentBatches], TitleResourceKey: "Payments"),
            new("Transactions", Transactions, "Review account activity, categories, references, and reconciliation signals.", ActivePathPrefixes: [Transactions, Activity, StatementImports], TitleResourceKey: "Transactions"),
            new("Accounting", AccountingSetup, "Set up and administer native accounting.", ActivePathPrefixes: [AccountingSetup, AccountingCloseWorkspace, AccountingAccounts, AccountingPeriods, AccountingJournal, AccountingReconciliation, AccountingReports, AccountingComplianceCalendar, AccountingAuditPackages, AccountingReportDefinitions, AccountingYearEnd, AccountingAdvanced, AccountingCurrencyRates, AccountingDimensions, AccountingSchedules, AccountingFixedAssets, AccountingRevaluation, AccountingConnections], TitleResourceKey: "Accounting"),
            new("Issues", Issues, "Review finance items that need attention.", ActivePathPrefixes: [Issues, Anomalies], TitleResourceKey: "FinanceSecondaryIssues")
        ];

    public static IReadOnlyList<FinanceRouteDefinition> SimulationLabPages { get; } =
        [
            new("Simulation control", SandboxAdmin, "Control company simulation timing and generated finance activity.", true, TitleResourceKey: "SimulationControl"),
            new("Dataset generation", SandboxAdmin, "Generate and inspect finance test datasets.", true, TitleResourceKey: "SandboxDatasetGeneration"),
            new("Anomaly injection", SandboxAdmin, "Register anomaly scenarios for simulation testing.", true, TitleResourceKey: "AnomalyInjection"),
            new("Simulation history", SandboxAdmin, "Review recent simulation runs and output.", true, TitleResourceKey: "SimulationHistory")
        ];

    public static IReadOnlyList<FinanceRouteDefinition> SystemAdminPages { get; } =
        [
            new("Email providers", EmailProviderSettings, "Configure the shared OAuth applications used to connect company mailboxes.", true, TitleResourceKey: "EmailProviders"),
            new("Tool registry", TransparencyToolRegistry, "Inspect finance tool manifests, schema summaries, and provider metadata.", true, TitleResourceKey: "ToolRegistry"),
            new("Tool executions", TransparencyToolExecutions, "Review finance tool execution history and related approval links.", true, TitleResourceKey: "ToolExecutions"),
            new("Transparency events", TransparencyEvents, "Inspect finance events, payload summaries, and trigger trace coverage.", true, TitleResourceKey: "TransparencyEvents")
        ];

    public static string BuildTransactionDetailPath(Guid transactionId, Guid? companyId) =>
        WithCompanyContext($"/finance/transactions/{transactionId:D}", companyId);

    public static string BuildPaymentDetailPath(Guid paymentId, Guid? companyId) =>
        WithCompanyContext($"/finance/payments/{paymentId:D}", companyId);

    public static string BuildPaymentBatchPath(Guid batchId, Guid? companyId) =>
        WithCompanyContext($"/finance/payments/batches/{batchId:D}", companyId);

    public static string BuildBillDetailPath(Guid billId, Guid? companyId) =>
        WithCompanyContext($"/finance/supplier-bills/{billId:D}", companyId);

    public static string BuildBillPostingApprovalPath(Guid billId, Guid companyId, Guid approvalId) =>
        $"/finance/supplier-bills/{billId:D}?companyId={companyId:D}&postingApprovalId={approvalId:D}#supplier-bill-posting-approval";

    public static string BuildSupplierSubscriptionPath(Guid? companyId) =>
        WithCompanyContext(SupplierSubscriptions, companyId);

    public static string BuildSupplierSubscriptionProposalPath(Guid proposalId, Guid? companyId) =>
        WithCompanyContext($"{SupplierSubscriptions}?proposalId={proposalId:D}", companyId);

    public static string BuildBillInboxDetailPath(Guid billId, Guid? companyId) =>
        WithCompanyContext($"/finance/supplier-bills/review/{billId:D}", companyId);

    public static string BuildInvoiceDetailPath(Guid invoiceId, Guid? companyId) =>
        WithCompanyContext($"/finance/invoices/{invoiceId:D}", companyId);

    public static string BuildOverdueReceivablesAgingPath(DateOnly asOfDate, Guid? companyId) =>
        WithCompanyContext($"/finance/receivables-aging?bucket=overdue&asOfDate={asOfDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}", companyId);

    public static string BuildInvoiceDraftPath(Guid draftId, Guid? companyId) =>
        WithCompanyContext($"/finance/invoices/drafts/{draftId:D}", companyId);

    public static string BuildCustomerBillingPath(Guid customerId, Guid? companyId) =>
        WithCompanyContext($"/finance/customers/{customerId:D}", companyId);

    public static string BuildInvoiceReviewDetailPath(Guid invoiceId, Guid? companyId) =>
        WithCompanyContext($"/finance/reviews/{invoiceId:D}", companyId);

    public static string BuildAnomalyDetailPath(Guid anomalyId, Guid? companyId) =>
        WithCompanyContext($"/finance/issues/{anomalyId:D}", companyId);

    public static string BuildTransparencyEventDetailPath(Guid eventId, Guid? companyId) =>
        WithCompanyContext($"/system/admin/transparency-events/{eventId:D}", companyId);

    public static string BuildTransparencyToolExecutionDetailPath(Guid executionId, Guid? companyId) =>
        WithCompanyContext($"/system/admin/tool-executions/{executionId:D}", companyId);

    public static string BuildAlertDetailPath(Guid alertId, Guid? companyId) =>
        WithCompanyContext($"/finance/alerts/{alertId:D}", companyId);

    public static string BuildAgentWorkbenchPath(
        Guid companyId,
        Guid agentId,
        string? currentUri = null,
        string? workflow = null)
    {
        var parameters = new List<string>
        {
            $"companyId={companyId:D}",
            $"agentId={agentId:D}"
        };
        if (TryResolveVisibleReference(currentUri, companyId, out var type, out var value))
        {
            parameters.Add($"referenceType={Uri.EscapeDataString(type)}");
            parameters.Add($"referenceValue={Uri.EscapeDataString(value)}");
        }
        var resolvedWorkflow = !string.IsNullOrWhiteSpace(workflow) && SupportedAgentWorkflowCodes.Contains(workflow.Trim())
            ? workflow.Trim()
            : TryResolveVisibleWorkflow(currentUri, out var visibleWorkflow) ? visibleWorkflow : null;
        if (resolvedWorkflow is not null)
        {
            parameters.Add($"workflow={Uri.EscapeDataString(resolvedWorkflow)}");
        }
        return $"{AgentWorkbench}?{string.Join("&", parameters)}";
    }

    private static IReadOnlySet<string> SupportedAgentWorkflowCodes { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "finance", "coverage", "cash", "transactions", "receivables", "payables", "payments", "reports", "ledger",
        "close", "compliance", "advanced-accounting", "banking", "approvals", "administration"
    };

    internal static bool TryResolveVisibleWorkflow(string? uri, out string workflow)
    {
        workflow = string.Empty;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return false;
        var path = parsed.AbsolutePath.Trim('/').ToLowerInvariant();
        if (!path.StartsWith("finance", StringComparison.Ordinal)) return false;

        workflow = path switch
        {
            var value when value.StartsWith("finance/cash-position", StringComparison.Ordinal) || value.StartsWith("finance/balances", StringComparison.Ordinal) || value.StartsWith("finance/monthly-summary", StringComparison.Ordinal) => "cash",
            var value when value.StartsWith("finance/transactions", StringComparison.Ordinal) || value.StartsWith("finance/activity", StringComparison.Ordinal) || value.StartsWith("finance/issues", StringComparison.Ordinal) || value.StartsWith("finance/anomalies", StringComparison.Ordinal) => "transactions",
            var value when value.StartsWith("finance/invoices", StringComparison.Ordinal) || value.StartsWith("finance/reviews", StringComparison.Ordinal) || value.StartsWith("finance/receivables", StringComparison.Ordinal) || value.StartsWith("finance/customers", StringComparison.Ordinal) => "receivables",
            var value when value.StartsWith("finance/supplier-bills", StringComparison.Ordinal) || value.StartsWith("finance/bills", StringComparison.Ordinal) || value.StartsWith("finance/bill-inbox", StringComparison.Ordinal) || value.StartsWith("finance/supplier-subscriptions", StringComparison.Ordinal) => "payables",
            var value when value.StartsWith("finance/payments", StringComparison.Ordinal) => "payments",
            var value when value == "finance/reports" || value.StartsWith("finance/reports/", StringComparison.Ordinal) => "reports",
            var value when value.StartsWith("finance/accounting/close", StringComparison.Ordinal) || value.StartsWith("finance/accounting/periods", StringComparison.Ordinal) || value.StartsWith("finance/accounting/year-end", StringComparison.Ordinal) => "close",
            var value when value.StartsWith("finance/accounting/compliance", StringComparison.Ordinal) || value.StartsWith("finance/accounting/audit-packages", StringComparison.Ordinal) => "compliance",
            var value when value.StartsWith("finance/accounting/advanced", StringComparison.Ordinal) || value.StartsWith("finance/accounting/currency-rates", StringComparison.Ordinal) || value.StartsWith("finance/accounting/dimensions", StringComparison.Ordinal) || value.StartsWith("finance/accounting/schedules", StringComparison.Ordinal) || value.StartsWith("finance/accounting/fixed-assets", StringComparison.Ordinal) || value.StartsWith("finance/accounting/revaluation", StringComparison.Ordinal) => "advanced-accounting",
            var value when value.StartsWith("finance/accounting/reconciliation", StringComparison.Ordinal) || value.StartsWith("finance/transactions/imports", StringComparison.Ordinal) => "banking",
            var value when value.StartsWith("finance/accounting", StringComparison.Ordinal) => "ledger",
            var value when value.StartsWith("finance/settings", StringComparison.Ordinal) => "administration",
            "finance" or "finance/workbench" => "finance",
            _ => string.Empty
        };
        return workflow.Length > 0;
    }

    internal static bool TryResolveVisibleReference(string? uri, Guid companyId, out string type, out string value)
    {
        type = string.Empty;
        value = string.Empty;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return false;
        var segments = parsed.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || !string.Equals(segments[0], "finance", StringComparison.OrdinalIgnoreCase)) return false;
        var query = QueryHelpers.ParseQuery(parsed.Query);
        if (query.TryGetValue(CompanyIdQueryKey, out var pickedCompany) &&
            (pickedCompany.Count != 1 || !Guid.TryParse(pickedCompany[0], out var routeCompany) || routeCompany != companyId))
            return false;

        if (segments.Length == 2 && string.Equals(segments[1], "reports", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var (key, referenceType) in new[] { ("runId", "report_run"), ("scheduleId", "report_schedule") })
            {
                if (!query.TryGetValue(key, out var selected)) continue;
                if (selected.Count != 1 || !Guid.TryParse(selected[0], out var referenceId) || referenceId == Guid.Empty)
                    return false;
                type = referenceType;
                value = referenceId.ToString("D");
                return true;
            }
            return false;
        }

        if (segments.Length == 2 && string.Equals(segments[1], "receivables", StringComparison.OrdinalIgnoreCase) &&
            query.TryGetValue("view", out var selectedView) && selectedView.Count == 1 &&
            string.Equals(selectedView[0], "recurring", StringComparison.OrdinalIgnoreCase) &&
            query.TryGetValue("scheduleId", out var selectedRecurring) && selectedRecurring.Count == 1 &&
            Guid.TryParse(selectedRecurring[0], out var recurringId) && recurringId != Guid.Empty)
        {
            type = "customer_invoice_schedule";
            value = recurringId.ToString("D");
            return true;
        }

        if (segments.Length < 3 || !Guid.TryParse(segments[^1], out var id) || id == Guid.Empty) return false;
        type = segments[1].ToLowerInvariant() switch
        {
            "invoices" when segments.Length == 4 && string.Equals(segments[2], "drafts", StringComparison.OrdinalIgnoreCase) => "customer_invoice_draft",
            "invoices" or "reviews" => "invoice",
            "supplier-bills" when segments.Length == 4 && string.Equals(segments[2], "review", StringComparison.OrdinalIgnoreCase) => "supplier_bill_inbox",
            "supplier-bills" or "bills" => "bill",
            "bill-inbox" => "supplier_bill_inbox",
            "customers" => "customer",
            _ => string.Empty
        };
        if (string.IsNullOrEmpty(type)) return false;
        value = id.ToString("D");
        return true;
    }

    public static string BuildManualJournalDraftPath(Guid draftId, Guid? companyId) =>
        WithCompanyContext($"/finance/accounting/journals/drafts/{draftId:D}", companyId);

    public static string BuildReportRunPath(Guid runId, Guid? companyId) =>
        WithCompanyContext($"/finance/reports?runId={runId:D}", companyId);

    public static string BuildReportSchedulePath(Guid scheduleId, Guid? companyId) =>
        WithCompanyContext($"/finance/reports?scheduleId={scheduleId:D}", companyId);

    public static string BuildRecurringSchedulePath(Guid scheduleId, Guid? companyId) =>
        WithCompanyContext($"/finance/receivables?view=recurring&scheduleId={scheduleId:D}", companyId);

    internal static string? ResolveOutcomePath(string? path, Guid companyId)
    {
        if (path is null || path.Contains('\\') ||
            !(path.StartsWith("/finance/", StringComparison.Ordinal) || path.StartsWith("/work?", StringComparison.Ordinal) ||
              path.StartsWith("/approvals?", StringComparison.Ordinal)) ||
            path.Any(char.IsControl))
            return null;
        var target = path.Split('#', 2)[0];
        var queryStart = target.IndexOf('?');
        if (queryStart < 0) return null;
        var query = QueryHelpers.ParseQuery(target[queryStart..]);
        return query.TryGetValue(CompanyIdQueryKey, out var selected) && selected.Count == 1 &&
            Guid.TryParse(selected[0], out var linkedCompany) && linkedCompany == companyId ? path : null;
    }

    public static string BuildFinanceIntegrationSettingsPath(string providerKey, Guid? companyId) =>
        WithCompanyContext($"/finance/settings/integrations/{Uri.EscapeDataString(providerKey)}", companyId);

    public static string WithCompanyContext(string path, Guid? companyId)
    {
        if (companyId is not Guid resolvedCompanyId)
        {
            return path;
        }

        var separator = path.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return $"{path}{separator}{CompanyIdQueryKey}={resolvedCompanyId}";
    }
}

