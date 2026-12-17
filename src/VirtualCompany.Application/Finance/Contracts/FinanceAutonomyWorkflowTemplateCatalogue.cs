using System.Text.Json.Nodes;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Application.Finance;

public static class FinanceAutonomyWorkflowTemplateCatalogue
{
    private static readonly string[] UnsupportedSensitiveEffects =
    [
        "accounting_posting", "payment_or_money_movement", "final_close_or_year_end",
        "statutory_filing_or_signoff", "provider_or_credential_change", "external_communication",
        "self_approval", "ambiguous_provider_outcome_resolution"
    ];

    public static IReadOnlyList<FinanceAutonomyWorkflowTemplate> All { get; } =
    [
        Template(
            FinanceAutonomyWorkflowTemplateCodes.StaleCashEvidence,
            FinanceAgentCoverageCapabilityIds.DailyCash,
            [FinanceAutonomyTriggers.Schedule, FinanceAutonomyTriggers.BusinessEvent],
            [FinanceAutonomyEventTypes.StaleCashEvidence], "15 8 * * 1-5",
            ["authoritative_cash_snapshot", "cash_account", "evidence_observed_utc"],
            "read", "get_cash_balance", new Dictionary<string, JsonNode?>(),
            Limits(100, 1, 1, 240, 30, 180, 1440),
            ["healthy_no_action_audit", "source_linked_review_task"],
            "finance_manager"),

        Template(
            FinanceAutonomyWorkflowTemplateCodes.UncategorizedTransactions,
            FinanceAgentCoverageCapabilityIds.TransactionReview,
            [FinanceAutonomyTriggers.Schedule, FinanceAutonomyTriggers.BusinessEvent],
            [FinanceAutonomyEventTypes.NewUncategorizedTransaction], "30 8 * * 1-5",
            ["finance_transaction", "transaction_version", "category_state"],
            "read", "list_uncategorized_transactions", Payload(("limit", 100)),
            Limits(100, 1, 2, 60, 10, 1440, 1440),
            ["healthy_no_action_audit", "transaction_review_task", "review_recommendation_draft"],
            "finance_operator"),

        Template(
            FinanceAutonomyWorkflowTemplateCodes.OverdueReceivables,
            FinanceAgentCoverageCapabilityIds.NaturalLanguageQueries,
            [FinanceAutonomyTriggers.Schedule, FinanceAutonomyTriggers.BusinessEvent],
            [FinanceAutonomyEventTypes.OverdueReceivable], "0 9 * * 1-5",
            ["finance_invoice", "receivable_balance", "due_date", "customer"],
            "read", "resolve_finance_agent_query",
            Payload(("queryText", "which customers are overdue")),
            Limits(100, 1, 1, 240, 30, 1440, 1440),
            ["healthy_no_action_audit", "collections_review_task", "internal_follow_up_plan"],
            "accounts_receivable_owner"),

        Template(
            FinanceAutonomyWorkflowTemplateCodes.DuePayables,
            FinanceAgentCoverageCapabilityIds.RoleAnalysis,
            [FinanceAutonomyTriggers.Schedule], [], "0 10 * * 1-5",
            ["supplier_bill", "payment_state", "cash_balance", "cash_reserve_policy"],
            "recommend", FinanceAgentAnalysisToolIds.Analyze,
            Payload(("analysisType", FinanceAgentAnalysisTypes.Payables), ("horizonDays", 14),
                ("cadence", "daily"), ("objective", "Review due payables against the protected cash reserve; do not initiate payment.")),
            Limits(100, 1, 1, 240, 30, 1440, 1440),
            ["healthy_no_action_audit", "payables_review_task", "payment_priority_draft"],
            "accounts_payable_owner"),

        Template(
            FinanceAutonomyWorkflowTemplateCodes.CloseBlockers,
            FinanceAgentCoverageCapabilityIds.CloseAndYearEnd,
            [FinanceAutonomyTriggers.Schedule, FinanceAutonomyTriggers.BusinessEvent],
            [FinanceAutonomyEventTypes.CloseTaskBlockerChanged], "0 11 * * 1-5",
            ["close_instance", "close_task", "readiness_snapshot", "fiscal_period"],
            "read", FinanceCloseComplianceAgentToolIds.ReadReadiness,
            new Dictionary<string, JsonNode?>(), Limits(100, 1, 2, 60, 10, 720, 1440),
            ["healthy_no_action_audit", "close_blocker_review_task", "assignment_recommendation"],
            "accounting_close_owner"),

        Template(
            FinanceAutonomyWorkflowTemplateCodes.ReconciliationExceptions,
            FinanceAgentCoverageCapabilityIds.BankAndReconciliation,
            [FinanceAutonomyTriggers.Schedule, FinanceAutonomyTriggers.BusinessEvent],
            [FinanceAutonomyEventTypes.ReconciliationFailed, FinanceAutonomyEventTypes.ImportFailed], "30 11 * * 1-5",
            ["statement_import", "reconciliation_group", "source_record_version", "failure_evidence"],
            "read", FinanceAdvancedAccountingAgentToolIds.ReadReconciliation,
            Payload(("status", "failed"), ("take", 100)), Limits(100, 1, 3, 30, 10, 720, 1440),
            ["healthy_no_action_audit", "reconciliation_exception_task", "review_recommendation"],
            "finance_reconciliation_owner"),

        Template(
            FinanceAutonomyWorkflowTemplateCodes.ExpiringComplianceEvidence,
            FinanceAgentCoverageCapabilityIds.ComplianceAndAudit,
            [FinanceAutonomyTriggers.Schedule, FinanceAutonomyTriggers.BusinessEvent],
            [FinanceAutonomyEventTypes.ComplianceObligationExpiring], "0 12 * * 1-5",
            ["compliance_obligation", "submission_evidence", "provider_acknowledgement", "policy_pack"],
            "read", FinanceCloseComplianceAgentToolIds.ReadComplianceObligations,
            Payload(("take", 100)), Limits(100, 1, 1, 240, 30, 1440, 1440),
            ["healthy_no_action_audit", "compliance_evidence_task", "evidence_checklist_draft"],
            "compliance_owner"),

        Template(
            FinanceAutonomyWorkflowTemplateCodes.FailedBackgroundWork,
            FinanceAgentCoverageCapabilityIds.AdvancedAccounting,
            [FinanceAutonomyTriggers.BusinessEvent], [FinanceAutonomyEventTypes.BackgroundWorkCompleted], null,
            ["background_execution", "failure_code", "attempt_state", "source_record_version"],
            "read", FinanceAdvancedAccountingAgentToolIds.ReadSchedules,
            Payload(("status", "failed"), ("take", 25)), Limits(25, 1, 3, 15, 5, 60, 1440),
            ["background_failure_task", "operator_escalation"],
            "finance_operations_owner")
    ];

