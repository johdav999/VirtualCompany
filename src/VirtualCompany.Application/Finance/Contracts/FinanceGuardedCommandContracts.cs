using System.Text.Json.Nodes;
using VirtualCompany.Shared;

namespace VirtualCompany.Application.Finance;

public static class FinanceGuardedCommandContract
{
    public const string Version = "2026-09-01.prompt7.v1";
    public const int MaximumCategorizationBatchSize = 20;
}

public static class FinanceGuardedCommandToolIds
{
    public const string CategorizeTransactions = "finance.guarded_commands.categorize_transactions";

    public static IReadOnlySet<string> All { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { CategorizeTransactions };
}

public static class FinanceExecuteTransactionBehaviors
{
    public const string SingleAuthoritativeTransaction = "single_authoritative_transaction";
    public const string PerItemAuthoritativeTransaction = "per_item_authoritative_transaction";
    public const string OwningWorkflowTransaction = "owning_workflow_transaction";
}

public static class FinanceExecuteRetryBehaviors
{
    public const string ReadBeforeRetry = "read_before_retry";
    public const string OwningIdempotencyReceipt = "owning_idempotency_receipt";
    public const string ReconciliationBeforeRetry = "reconciliation_before_retry";
}

public sealed record FinanceExecuteToolReadinessContract(
    string ToolName,
    string ContractVersion,
    string OwningApplicationContract,
    string RequiredActorPermission,
    string RiskTier,
    string Reversibility,
    string ApprovalBehavior,
    string TargetContract,
    string VersionContract,
    string IdempotencyContract,
    string TransactionalBehavior,
    string ExternalEffectClassification,
    string RetryBehavior,
    string ReconciliationBehavior,
    string AuditBehavior,
    string RollbackOrRecoveryBehavior,
    string AfterStateReadContract,
    int MaximumBatchSize,
    string MaterialityExposureContract,
    bool ProducesPerItemDecisions,
    IReadOnlyList<string> RequiredRequestFields);

public static class FinanceExecuteToolReadinessCatalog
{
    private static readonly IReadOnlyDictionary<string, FinanceExecuteToolReadinessContract> Contracts =
        Build().ToDictionary(item => item.ToolName, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<FinanceExecuteToolReadinessContract> All { get; } =
        Contracts.Values.OrderBy(item => item.ToolName, StringComparer.OrdinalIgnoreCase).ToArray();

    public static bool TryGet(string toolName, out FinanceExecuteToolReadinessContract contract) =>
        Contracts.TryGetValue(toolName, out contract!);

    public static FinanceExecuteToolReadinessContract GetRequired(string toolName) =>
        TryGet(toolName, out var contract)
            ? contract
            : throw new InvalidOperationException($"Finance execute tool '{toolName}' has no {FinanceGuardedCommandContract.Version} readiness contract.");

    public static IReadOnlyList<string> ValidateRequest(
        FinanceExecuteToolReadinessContract contract,
        IReadOnlyDictionary<string, JsonNode?> payload)
    {
        var blockers = contract.RequiredRequestFields
            .Where(field => !payload.TryGetValue(field, out var value) || IsMissing(value))
            .Select(field => $"required_field_missing:{field}")
            .ToList();

        foreach (var array in payload.Values.OfType<JsonArray>())
        {
            if (array.Count > contract.MaximumBatchSize)
                blockers.Add($"batch_limit_exceeded:{contract.MaximumBatchSize}");
        }

        return blockers.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static bool IsMissing(JsonNode? value) => value switch
    {
        null => true,
        JsonArray array => array.Count == 0,
        JsonValue scalar when scalar.TryGetValue<string>(out var text) => string.IsNullOrWhiteSpace(text),
        _ => false
    };

    private static IEnumerable<FinanceExecuteToolReadinessContract> Build()
    {
        yield return Contract("categorize_transaction", "IFinanceToolProvider.UpdateTransactionCategoryAsync",
            FinancePermissions.Edit, "finance_transaction_id", "owning_record_reloaded_immediately_before_change",
            "tool_execution_attempt_and_idempotent_requested_state", FinanceExecuteTransactionBehaviors.SingleAuthoritativeTransaction,
            FinanceExecuteRetryBehaviors.ReadBeforeRetry, "not_required_for_internal_reversible_state",
            "restore_the_previous_category_through_the_same_authoritative_command", "FinanceTransactionDto", 1,
            "versioned_finance_categorization_policy", false, ["transactionId", "category"]);
        yield return Contract(FinanceGuardedCommandToolIds.CategorizeTransactions,
            "IFinanceGuardedCommandService.CategorizeTransactionsAsync", FinancePermissions.Edit,
            "bounded_finance_transaction_items", "expected_category_per_item_rechecked_before_each_change",
            "request_idempotency_key_plus_idempotent_requested_state", FinanceExecuteTransactionBehaviors.PerItemAuthoritativeTransaction,
            FinanceExecuteRetryBehaviors.ReadBeforeRetry, "not_required_for_internal_reversible_state",
            "restore_each_previous_category_through_the_same_authoritative_command", "GuardedCategorizationBatchResultDto",
            FinanceGuardedCommandContract.MaximumCategorizationBatchSize, "versioned_finance_categorization_policy", true,
            ["idempotencyKey", "items"]);
        yield return Contract("approve_invoice", "IFinanceToolProvider.UpdateInvoiceApprovalStatusAsync",
            FinancePermissions.Approve, "finance_invoice_id", "owning_invoice_transition_rechecked_immediately_before_change",
            "tool_execution_attempt_plus_authoritative_transition", FinanceExecuteTransactionBehaviors.SingleAuthoritativeTransaction,
            FinanceExecuteRetryBehaviors.ReadBeforeRetry, "not_required_for_internal_approval_state",
            "use_the_owning_invoice_review_workflow_for_a_permitted_correction", "FinanceInvoiceDto", 1,
            "finance_approval_policy_and_invoice_amount", false, ["invoiceId"]);
        yield return Contract("post_paid_supplier_bill_expense", "IFinanceToolProvider.PostPaidSupplierBillExpenseAsync",
            FinancePermissions.AccountingAdmin, "supplier_bill_id", "paid_bill_eligibility_recomputed_immediately_before_posting",
            "owning_paid_bill_draft_action_receipt", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.ReconciliationBeforeRetry, "provider_ambiguity_uses_owning_reconciliation_state",
            "governed_reversal_or_provider_reconciliation_only", "PaidSupplierBillExpensePostingDto", 1,
            "authoritative_bill_amount_and_accounting_posting_policy", false, ["billId"]);
        yield return Contract(SupplierBillAccountingAgentToolIds.PostApproved, "ISupplierBillAccountingService.PostAsync",
            FinancePermissions.Approve, "supplier_bill_id", "exact_approved_accounting_version_and_source_evidence",
            "supplier_bill_and_approved_accounting_version", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_existing_supplier_bill_voucher",
            "use_the_authorized_accounting_reversal_workflow", "SupplierBillAccountingPostingResult", 1,
            "approved_accounting_entry_and_current_posting_policy", false, ["billId", "expectedVersion"]);
        yield return Contract(SupplierBillAccountingAgentToolIds.SubmitAccounting, "ISupplierBillAccountingService.SubmitAsync",
            FinancePermissions.Approve, "supplier_bill_id", "expected_accounting_version_and_verified_preview_hash",
            "versioned_supplier_bill_preview", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_existing_supplier_bill_approval",
            "update_the_accounting_entry_through_its_review_workflow", "SupplierBillAccountingSubmissionResult", 1,
            "validated_source_document_and_accounting_preview", false, ["billId", "expectedVersion", "expectedPreviewHash"]);
        yield return Contract(SupplierBillAccountingAgentToolIds.RequestPaymentProposal,
            "IFinanceSupplierPaymentProposalService.RequestAsync", FinancePermissions.Approve,
            "supplier_bill_id", "current_supplier_bill_payment_evidence_hash",
            "supplier_bill_payment_proposal_and_approval_receipt", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_payment_proposal_and_review_state",
            "review_or_replace_in_the_owning_payment_workflow", "result", 1,
            "authoritative_bill_payable_and_payment_policy", false, ["billId", "expectedPaymentHash"]);
        yield return Contract(SupplierBillIntakeAgentTools.ScanMailbox, "IMailboxConnectionService",
            FinancePermissions.Edit, "active_finance_mailbox", "current_mailbox_and_actor_permission",
            "durable_mailbox_scan_job", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_mailbox_scan_state",
            "check_the_current_mailbox_scan", "result", 1, "finance_mailbox", false, ["connectionId"]);
        foreach (var tool in new[] { SupplierBillIntakeAgentTools.ApplyBusinessReview, SupplierBillIntakeAgentTools.RequestFortnoxRegistration })
            yield return Contract(tool, "IFinanceBillInboxService", FinancePermissions.Approve,
                "finance_bill_inbox_item", "exact_inbox_review_hash_and_retained_source",
                "approval_bound_inbox_review_receipt", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
                FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_inbox_and_registration_state",
                "open_the_current_inbox_item", "result", 1, "supplier_invoice_inbox_policy", false,
                tool == SupplierBillIntakeAgentTools.ApplyBusinessReview
                    ? ["inboxItemId", "action", "rationale", "expectedReviewHash"]
                    : ["inboxItemId", "rationale", "expectedReviewHash"]);
        yield return Contract(SupplierBillIntakeAgentTools.ApplyFortnoxDraftAction, "IFinanceSupplierInvoiceDraftActionService",
            FinancePermissions.Approve, "supplier_bill_and_provider_draft", "provider_mode_connection_bill_and_source_hash",
            "durable_supplier_provider_action", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_supplier_provider_action_status",
            "reconcile_an_ambiguous_provider_outcome", "result", 1, "supplier_bill_fortnox_workflow", true,
            ["billId", "action", "expectedProviderReviewHash"]);
        yield return Contract(SupplierBillIntakeAgentTools.LinkSourcePdf, "IFinanceBillInboxService",
            FinancePermissions.Approve, "supplier_bill_and_retained_mailbox_attachment", "bill_review_hash_and_retained_attachment_sha256",
            "durable_company_source_document_link", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_exact_supplier_source_document",
            "review_source_link_and_document_scanning_state", "result", 1, "verified_mailbox_attachment_and_document_store", false,
            ["inboxItemId", "attachmentSnapshotId", "expectedSourceSha256", "expectedReviewHash"]);
        yield return Contract(FinanceCashOverviewAgentToolIds.CreateFollowUp, "IProactiveTaskCreationService.CreateAsync",
            FinancePermissions.Edit, "active_company_finance_obligation", "current_review_hash_and_retained_open_obligation",
            "tracked_task_origin", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_existing_finance_follow_up",
            "recheck_the_source_and_open_the_tracked_task", "result", 1, "finance_cash_report_and_work_task", false,
            ["recordId", "recordType", "expectedReviewHash"]);
        yield return Contract(FinanceCashOverviewAgentToolIds.UpdateFollowUp, "ICompanyTaskCommandService",
            FinancePermissions.Edit, "active_company_finance_follow_up", "current_task_timestamp_and_assignment_permission",
            "work_task_outcome", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_existing_finance_follow_up",
            "read_the_retained_task_outcome", "result", 1, "finance_work_task", false,
            ["taskId", "expectedUpdatedAt", "action"]);
        yield return Contract(FinanceIssueAgentToolIds.Track, "IProactiveTaskCreationService",
            FinancePermissions.Edit, "company_finance_issue_source", "recheck_current_source_evidence",
            "tracked_issue_source_and_review", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_existing_issue_task",
            "open_issue_follow_up", "result", 1, "finance_issue_source_and_work_task", false,
            ["kind", "sourceId", "expectedEvidenceHash"]);
        yield return Contract(FinanceIssueAgentToolIds.Update, "ICompanyTaskCommandService",
            FinancePermissions.Edit, "company_finance_issue_task", "expected_task_timestamp_and_current_source_state",
            "reviewed_issue_task_action", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_retained_issue_decision",
            "open_issue_follow_up", "result", 1, "finance_issue_source_and_work_task", false,
            ["taskId", "expectedEvidenceHash", "expectedUpdatedAt", "action"]);
        foreach (var tool in SupplierSubscriptionAgentToolIds.Commands)
            yield return Contract(tool, "ISupplierSubscriptionService.ApplyReviewedActionAsync",
                FinancePermissions.Approve, "supplier_subscription_and_exact_bill_evidence",
                "current_bill_match_and_receipt_fingerprint", "reviewed_subscription_match_receipt",
                FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction, FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt,
                "read_existing_subscription_match_receipt", "open_the_current_subscription", "result", 1,
                "supplier_subscription_match_and_document_evidence", false,
                tool == SupplierSubscriptionAgentToolIds.ConfirmBillMatch
                    ? ["billId", "subscriptionId", "matchId", "expectedEvidenceHash"]
                    : ["billId", "subscriptionId", "documentId", "expectedEvidenceHash"]);
        foreach (var (tool, service, permission, fields) in new (string, string, string, string[])[]
        {
            (FinanceTransactionsAgentToolIds.DecideImportConflict, "IBankStatementImportJobService", FinancePermissions.Edit,
                ["jobId", "rowId", "expectedVersion", "decision", "reason"]),
            (FinanceTransactionsAgentToolIds.ProposeReconciliation, "IAdvancedReconciliationCommandService", FinancePermissions.Edit,
                ["reference", "counterparty", "currency", "nodes", "edges", "expectedEvidenceHash"]),
            (FinanceTransactionsAgentToolIds.ApplyReconciliation, "IAdvancedReconciliationCommandService", FinancePermissions.Approve,
                ["groupId", "expectedVersion", "expectedRuleVersion", "reason"])
        })
            yield return Contract(tool, service, permission, "company_import_or_reconciliation_evidence",
                "current_source_versions_and_reviewed_reconciliation_policy", "owning_import_or_reconciliation_receipt",
                FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction, FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt,
                "read_existing_import_or_reconciliation_result", "open_the_current_finance_record", "transactions", 20,
                "import_and_reconciliation_evidence", false, fields);
        foreach (var (tool, service, permission, fields) in new (string, string, string, string[])[]
        {
            (FinancePaymentsAgentTools.PrepareBatch, "IPaymentBatchService", FinancePermissions.Edit,
                ["plannedExecutionDate", "obligations", "name", "expectedReviewHash"]),
            (FinancePaymentsAgentTools.SubmitBatchReview, "IPaymentBatchService", FinancePermissions.Edit,
                ["batchId", "expectedVersion", "expectedReviewHash"]),
            (FinancePaymentsAgentTools.MatchConfirmedSettlement, "IPaymentBatchExecutionService", FinancePermissions.Approve,
                ["batchId", "executionId", "expectedExecutionVersion", "bankTransactionId", "expectedBankSourceVersion", "expectedReviewHash"])
        })
            yield return Contract(tool, service, permission, "company_batch_or_confirmed_payment_evidence",
                "current_payment_policy_versions_and_evidence_hash", "owning_payment_batch_receipt",
                FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction, FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt,
                "read_existing_batch_or_settlement_result", "open_the_recorded_payment_batch", "result", 20,
                "payment_batch_and_bank_settlement_evidence", false, fields);
        yield return Contract(VirtualCompany.Application.Reporting.ReportAgentToolIds.Generate, "IReportingService.GenerateAsync",
            FinancePermissions.View, "report_key_and_parameters", "catalog_and_parameter_policy_rechecked_on_generation",
            "retained_report_run_generation_receipt", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_saved_report_run_state",
            "retain_the_report_run_and_open_the_current_result", "report", 1,
            "report_provider_access_and_source_policy", false, ["reportKey", "parameters"]);
        foreach (var tool in VirtualCompany.Application.Reporting.ReportAgentToolIds.ScheduleWrites)
            yield return Contract(tool, "IReportingService", FinancePermissions.View,
                "report_schedule_owner_and_definition", "owner_sensitive_report_access_and_schedule_version",
                "approval_bound_schedule_receipt", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
                FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_current_report_schedule",
                "resume_from_the_existing_report_schedule", "report", 1, "reporting_engine", false,
                tool == VirtualCompany.Application.Reporting.ReportAgentToolIds.CreateSchedule
                    ? ["name", "reportKeys", "timeZoneId", "hour", "minute", "businessDays", "periodPolicy", "frequency"]
                    : ["scheduleId", "expectedVersion"]);
        foreach (var (tool, service, fields) in new (string, string, string[])[]
        {
            (CustomerInvoiceWorkflowAgentTools.ManageSchedule, "ICustomerInvoiceScheduleService", ["scheduleId", "expectedVersion", "action"]),
            (CustomerInvoiceWorkflowAgentTools.UpdateCollectionCase, "ICustomerCollectionsService", ["invoiceId", "expectedVersion", "action"]),
            (CustomerInvoiceWorkflowAgentTools.SendReminder, "ICustomerCollectionsService", ["invoiceId", "reminderDraftId", "expectedVersion", "expectedSourceHash"]),
            (CustomerInvoiceWorkflowAgentTools.ExecuteCorrection, "ICustomerInvoiceCorrectionService", ["correctionId", "expectedVersion", "expectedSourceHash"]),
            (CustomerInvoiceWorkflowAgentTools.ApplyAllocation, "IFinancePaymentCommandService", ["invoiceId", "paymentId", "amount", "expectedSourceHash"])
        })
            yield return Contract(tool, service, FinancePermissions.AccountingAdmin,
                "company_customer_receivables_target", "exact_retained_version_or_source_hash", "approval_bound_receivables_receipt",
                FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction, FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt,
                "read_the_original_receivables_record", "recheck_the_current_receivables_state", "result", 1,
                "customer_receivables_policy", tool == CustomerInvoiceWorkflowAgentTools.SendReminder, fields);
        yield return Contract(CustomerInvoiceWorkflowAgentTools.SubmitDraft, "ICustomerInvoiceDraftService.SubmitAsync",
            FinancePermissions.AccountingAdmin, "customer_invoice_draft", "current_draft_version_and_result_hash",
            "customer_invoice_draft_submission_receipt", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_draft_approval_state",
            "update_the_source_draft_and_submit_the_current_version", "result", 1,
            "customer_invoice_draft_readiness_policy", false, ["draftId", "expectedVersion", "expectedResultHash"]);
        yield return Contract(CustomerInvoiceWorkflowAgentTools.IssueDraft, "ICustomerInvoiceDraftService.IssueAsync",
            FinancePermissions.AccountingAdmin, "approved_customer_invoice_draft", "current_approved_draft_version_and_result_hash",
            "versioned_native_invoice_issuance_receipt", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_the_issued_invoice_and_voucher",
            "use_customer_invoice_correction_policy", "result", 1,
            "customer_invoice_issue_and_posting_policy", false,
            ["draftId", "expectedVersion", "expectedResultHash", "seriesId", "fiscalPeriodId", "accountingDate", "voucherSeriesCode"]);
        yield return Contract(CustomerInvoiceWorkflowAgentTools.PrepareDocument, "ICustomerInvoiceDeliveryService.RequestRenderAsync",
            FinancePermissions.AccountingAdmin, "issued_customer_invoice", "immutable_invoice_snapshot",
            "artifact_by_snapshot_locale_and_template", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_current_invoice_artifact_status",
            "view_or_regenerate_through_the_invoice_workflow", "result", 1,
            "customer_invoice_render_policy", false, ["invoiceId", "locale", "templateVersion"]);
        yield return Contract(CustomerInvoiceWorkflowAgentTools.RequestDelivery, "ICustomerInvoiceDeliveryService.RequestPreferredDeliveryAsync",
            FinancePermissions.AccountingAdmin, "issued_customer_invoice_artifact", "exact_invoice_and_artifact_snapshot",
            "approved_delivery_payload_and_owning_delivery_receipt", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.ReconciliationBeforeRetry, "read_delivery_attempt_and_provider_state",
            "resolve_ambiguous_delivery_in_the_owning_workflow", "result", 1,
            "customer_invoice_delivery_and_provider_policy", false, ["invoiceId", "artifactId", "expectedSnapshotHash", "channel", "reason"]);
        yield return Contract(CustomerInvoiceWorkflowAgentTools.RequestCorrection, "ICustomerInvoiceCorrectionService.ProposeAsync",
            FinancePermissions.AccountingAdmin, "customer_invoice_correction", "current_correction_policy_source_hash",
            "normalized_correction_payload_and_owning_proposal_receipt", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "read_payment_correction_approval",
            "review_and_correct_through_the_customer_invoice_workflow", "result", 1, "customer_invoice_correction_policy", false,
            ["invoiceId", "correctionType", "currency", "amount", "reason", "evidenceReference", "expectedSourceHash"]);
        yield return Contract(FinanceAccountingDraftAgentToolIds.SubmitForApproval,
            "IFinanceAccountingDraftAgentService.ExecuteAsync", FinancePermissions.AccountingAdmin,
            "accounting_draft_id", "expected_draft_version_and_proposal_hash",
            "business_idempotency_key_and_owning_submission_receipt", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
            FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt, "approval_workflow_state_is_authoritative",
            "withdraw_or_supersede_in_the_owning_draft_workflow", "accountingDraftSubmission", 1,
            "draft_control_totals_and_materiality_policy", false,
            ["draftId", "expectedVersion", "expectedPayloadHash", "idempotencyKey", "reviewed"]);

        foreach (var tool in FinanceOperationalProposalAgentToolIds.ExecuteTools)
        {
            var idempotency = tool == FinanceOperationalProposalAgentToolIds.RequestEvidence
                ? "proposal_hash_scoped_proactive_task_deduplication"
                : "business_idempotency_key_and_owning_workflow_receipt";
            yield return Contract(tool, "IFinanceOperationalProposalAgentService.ExecuteAsync",
                FinancePermissions.AccountingAdmin, "typed_operational_proposal_target",
                "expected_target_version_and_proposal_hash", idempotency,
                FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction, FinanceExecuteRetryBehaviors.OwningIdempotencyReceipt,
                "owning_workflow_exposes_failure_and_recovery_state", "cancel_or_correct_through_the_owning_workflow",
                "proposalExecution", 1, "owning_materiality_and_segregation_policy", false,
                tool == FinanceOperationalProposalAgentToolIds.SubmitForApproval
                    ? ["proposalKind", "targetId", "expectedVersion", "expectedProposalHash", "idempotencyKey", "reviewed"]
                    : tool == FinanceOperationalProposalAgentToolIds.AssignCloseTask
                        ? ["closeInstanceId", "closeTaskId", "ownerUserId", "expectedVersion", "expectedProposalHash", "idempotencyKey", "reviewed"]
                        : tool == FinanceOperationalProposalAgentToolIds.RequestEvidence
                            ? ["scopeType", "targetId", "title", "description", "expectedProposalHash", "reviewed"]
                            : ["fiscalPeriodId", "expectedProposalHash", "idempotencyKey", "reviewed"]);
        }

        foreach (var tool in AccountingProviderSwitchAgentToolIds.ExecuteTools)
        {
            IReadOnlyList<string> required = tool switch
            {
                AccountingProviderSwitchAgentToolIds.StartPreparation or
                    AccountingProviderSwitchAgentToolIds.RequestPlanApproval =>
                    ["switchId", "expectedSwitchVersion", "idempotencyKey", "planId"],
                AccountingProviderSwitchAgentToolIds.ApplyApprovedMapping =>
                    ["switchId", "expectedSwitchVersion", "idempotencyKey", "stagedRecordId", "mappingDecisionId", "expectedRecordVersion", "disposition"],
                AccountingProviderSwitchAgentToolIds.CreateFollowUpTask =>
                    ["switchId", "expectedSwitchVersion", "idempotencyKey", "title", "description", "priority"],
                AccountingProviderSwitchAgentToolIds.StartApprovedFreeze or
                    AccountingProviderSwitchAgentToolIds.RequestActivationApproval or
                    AccountingProviderSwitchAgentToolIds.ResumeRecovery =>
                    ["switchId", "expectedSwitchVersion", "idempotencyKey", "cutoverExecutionId", "expectedExecutionVersion"],
                _ => ["switchId", "expectedSwitchVersion", "idempotencyKey"]
            };
            yield return Contract(tool, "IAccountingProviderSwitchAgentService", FinancePermissions.ManageIntegrations,
                "accounting_provider_switch_id", "expected_switch_version_plus_command_specific_target_version",
                "business_idempotency_key_and_migration_operation_receipt", FinanceExecuteTransactionBehaviors.OwningWorkflowTransaction,
                FinanceExecuteRetryBehaviors.ReconciliationBeforeRetry, "ambiguous_provider_outcomes_block_until_reconciled",
                "resume_only_from_the_current_classified_recovery_action", "AccountingProviderSwitchAgentCommandResultDto", 1,
                "migration_integrity_and_approval_policy", false, required);
        }
    }

    private static FinanceExecuteToolReadinessContract Contract(
        string toolName, string owner, string permission, string target, string version, string idempotency,
        string transaction, string retry, string reconciliation, string recovery, string afterState, int maxBatch,
        string materiality, bool perItem, IReadOnlyList<string> requiredFields)
    {
        var risk = FinanceToolRiskPolicyCatalog.GetRequired(toolName);
        return new(toolName, FinanceGuardedCommandContract.Version, owner, permission, risk.RiskTier,
            risk.Reversibility, risk.DefaultApprovalBehavior, target, version, idempotency, transaction,
            risk.ExternalSideEffectClassification, retry, reconciliation,
            "agent_execution_attempt_plus_authoritative_owner_audit_with_correlation", recovery, afterState,
            maxBatch, materiality, perItem, requiredFields);
    }
}

public sealed record GuardedTransactionCategorizationItem(
    Guid TransactionId,
    string ExpectedCategory,
    string Category);

public sealed record CategorizeTransactionsGuardedCommand(
    Guid CompanyId,
    Guid ActorUserId,
    Guid AgentId,
    string IdempotencyKey,
    IReadOnlyList<GuardedTransactionCategorizationItem> Items,
    string CorrelationId);

public sealed record GuardedCategorizationItemDecisionDto(
    int Index,
    Guid TransactionId,
    string ExpectedCategory,
    string RequestedCategory,
    string? ActualCategory,
    decimal? AbsoluteAmount,
    string? Currency,
    string Outcome,
    string ReasonCode,
    string Explanation,
    bool Mutated,
    FinanceTransactionDto? AfterState);

public sealed record GuardedCategorizationBatchResultDto(
    string ContractVersion,
    string IdempotencyKey,
    int RequestedCount,
    int EligibleCount,
    int MutatedCount,
    int RejectedCount,
    decimal AbsoluteAmountExposure,
    IReadOnlyList<GuardedCategorizationItemDecisionDto> Items,
    bool PartiallyApplied,
    string Summary);

public interface IFinanceGuardedCommandService
{
    Task<GuardedCategorizationBatchResultDto> CategorizeTransactionsAsync(
        CategorizeTransactionsGuardedCommand command,
        CancellationToken cancellationToken);
}
