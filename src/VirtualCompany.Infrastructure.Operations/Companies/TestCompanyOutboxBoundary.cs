using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Chat;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Events;

namespace VirtualCompany.Infrastructure.Companies;

internal static class TestCompanyOutboxBoundary
{
    public static TestCompanyActionKind Classify(string topic) => topic switch
    {
        CompanyOutboxTopics.PaymentBatchSubmissionRequested or CompanyOutboxTopics.PaymentBatchStatusPollRequested or
        CompanyOutboxTopics.PaymentBatchCancellationRequested => TestCompanyActionKind.SimulatedPaymentDispatch,
        CompanyOutboxTopics.PaymentRemittanceDeliveryRequested or CompanyOutboxTopics.CustomerInvoiceEmailDeliveryRequested or
        CompanyOutboxTopics.CustomerReminderEmailDeliveryRequested or
        AgentMailboxEmailTools.DeliveryRequested or
        CompanyOutboxTopics.SupportReplyDeliveryRequested or
        CompanyOutboxTopics.SalesMeetingCustomerMinutesDeliveryRequested => TestCompanyActionKind.EmailDispatch,
        VirtualCompany.Application.Finance.TestCompanyAccountingRequestedMessage.Topic or ApprovedSupplierBillPosting.Topic or
        VirtualCompany.Application.Finance.TestCompanyCustomerScenarioRequestedMessage.Topic or
        "company.test_customer_invoice.requested" or CompanyOutboxTopics.TestCompanyPopulationRequested or CompanyOutboxTopics.TestCompanySupplierBillRequested or
        CompanyOutboxTopics.CustomerInvoiceRenderRequested or CompanyOutboxTopics.NotificationDeliveryRequested or
        CompanyOutboxTopics.SupportMemoryUpdateRequested or CompanyOutboxTopics.SalesMeetingTranscriptIngestionRequested or
        CompanyOutboxTopics.AgentScheduledTriggerExecutionRequested or CompanyOutboxTopics.GuidedResearchContinuationRequested or
        SharedAgentChatReplyRequested.Topic or LegacyAgentChatActivityNarrationRequested.Topic or
        VirtualCompany.Application.Documents.ClassifyOnboardingDocument.Topic or CompanyOutboxTopics.OnboardingDocumentGenerationRequested or ReviewedTaskPolicyMessage.Topic or
        CompanyOutboxTopics.TaskCreated or CompanyOutboxTopics.TaskUpdated or CompanyOutboxTopics.DocumentUploaded or
        CompanyOutboxTopics.WorkflowStateChanged or CompanyOutboxTopics.ApprovalUpdated or CompanyOutboxTopics.AgentStatusUpdated or
        CompanyOutboxTopics.FinanceTransactionCreated or CompanyOutboxTopics.FinanceInvoiceCreated or CompanyOutboxTopics.FinanceBillCreated or
        CompanyOutboxTopics.FinancePaymentCreated or CompanyOutboxTopics.FinanceSimulationDayAdvanced or CompanyOutboxTopics.FinanceThresholdBreached or
        CompanyOutboxTopics.FinanceUncategorizedTransactionDetected or CompanyOutboxTopics.FinanceOverdueReceivableDetected or
        CompanyOutboxTopics.FinanceCashEvidenceStale or CompanyOutboxTopics.FinanceCloseBlockerChanged or
        CompanyOutboxTopics.FinanceReconciliationFailed or CompanyOutboxTopics.FinanceImportFailed or
        CompanyOutboxTopics.FinanceComplianceObligationExpiring or CompanyOutboxTopics.FinanceBackgroundWorkCompleted or
        CompanyOutboxTopics.SalesEmailReceived or CompanyOutboxTopics.SalesLeadDetected or CompanyOutboxTopics.SalesLeadQualified or
        CompanyOutboxTopics.SalesDealWon or CompanyOutboxTopics.SalesDealCreated or
        CompanyOutboxTopics.InvitationCreated or CompanyOutboxTopics.InvitationResent or CompanyOutboxTopics.InvitationRevoked or
        CompanyOutboxTopics.InvitationAccepted or CompanyOutboxTopics.MembershipRoleChanged => TestCompanyActionKind.InternalWorkflow,
        _ => TestCompanyActionKind.UnsupportedExternal
    };
}
