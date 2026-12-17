namespace VirtualCompany.Application.Finance;

public static class CustomerInvoiceWorkflowAgentTools
{
    public const string ReadDraft = "finance.customer_invoices.read_draft";
    public const string ReadInvoice = "finance.customer_invoices.read_workflow";
    public const string ReadDelivery = "finance.customer_invoices.read_delivery";
    public const string PrepareDraft = "finance.customer_invoices.prepare_draft";
    public const string PrepareReminder = "finance.customer_invoices.prepare_reminder";
    public const string ProposeAllocation = "finance.customer_invoices.propose_allocation";
    public const string ReviewCorrection = "finance.customer_invoices.review_correction";
    public const string RequestCorrection = "finance.customer_invoices.request_correction";
    public const string SubmitDraft = "finance.customer_invoices.submit_draft";
    public const string IssueDraft = "finance.customer_invoices.issue_draft";
    public const string PrepareDocument = "finance.customer_invoices.prepare_document";
    public const string RequestDelivery = "finance.customer_invoices.request_delivery";
    public const string ListSchedules = "finance.customer_invoices.list_schedules";
    public const string ReadSchedule = "finance.customer_invoices.read_schedule";
    public const string PrepareSchedule = "finance.customer_invoices.prepare_schedule";
    public const string ManageSchedule = "finance.customer_invoices.manage_schedule";
    public const string ReadCollectionCase = "finance.customer_invoices.read_collection_case";
    public const string UpdateCollectionCase = "finance.customer_invoices.update_collection_case";
    public const string ReadReminder = "finance.customer_invoices.read_reminder";
    public const string SendReminder = "finance.customer_invoices.send_reminder";
    public const string ReadCorrection = "finance.customer_invoices.read_correction";
    public const string ExecuteCorrection = "finance.customer_invoices.execute_correction";
    public const string ReadAllocation = "finance.customer_invoices.read_allocation";
    public const string ApplyAllocation = "finance.customer_invoices.apply_allocation";

    public static IReadOnlyList<string> Reads { get; } =
        [ReadDraft, ReadInvoice, ReadDelivery, ListSchedules, ReadSchedule, ReadCollectionCase, ReadReminder, ReadCorrection, ReadAllocation];
    public static IReadOnlyList<string> Recommendations { get; } =
        [PrepareDraft, PrepareReminder, ProposeAllocation, ReviewCorrection, PrepareSchedule];
    public static IReadOnlyList<string> Commands { get; } =
        [SubmitDraft, IssueDraft, PrepareDocument, RequestDelivery, RequestCorrection, ManageSchedule, UpdateCollectionCase,
         SendReminder, ExecuteCorrection, ApplyAllocation];
    public static bool Contains(string toolName) =>
        Reads.Contains(toolName) || Recommendations.Contains(toolName) || Commands.Contains(toolName);
}
