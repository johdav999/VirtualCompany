using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using static VirtualCompany.Application.Finance.CustomerInvoiceWorkflowAgentTools;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class InternalCompanyToolContract
{
    private readonly ICustomerInvoiceScheduleService? _customerInvoiceSchedules;
    private readonly IFinancePaymentCommandService? _customerInvoicePaymentWrites;

    private async Task<InternalToolExecutionResponse?> ExecuteCustomerReceivablesAsync(
        InternalToolExecutionRequest request, CancellationToken ct)
    {
        var company = request.CompanyId;
        var payload = request.Payload;
        var actor = request.ActorUserId.GetValueOrDefault();
        var key = FinanceApprovalContinuationBinding.BuildCustomerInvoiceWorkflowKey(payload);
        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        string Text(string en, string sv) => swedish ? sv : en;
        Guid Id(string name) => ReadGuid(payload, name) is Guid id && id != Guid.Empty
            ? id : throw new ArgumentException(name);
        string Value(string name) => ReadString(payload, name) is { Length: > 0 } value
            ? value : throw new ArgumentException(name);
        decimal Amount() => ReadDecimal(payload, "amount") is > 0 and var amount && amount == decimal.Round(amount, 2)
            ? amount : throw new ArgumentException("amount");
        long Version() => ReadLong(payload, "expectedVersion") is > 0 and var version ? version : throw new ArgumentException("expectedVersion");
        DateOnly Date(string name) => DateOnly.ParseExact(Value(name), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        string InvoicePath(Guid id) => $"/finance/invoices/{id:D}?companyId={company:D}";
        string ApprovalPath(Guid id) => $"/approvals?companyId={company:D}&approvalId={id:D}";
        var schedulesPath = $"/finance/receivables?companyId={company:D}&view=recurring";
        string SchedulePath(Guid id) => $"{schedulesPath}&scheduleId={id:D}";

        InternalToolExecutionResponse Result(string en, string sv, object data, string path,
            Guid? recordId = null, string? recordType = null)
        {
            var result = JsonSerializer.SerializeToNode(data, CustomerInvoiceJson)!.AsObject();
            result["path"] = path;
            if (recordId is Guid id)
                result["items"] = new JsonArray(new JsonObject { ["recordId"] = id.ToString("D"), ["recordType"] = recordType });
            return InternalToolExecutionResponse.Succeeded(Text(en, sv), new() { ["result"] = result },
                Metadata(request, "customer_invoice_workflow"));
        }

        InternalToolExecutionResponse NotFound() => Failed("customer_receivables_record_unavailable", Text(
            "The requested record is unavailable in this company.", "Den begärda posten är inte tillgänglig i det här företaget."));
        InternalToolExecutionResponse Changed() => Failed("customer_receivables_evidence_changed", Text(
            "The reviewed details changed. Open the current record and review it again.",
            "De granskade uppgifterna ändrades. Öppna den aktuella posten och granska den igen."));

        switch (request.ToolName)
        {
            case ListSchedules when _customerInvoiceSchedules is not null:
            {
                var schedules = await _customerInvoiceSchedules.ListAsync(new(company,
                    ReadString(payload, "status"), ReadGuid(payload, "customerId"), Take: 25), ct);
                return Result("Recurring billing schedules were read.", "Återkommande faktureringsscheman har lästs.",
                    new { Schedules = schedules }, schedulesPath);
            }
            case ReadSchedule when _customerInvoiceSchedules is not null:
            {
                var schedule = await _customerInvoiceSchedules.GetAsync(new(company, Id("scheduleId")), ct);
                var preview = await _customerInvoiceSchedules.PreviewAsync(new(company, schedule.Id, 3), ct);
                var approvalPath = schedule.Approval is { IsCurrent: true, Status: "pending" } approval
                    ? ApprovalPath(approval.Id) : null;
                return Result("The schedule and upcoming billing dates were read.",
                    "Schemat och kommande faktureringsdatum har lästs.", new { Schedule = schedule, Preview = preview, ApprovalPath = approvalPath },
                    SchedulePath(schedule.Id),
                    schedule.Id, "customer_invoice_schedule");
            }
            case PrepareSchedule when _customerInvoiceSchedules is not null:
            {
                if (payload.GetValueOrDefault("schedule") is not JsonObject input ||
                    input.Deserialize<CustomerInvoiceScheduleInput>(CustomerInvoiceJson) is not
                        { Lines.Count: > 0 and <= 25, EvidenceDocumentIds.Count: <= 20 } template ||
                    template.Lines.Any(line => line is null || line.TaxEvidence is null))
                    throw new ArgumentException("schedule");
                template = template with { AutoIssueEnabled = false };
                CustomerInvoiceScheduleDto schedule;
                if (ReadGuid(payload, "scheduleId") is Guid scheduleId)
                {
                    var version = Version();
                    var current = await _customerInvoiceSchedules.GetAsync(new(company, scheduleId), ct);
                    if (current.Version != version) return Changed();
                    if (current.Status != CustomerInvoiceScheduleStatuses.Draft)
                        return Failed(CustomerInvoiceScheduleReasonCodes.NotEditable, Text(
                            "Open the recurring workspace to review this schedule. Laura can edit draft schedules.",
                            "Öppna arbetsytan för återkommande fakturering för att granska schemat. Laura kan redigera utkast."));
                    schedule = await _customerInvoiceSchedules.UpdateAsync(new(company, scheduleId, version, template,
                        key, actor, request.CorrelationId), ct);
                }
                else
                {
                    if (payload.ContainsKey("scheduleId") || payload.ContainsKey("expectedVersion"))
                        throw new ArgumentException("scheduleId and expectedVersion");
                    schedule = await _customerInvoiceSchedules.CreateAsync(new(company, template, key, actor, request.CorrelationId), ct);
                }
                return Result("The recurring billing draft was saved for review.", "Det återkommande faktureringsutkastet sparades för granskning.",
                    new { Schedule = schedule }, SchedulePath(schedule.Id), schedule.Id, "customer_invoice_schedule");
            }
            case ManageSchedule when _customerInvoiceSchedules is not null:
            {
                var id = Id("scheduleId");
                var version = Version();
                var operation = Value("action");
                if (operation == "submit")
                {
                    var submission = await _customerInvoiceSchedules.SubmitAsync(new(company, id, version, key, actor, request.CorrelationId), ct);
                    return Result("The recurring billing schedule was submitted for review.",
                        "Det återkommande faktureringsschemat skickades för granskning.",
                        new { Submission = submission }, ApprovalPath(submission.ApprovalRequestId), id, "customer_invoice_schedule");
                }
                var command = new CustomerInvoiceScheduleActionCommand(company, id, version, key, actor, request.CorrelationId);
                var schedule = operation switch
                {
                    "activate" => await _customerInvoiceSchedules.ActivateAsync(command, ct),
                    "pause" => await _customerInvoiceSchedules.PauseAsync(command, ct),
                    "resume" => await _customerInvoiceSchedules.ResumeAsync(command, ct),
                    "end" => await _customerInvoiceSchedules.EndAsync(command, ct),
                    _ => throw new ArgumentException("action")
                };
                return Result("The recurring billing status was updated.", "Statusen för det återkommande faktureringsschemat uppdaterades.",
                    new { Schedule = schedule }, SchedulePath(schedule.Id), schedule.Id, "customer_invoice_schedule");
            }
            case ReadReminder when _collections is not null:
            {
                var id = Id("invoiceId");
                var reminderId = ReadGuid(payload, "reminderDraftId");
                var reminders = await _collections.GetReminderStatusAsync(company, id, reminderId, ct);
                if (reminderId.HasValue && reminders.Count == 0) return NotFound();
                var selected = reminders.Count == 1 ? reminders[0] : null;
                return Result("Payment reminder preparation and delivery status were read.",
                    "Betalningspåminnelsernas förberedelse- och leveransstatus har lästs.", new { Reminder = selected, Reminders = reminders },
                    selected is { ApprovalRequestId: Guid approvalId, ApprovalStatus: "pending" }
                        ? ApprovalPath(approvalId) : InvoicePath(id), id, "invoice");
            }
            case SendReminder when _collections is not null:
            {
                var id = Id("invoiceId");
                var reminderId = Id("reminderDraftId");
                var reminder = (await _collections.GetReminderStatusAsync(company, id, reminderId, ct)).SingleOrDefault();
                if (reminder is null) return NotFound();
                if (reminder.Delivery is not null ||
                    reminder.DraftStatus is not (CustomerReminderDraftStatuses.Prepared or CustomerReminderDraftStatuses.AwaitingApproval))
                    return Failed("customer_receivables_reminder_delivery_exists", Text(
                        "Open the reminder’s delivery status before taking another action.",
                        "Öppna påminnelsens leveransstatus innan du vidtar en ny åtgärd."));
                if (reminder.Version != Version() || !string.Equals(reminder.SourceHash, Value("expectedSourceHash"), StringComparison.Ordinal))
                    return Changed();
                var delivery = await _collections.SendReminderAsync(new(company, reminderId, reminder.Version, reminder.SourceHash,
                    key, actor, request.CorrelationId), ct);
                return Result("The reviewed reminder delivery request was recorded.",
                    "Begäran om leverans av den granskade betalningspåminnelsen registrerades.",
                    new { Reminder = reminder, Delivery = delivery }, InvoicePath(id), id, "invoice");
            }
            case ReadCollectionCase when _collections is not null:
            {
                var id = Id("invoiceId");
                var followUp = await _collections.GetInvoiceFollowUpAsync(company, [id], ct);
                if (followUp.Items.Count == 0) return NotFound();
                var current = (await _collections.ListCasesAsync(new(company, InvoiceId: id, Take: 1), ct)).Items.SingleOrDefault();
                return Result("The invoice balance and collection case were read.", "Fakturans saldo och inkassoärende har lästs.",
                    new { Case = current, ExpectedVersion = current?.Version ?? 0, Collections = followUp },
                    InvoicePath(id), id, "invoice");
            }
            case UpdateCollectionCase when _collections is not null:
            {
                var id = Id("invoiceId");
                var version = ReadLong(payload, "expectedVersion") ?? throw new ArgumentException("expectedVersion");
                var saved = (await _collections.ListCasesAsync(new(company, InvoiceId: id, Take: 1), ct)).Items.SingleOrDefault();
                var caseId = ReadGuid(payload, "caseId");
                if ((saved?.Version ?? 0L) != version || saved?.Id != caseId) return Changed();
                var owner = ReadGuid(payload, "ownerUserId");
                DateTime? followUpUtc = ReadString(payload, "followUpDueUtc") is { } time
                    ? DateTimeOffset.Parse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).UtcDateTime : null;
                var action = Value("action");
                if (action == "resolve_dispute" && saved?.DisputeStatus != "open" ||
                    action == "resolve_promise" && saved?.PromiseStatus != "pending")
                    return Changed();
                var changed = action switch
                {
                    "record_dispute" => await _collections.RecordDisputeAsync(new(company, id, Amount(), Value("reason"), owner,
                        followUpUtc, version, key, actor, request.CorrelationId), ct),
                    "resolve_dispute" => await _collections.ResolveDisputeAsync(new(company, Id("caseId"), Version(),
                        Value("reason"), actor, request.CorrelationId, key), ct),
                    "record_promise" => await _collections.RecordPromiseAsync(new(company, id, Amount(), Date("dueDate"), owner,
                        followUpUtc, version, key, actor, request.CorrelationId), ct),
                    "resolve_promise" => await _collections.ResolvePromiseAsync(new(company, Id("caseId"), Version(),
                        payload.GetValueOrDefault("kept")?.GetValue<bool>() ?? throw new ArgumentException("kept"),
                        Value("reason"), actor, request.CorrelationId, key), ct),
                    "record_response" => await _collections.RecordResponseAsync(new(company, Id("caseId"), Version(),
                        Value("responseType"), Value("reason"), owner, followUpUtc, key, actor, request.CorrelationId), ct),
                    _ => throw new ArgumentException("action")
                };
                return Result("The collection follow-up was recorded.", "Uppföljningen av kundfordran registrerades.",
                    new { Case = changed }, InvoicePath(id), id, "invoice");
            }
            case ReadCorrection when _customerInvoiceCorrections is not null:
            {
                var correction = await _customerInvoiceCorrections.GetAsync(company, Id("correctionId"), ct);
                return Result("The invoice correction and its status were read.", "Fakturakorrigeringen och dess status har lästs.",
                    new { Correction = correction }, correction is { ApprovalRequestId: Guid approvalId, ApprovalStatus: "pending" }
                        ? ApprovalPath(approvalId) : InvoicePath(correction.InvoiceId), correction.InvoiceId, "invoice");
            }
            case ExecuteCorrection when _customerInvoiceCorrections is not null:
            {
                var correction = await _customerInvoiceCorrections.GetAsync(company, Id("correctionId"), ct);
                if (correction.CorrectionType == CustomerInvoiceCorrectionTypes.Refund)
                    return Failed("customer_receivables_refund_requires_human", Text(
                        "Open the invoice correction to review and release the refund with an authorized Finance user.",
                        "Öppna fakturakorrigeringen så att en behörig ekonomianvändare kan granska och godkänna utbetalningen."));
                if (correction.Version != Version() || !string.Equals(correction.SourceHash, Value("expectedSourceHash"), StringComparison.Ordinal))
                    return Changed();
                var executed = await _customerInvoiceCorrections.ExecuteAsync(new(company, correction.Id, correction.Version,
                    correction.SourceHash, key, actor, ReadGuid(payload, "seriesId"), ReadGuid(payload, "fiscalPeriodId"),
                    ReadString(payload, "accountingDate") is null ? null : Date("accountingDate"),
                    ReadString(payload, "voucherSeriesCode"), ReadGuid(payload, "expenseAccountId"), request.CorrelationId,
                    request.ExecutionId), ct);
                return Result("The reviewed correction was processed.", "Den granskade fakturakorrigeringen behandlades.",
                    new { Correction = executed }, InvoicePath(executed.InvoiceId), executed.InvoiceId, "invoice");
            }
            case ReadAllocation when _customerInvoicePayments is not null:
            {
                var trace = await _customerInvoicePayments.GetAllocationTraceAsync(new(company, Id("allocationId")), ct);
                if (trace?.Settlement?.InvoiceId is not Guid invoiceId) return NotFound();
                return Result("The payment allocation and its records were read.", "Betalningsfördelningen och dess underlag har lästs.",
                    new { Allocation = trace.Settlement, trace.TargetDocument }, InvoicePath(invoiceId), invoiceId, "invoice");
            }
            case ProposeAllocation or ApplyAllocation when _customerInvoiceReads is not null &&
                _customerInvoicePayments is not null && _collections is not null:
            {
                var invoiceId = Id("invoiceId");
                var paymentId = Id("paymentId");
                var amount = Amount();
                var allocation = await ReadCustomerAllocationCandidateAsync(company, invoiceId, paymentId, amount, ct);
                if (allocation is null) return NotFound();
                if (!allocation.IsEligible)
                    return Failed("customer_invoice_allocation_manual_review", Text(
                        "Open the payment to review its allocations, currency and available balance.",
                        "Öppna betalningen för att granska fördelningar, valuta och tillgängligt belopp."));
                if (request.ToolName == ProposeAllocation)
                    return Result("A payment allocation candidate is ready for human review.",
                        "Ett förslag till betalningsfördelning är klart för granskning.", allocation,
                        $"/finance/payments/{paymentId:D}?companyId={company:D}", invoiceId, "invoice");
                if (_customerInvoicePaymentWrites is null) return null;
                if (!string.Equals(allocation.ExpectedSourceHash, Value("expectedSourceHash"), StringComparison.Ordinal)) return Changed();
                var settlement = await _customerInvoicePaymentWrites.CreateAllocationAsync(new(company,
                    new(paymentId, invoiceId, null, amount, allocation.Currency, key), actor, request.CorrelationId), ct);
                return Result("The approved payment allocation was recorded.", "Den godkända betalningsfördelningen registrerades.",
                    new { Allocation = settlement }, InvoicePath(invoiceId), invoiceId, "invoice");
            }
            default:
                return null;
        }
    }

    private async Task<CustomerAllocationCandidate?> ReadCustomerAllocationCandidateAsync(
        Guid company, Guid invoiceId, Guid paymentId, decimal amount, CancellationToken ct)
    {
        var invoice = await _customerInvoiceReads!.GetInvoiceDetailAsync(new(company, invoiceId), ct);
        var payment = await _customerInvoicePayments!.GetPaymentDetailAsync(new(company, paymentId), ct);
        if (invoice is null || payment is null) return null;
        var allocations = await _customerInvoicePayments.GetAllocationsByPaymentAsync(new(company, paymentId), ct);
        var active = allocations.Where(item => item.ReversedUtc is null).OrderBy(item => item.Id).ToArray();
        var balance = await _collections!.GetOpenBalanceAsync(company, invoiceId, _customerInvoiceTime.GetUtcNow().UtcDateTime, ct);
        var available = payment.Amount - active.Sum(item => item.AllocatedPaymentAmount ?? item.AllocatedAmount);
        var eligible = payment.PaymentType == PaymentTypes.Incoming && payment.Status == PaymentStatuses.Completed &&
            invoice.DocumentKind == "invoice" && string.Equals(invoice.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase) &&
            active.All(item => item.AllocatedPaymentAmount.HasValue ||
                string.Equals(item.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase)) &&
            amount <= balance && amount <= available;
        var source = JsonSerializer.SerializeToUtf8Bytes(new
        {
            company, invoiceId, paymentId, amount, balance, available, invoice.Status, invoice.PostingStatus, invoice.Currency,
            Payment = new { payment.UpdatedUtc, payment.Amount, payment.Currency, payment.Status, payment.PaymentType },
            Allocations = active.Select(item => new { item.Id, item.Version, item.UpdatedUtc, item.AllocatedAmount, item.AllocatedPaymentAmount })
        }, CustomerInvoiceJson);
        return new(invoiceId, paymentId, amount, invoice.Currency, balance, available, payment.CounterpartyReference,
            Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant(), eligible);
    }

    private sealed record CustomerAllocationCandidate(Guid InvoiceId, Guid PaymentId, decimal Amount,
        string Currency, decimal OpenBalance, decimal AvailablePaymentAmount, string CounterpartyReference,
        string ExpectedSourceHash, bool IsEligible);
}
