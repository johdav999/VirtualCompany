using VirtualCompany.Domain.Enums;
using VirtualCompany.Domain.Events;

namespace VirtualCompany.Application.Companies;

public static class CompanyOutboxTopics
{
    public const string TestCompanyPopulationRequested = "company.test_population.requested";
    public const string TestCompanySupplierBillRequested = "company.test_supplier_bill.requested";
    public const string InvitationCreated = "company.invitation.created";
    public const string InvitationDeliveryRequested = "company.invitation.delivery_requested";
    public const string InvitationResent = "company.invitation.resent";
    public const string InvitationRevoked = "company.invitation.revoked";
    public const string InvitationAccepted = "company.invitation.accepted";
    public const string MembershipRoleChanged = "company.membership.role_changed";
    public const string NotificationDeliveryRequested = "company.notification.delivery_requested";
    public const string BriefingCadenceDeliveryRequested = "company.briefing.cadence_delivery_requested";
    public const string SupportMemoryUpdateRequested = "support.memory.update_requested";
    public const string SupportReplyDeliveryRequested = "support.reply.delivery_requested";
    public const string CustomerInvoiceRenderRequested = "finance.customer_invoice.render_requested";
    public const string CustomerInvoiceEmailDeliveryRequested = "finance.customer_invoice.email_delivery_requested";
    public const string CustomerInvoiceElectronicDeliveryRequested = "finance.customer_invoice.electronic_delivery_requested";
    public const string CustomerInvoiceElectronicReconciliationRequested = "finance.customer_invoice.electronic_reconciliation_requested";
    public const string CustomerReminderEmailDeliveryRequested = "finance.customer_reminder.email_delivery_requested";
    public const string PaymentBatchSubmissionRequested = "finance.payment_batch.submission_requested";
    public const string PaymentBatchStatusPollRequested = "finance.payment_batch.status_poll_requested";
    public const string PaymentBatchCancellationRequested = "finance.payment_batch.cancellation_requested";
    public const string PaymentRemittanceDeliveryRequested = "finance.payment_remittance.delivery_requested";
    public const string SalesMeetingInvitationDeliveryRequested = "sales.meeting_invitation.delivery_requested";
    public const string SalesMeetingChangeDeliveryRequested = "sales.meeting_change.delivery_requested";
    public const string SalesMeetingConfirmationDeliveryRequested = "sales.meeting_confirmation.delivery_requested";
    public const string SalesMeetingTranscriptIngestionRequested = "sales.meeting_transcript.ingestion_requested";
    public const string SalesMeetingCustomerMinutesDeliveryRequested = "sales.meeting_customer_minutes.delivery_requested";
    public const string SalesBrowserRoomWorkRequested = "sales.browser_room.work";
    public const string TeamsCallControlRequested = "sales.teams_call.control_requested";
    public const string TeamsCallCallbackProcessingRequested = "sales.teams_call.callback_processing_requested";
    public const string AgentScheduledTriggerExecutionRequested = "company.agent_scheduled_trigger.execution_requested";
    public const string GuidedResearchContinuationRequested = "guided_work.research_continuation_requested";
    public const string OnboardingDocumentGenerationRequested = "company.onboarding_document_generation_requested";
    public const string TaskCreated = SupportedPlatformEventTypeRegistry.TaskCreated;
    public const string TaskUpdated = SupportedPlatformEventTypeRegistry.TaskUpdated;
    public const string DocumentUploaded = SupportedPlatformEventTypeRegistry.DocumentUploaded;
    public const string DocumentPublicationDeliveryRequested = "documents.publication.delivery_requested";
    public const string WorkflowStateChanged = SupportedPlatformEventTypeRegistry.WorkflowStateChanged;
    public const string ApprovalUpdated = SupportedPlatformEventTypeRegistry.ApprovalUpdated;
    public const string AgentStatusUpdated = SupportedPlatformEventTypeRegistry.AgentStatusUpdated;
    public const string FinanceTransactionCreated = SupportedPlatformEventTypeRegistry.FinanceTransactionCreated;
    public const string FinanceInvoiceCreated = SupportedPlatformEventTypeRegistry.FinanceInvoiceCreated;
    public const string FinanceBillCreated = SupportedPlatformEventTypeRegistry.FinanceBillCreated;
    public const string FinancePaymentCreated = SupportedPlatformEventTypeRegistry.FinancePaymentCreated;
    public const string FinanceSimulationDayAdvanced = SupportedPlatformEventTypeRegistry.FinanceSimulationDayAdvanced;
    public const string FinanceThresholdBreached = SupportedPlatformEventTypeRegistry.FinanceThresholdBreached;
    public const string FinanceUncategorizedTransactionDetected = SupportedPlatformEventTypeRegistry.FinanceUncategorizedTransactionDetected;
    public const string FinanceOverdueReceivableDetected = SupportedPlatformEventTypeRegistry.FinanceOverdueReceivableDetected;
    public const string FinanceCashEvidenceStale = SupportedPlatformEventTypeRegistry.FinanceCashEvidenceStale;
    public const string FinanceCloseBlockerChanged = SupportedPlatformEventTypeRegistry.FinanceCloseBlockerChanged;
    public const string FinanceReconciliationFailed = SupportedPlatformEventTypeRegistry.FinanceReconciliationFailed;
    public const string FinanceImportFailed = SupportedPlatformEventTypeRegistry.FinanceImportFailed;
    public const string FinanceComplianceObligationExpiring = SupportedPlatformEventTypeRegistry.FinanceComplianceObligationExpiring;
    public const string FinanceBackgroundWorkCompleted = SupportedPlatformEventTypeRegistry.FinanceBackgroundWorkCompleted;
    public const string SalesEmailReceived = SupportedPlatformEventTypeRegistry.SalesEmailReceived;
    public const string SalesLeadDetected = SupportedPlatformEventTypeRegistry.SalesLeadDetected;
    public const string SalesLeadQualified = SupportedPlatformEventTypeRegistry.SalesLeadQualified;
    public const string SalesDealWon = SupportedPlatformEventTypeRegistry.SalesDealWon;
    public const string SalesDealCreated = SupportedPlatformEventTypeRegistry.SalesDealCreated;
}