    public static FinanceAutonomyWorkflowTemplate? Find(string? code) =>
        All.SingleOrDefault(x => string.Equals(x.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static FinanceAutonomyWorkflowTemplate? Resolve(
        string capabilityId, string trigger, string? eventType)
    {
        var candidates = All.Where(x =>
            string.Equals(x.CapabilityId, capabilityId, StringComparison.OrdinalIgnoreCase) &&
            x.Triggers.Contains(trigger, StringComparer.Ordinal)).ToArray();
        if (trigger == FinanceAutonomyTriggers.BusinessEvent)
            return candidates.SingleOrDefault(x => x.EventTypes.Contains(eventType ?? string.Empty, StringComparer.Ordinal));
        return candidates.SingleOrDefault();
    }

    private static FinanceAutonomyWorkflowTemplate Template(
        string code, string capabilityId, IReadOnlyList<string> triggers, IReadOnlyList<string> eventTypes,
        string? schedule, IReadOnlyList<string> evidence, string actionClass, string toolName,
        IReadOnlyDictionary<string, JsonNode?> requestPayload, FinanceAutonomyWorkflowLimits limits,
        IReadOnlyList<string> outputs, string ownerRole) =>
        new(code, FinanceAutonomyWorkflowTemplateVersions.V1,
            FinanceAutonomyTemplatePresentation.Text(code, "Name"), FinanceAutonomyTemplatePresentation.Text(code, "Description"),
            capabilityId, triggers, eventTypes, schedule, evidence, actionClass, toolName, requestPayload, limits, outputs,
            FinanceAutonomyTemplatePresentation.Lines(code, "StopConditions"),
            FinanceAutonomyTemplatePresentation.Lines(code, "ExpectedTasks"), ownerRole,
            FinanceAutonomyTemplatePresentation.Get(code, "Approval"), UnsupportedSensitiveEffects,
            FinanceAutonomyTemplatePresentation.Text(code, "TaskTitle"), FinanceAutonomyTemplatePresentation.Text(code, "NextHumanAction"));

    private static FinanceAutonomyWorkflowLimits Limits(
        int records, int actions, int runs, int interval, int debounce, int freshness, int reviewWindow) =>
        new(records, actions, runs, interval, debounce, freshness, reviewWindow);

    private static IReadOnlyDictionary<string, JsonNode?> Payload(params (string Key, object Value)[] values) =>
        values.ToDictionary(x => x.Key, x => (JsonNode?)JsonValue.Create(x.Value), StringComparer.OrdinalIgnoreCase);
}