public sealed record CompanyInvitationDeliveryRequestedMessage(
    Guid InvitationId,
    Guid CompanyId,
    string CompanyName,
    string Email,
    CompanyMembershipRole Role,
    string AcceptanceToken,
    DateTime ExpiresAtUtc,
    Guid InvitedByUserId,
    string? CorrelationId);

public sealed record NotificationDeliveryRequestedMessage(
    Guid CompanyId,
    string NotificationType,
    string Priority,
    string Title,
    string Body,
    string RelatedEntityType,
    Guid? RelatedEntityId,
    string? ActionUrl,
    Guid? RecipientUserId,
    string? RecipientRole,
    Guid? BriefingId,
    string? MetadataJson,
    string DedupeKey,
    string? CorrelationId);

public sealed record SupportMemoryUpdateRequestedMessage(Guid CompanyId, Guid SupportCaseId, Guid JobId, string EventKey, string? CorrelationId);

public sealed record GuidedResearchContinuationRequestedMessage(
    Guid CompanyId, Guid SessionId, Guid AgentId, Guid UserMessageId, Guid ClientRequestId,
    string ArtifactType, string SchemaVersion, string Query, string IdempotencyKey, string? CorrelationId);

public sealed record OnboardingDocumentGenerationRequestedMessage(
    Guid CompanyId,Guid SessionId,Guid RequestedByUserId,string DocumentKey,string Title,string FileName,
    string Markdown,string ContentHash,string SchemaVersion,string? CorrelationId);

public interface ICompanyOnboardingDocumentGenerationService
{
    Task ProcessAsync(OnboardingDocumentGenerationRequestedMessage request,CancellationToken cancellationToken);
}

public sealed record SupportReplyDeliveryRequestedMessage(
    Guid CompanyId,
    Guid SupportCaseId,
    Guid DraftId,
    Guid RequestedByUserId,
    bool Autonomous,
    bool ResolveAfterSend,
    Guid? MailboxConnectionId,
    string ToEmail,
    string? ToDisplayName,
    string Subject,
    string OriginalMessageId,
    string? ProviderThreadId,
    string? InternetMessageId,
    string IdempotencyKey,
    string? CorrelationId);

public sealed record CustomerInvoiceRenderRequestedMessage(Guid CompanyId, Guid ArtifactId, string? CorrelationId);
public sealed record CustomerInvoiceEmailDeliveryRequestedMessage(Guid CompanyId, Guid DeliveryId, string? CorrelationId);
public sealed record CustomerInvoiceElectronicDeliveryRequestedMessage(Guid CompanyId, Guid DeliveryId, string ProviderKey, string? CorrelationId);
public sealed record CustomerInvoiceElectronicReconciliationRequestedMessage(Guid CompanyId, Guid DeliveryId, string ProviderKey, string? CorrelationId);
public sealed record CustomerReminderEmailDeliveryRequestedMessage(Guid CompanyId, Guid DeliveryId, string? CorrelationId);

public sealed record CompanyInvitationSendResult(string? ProviderMessageId);

public interface ICompanyOutboxEnqueuer
{
    void Enqueue(
        Guid companyId,
        string topic,
        object payload,
        string? correlationId = null,
        DateTime? availableAtUtc = null,
        string? idempotencyKey = null,
        string? messageType = null,
        string? causationId = null,
        IReadOnlyDictionary<string, string?>? headers = null);
}

public interface ICompanyInvitationDeliveryDispatcher
{
    Task DispatchAsync(CompanyInvitationDeliveryRequestedMessage message, CancellationToken cancellationToken);
}

public interface ICompanyNotificationDispatcher
{
    Task DispatchAsync(NotificationDeliveryRequestedMessage message, CancellationToken cancellationToken);
}

public interface ICompanyInvitationSender
{
    Task<CompanyInvitationSendResult> SendAsync(CompanyInvitationDeliveryRequestedMessage invitation, CancellationToken cancellationToken);
}

public interface ISupportReplyDeliveryDispatcher
{
    Task DispatchAsync(SupportReplyDeliveryRequestedMessage message, CancellationToken cancellationToken);
}
