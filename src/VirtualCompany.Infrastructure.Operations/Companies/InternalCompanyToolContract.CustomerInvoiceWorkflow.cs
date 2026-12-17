using System.Globalization;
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
    private static readonly JsonSerializerOptions CustomerInvoiceJson = new(JsonSerializerDefaults.Web);
    private readonly ICustomerInvoiceDraftService? _customerInvoiceDrafts;
    private readonly ICustomerInvoiceDeliveryService? _customerInvoiceDelivery;
    private readonly ICustomerInvoiceCorrectionService? _customerInvoiceCorrections;
    private readonly IFinanceReadService? _customerInvoiceReads;
    private readonly IFinancePaymentReadService? _customerInvoicePayments;
    private readonly IStatutoryDocumentService? _customerInvoiceStatutoryDocuments;
    private readonly IAccountingAdministrationService? _customerInvoiceAccountingAdministration;
    private readonly TimeProvider _customerInvoiceTime = TimeProvider.System;

    private async Task<InternalToolExecutionResponse> ExecuteCustomerInvoiceWorkflowAsync(
        InternalToolExecutionRequest request, CancellationToken ct)
    {
        var tool = request.ToolName;
        var action = Reads.Contains(tool) ? ToolActionType.Read : Recommendations.Contains(tool)
            ? ToolActionType.Recommend : ToolActionType.Execute;
        if (!EnsureAction(request, action, out var failure))
            return failure;

        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        string Text(string en, string sv) => swedish ? sv : en;
        if (action == ToolActionType.Execute && request.ApprovedRequestId.GetValueOrDefault() == Guid.Empty)
            return Failed("customer_invoice_workflow_approval_required", Text(
                "Open the approval for this invoice action.", "Öppna godkännandet för den här fakturaåtgärden."));

        var company = request.CompanyId;
        var payload = request.Payload;
        var actor = request.ActorUserId.GetValueOrDefault();
        if (action != ToolActionType.Read && actor == Guid.Empty)
            return Failed("customer_invoice_workflow_actor_required", Text(
                "A signed-in Finance user is required.", "En inloggad ekonomianvändare krävs."));

        Guid Id(string key) => ReadGuid(payload, key) is Guid id && id != Guid.Empty
            ? id : throw new ArgumentException(key);
        string Value(string key) => ReadString(payload, key) is { Length: > 0 } value
            ? value : throw new ArgumentException(key);
        long Version() => ReadLong(payload, "expectedVersion") is > 0 and var version
            ? version : throw new ArgumentException("expectedVersion");
        DateOnly Date(string key) => DateOnly.ParseExact(Value(key), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var key = FinanceApprovalContinuationBinding.BuildCustomerInvoiceWorkflowKey(payload);
        InternalToolExecutionResponse Result(string en, string sv, object data, Guid recordId, string recordType, string path)
        {
            var result = JsonSerializer.SerializeToNode(data, CustomerInvoiceJson)!.AsObject();
            result["path"] = path;
            result["items"] = new JsonArray(new JsonObject { ["recordId"] = recordId.ToString("D"), ["recordType"] = recordType });
            return InternalToolExecutionResponse.Succeeded(Text(en, sv), new() { ["result"] = result },
                Metadata(request, "customer_invoice_workflow"));
        }

        string DraftPath(Guid id) => $"/finance/invoices/drafts/{id:D}?companyId={company:D}";
        string InvoicePath(Guid id) => $"/finance/invoices/{id:D}?companyId={company:D}";
        string ApprovalPath(Guid id) => $"/approvals?companyId={company:D}&approvalId={id:D}";
        try
        {
            var receivables = await ExecuteCustomerReceivablesAsync(request, ct);
            if (receivables is not null) return receivables;
            switch (tool)
            {
                case ReadDraft when _customerInvoiceDrafts is not null:
                {
                    var draft = await _customerInvoiceDrafts.GetAsync(new(company, Id("draftId")), ct);
                    var readiness = await _customerInvoiceDrafts.GetReadinessAsync(new(company, draft.Id, draft.Version), ct);
                    var issueOptions = await ReadCustomerInvoiceIssueOptionsAsync(draft, DraftPath(draft.Id), ct);
                    var path = draft.Approval is { IsCurrent: true, Status: "pending" } approval
                        ? ApprovalPath(approval.Id) : DraftPath(draft.Id);
                    return Result("Customer invoice draft and readiness verified.", "Kundfakturautkastet och dess status har kontrollerats.",
                        new { Draft = draft, Readiness = readiness, IssueOptions = issueOptions }, draft.Id, "customer_invoice_draft", path);
                }
                case PrepareDraft when _customerInvoiceDrafts is not null:
                {
                    if (payload.GetValueOrDefault("draft") is not JsonObject input ||
                        input.Deserialize<CustomerInvoiceDraftInput>(CustomerInvoiceJson) is not { Lines.Count: > 0 and <= 25, EvidenceDocumentIds.Count: <= 20 } draft ||
                        draft.Lines.Any(line => line is null || line.TaxEvidence is null))
                        throw new ArgumentException("draft");
                    var prepared = await _customerInvoiceDrafts.CreateAsync(new(company,
                        draft with { SourceKind = "manual" }, key, actor, request.CorrelationId), ct);
                    return Result("The customer invoice draft was saved for review.", "Kundfakturautkastet sparades för granskning.",
                        new { Draft = prepared }, prepared.Id, "customer_invoice_draft", DraftPath(prepared.Id));
                }
                case SubmitDraft when _customerInvoiceDrafts is not null:
                {
                    var id = Id("draftId");
                    var version = Version();
                    var draft = await _customerInvoiceDrafts.GetAsync(new(company, id), ct);
                    if (draft.Version != version || !string.Equals(draft.ResultHash, Value("expectedResultHash"), StringComparison.Ordinal))
                        return Failed(CustomerInvoiceDraftReasonCodes.VersionConflict, Text(
                            "The invoice draft changed. Read the current draft before requesting approval.",
                            "Fakturautkastet ändrades. Läs det aktuella utkastet innan du begär godkännande."));
                    var submitted = await _customerInvoiceDrafts.SubmitAsync(new(company, id, version, key, actor, request.CorrelationId), ct);
                    return Result("The invoice draft is in the accounting approval workflow.", "Fakturautkastet är i flödet för bokföringsgodkännande.",
                        new { Submission = submitted }, id, "customer_invoice_draft", ApprovalPath(submitted.ApprovalRequestId));
                }
                case IssueDraft when _customerInvoiceDrafts is not null:
                {
                    var issued = await _customerInvoiceDrafts.IssueAsync(new(company, Id("draftId"), Version(),
                        Value("expectedResultHash"), Id("seriesId"), Id("fiscalPeriodId"), Date("accountingDate"),
                        Value("voucherSeriesCode"), key, actor, request.CorrelationId), ct);
                    return Result("The customer invoice was issued. Its delivery is tracked separately.", "Kundfakturan utfärdades. Leveransen följs upp separat.",
                        new { Issue = issued }, issued.InvoiceId, "invoice", InvoicePath(issued.InvoiceId));
                }
                case PrepareDocument when _customerInvoiceDelivery is not null:
                {
                    var id = Id("invoiceId");
                    var artifact = await _customerInvoiceDelivery.RequestRenderAsync(new(company, id, Value("locale"),
                        Value("templateVersion"), actor, request.CorrelationId), ct);
                    return Result("The invoice document status was recorded.", "Status för fakturadokumentet registrerades.",
                        new { Artifact = artifact }, id, "invoice", InvoicePath(id));
                }
                case RequestDelivery when _customerInvoiceDelivery is not null:
                {
                    var id = Id("invoiceId");
                    var channel = Value("channel");
                    var artifact = await _customerInvoiceDelivery.GetArtifactAsync(new(company, Id("artifactId")), ct);
                    if (artifact.InvoiceId != id || !string.Equals(artifact.SnapshotHash, Value("expectedSnapshotHash"), StringComparison.Ordinal))
                        return Failed("customer_invoice_workflow_document_changed", Text(
                            "The approved invoice document does not match the current delivery request.",
                            "Det godkända fakturadokumentet matchar inte den aktuella leveransbegäran."));
                    if (channel == CustomerInvoiceDeliveryChannels.Email)
                    {
                        if (ReadString(payload, "recipientEmail") is not { Length: > 0 } recipient)
                            return Failed(CustomerInvoiceDeliveryReasonCodes.DeliveryAddressMissing, Text(
                                "The approved email request must name the recipient.",
                                "Den godkända e-postbegäran måste ange mottagaren."));
                        var email = await _customerInvoiceDelivery.RequestEmailAsync(new(company, id, artifact.Id,
                            recipient, Value("reason"), key, actor, request.CorrelationId), ct);
                        return Result("The invoice email delivery request was recorded.",
                            "Begäran om fakturaleverans via e-post registrerades.",
                            new { Delivery = email }, id, "invoice", InvoicePath(id));
                    }
                    if (channel != CustomerInvoiceDeliveryChannels.Peppol)
                        return InvalidInput();
                    var electronic = await _customerInvoiceDelivery.RequestElectronicAsync(new(company, id, artifact.Id,
                        false, null, Value("reason"), key, actor, request.CorrelationId), ct);
                    return Result("The invoice Peppol delivery request was recorded.",
                        "Begäran om fakturaleverans via Peppol registrerades.",
                        new { Delivery = electronic }, id, "invoice", InvoicePath(id));
                }
                case ReadDelivery when _customerInvoiceDelivery is not null:
                {
                    var id = Id("deliveryId");
                    var channel = Value("channel");
                    if (channel == "email")
                    {
                        var delivery = await _customerInvoiceDelivery.GetDeliveryAsync(new(company, id), ct);
                        return Result("The email delivery status was read.", "Status för e-postleveransen har lästs.",
                            new { Delivery = delivery }, delivery.InvoiceId, "invoice", InvoicePath(delivery.InvoiceId));
                    }
                    if (channel != "peppol") throw new ArgumentException("channel");
                    var electronic = await _customerInvoiceDelivery.GetElectronicDeliveryAsync(new(company, id), ct);
                    return Result("The electronic delivery status was read.", "Status för den elektroniska leveransen har lästs.",
                        new { Delivery = electronic }, electronic.InvoiceId, "invoice", InvoicePath(electronic.InvoiceId));
                }
                case PrepareReminder when _collections is not null:
                {
                    var id = Id("invoiceId");
                    var reminder = await _collections.PrepareReminderAsync(new(company, id, null, null,
                        $"finance-invoice-reminder:{request.ExecutionId:N}", actor, request.CorrelationId), ct);
                    return Result("The collection reminder was prepared for review.", "Betalningspåminnelsen förbereddes för granskning.",
                        new { Reminder = reminder }, id, "invoice",
                        reminder.ApprovalRequestId is Guid reminderApproval ? ApprovalPath(reminderApproval) : InvoicePath(id));
                }
                case ReviewCorrection when _customerInvoiceCorrections is not null:
                {
                    var id = Id("invoiceId");
                    var decision = await _customerInvoiceCorrections.EvaluateAsync(new(company, id, Value("correctionType"),
                        ReadDecimal(payload, "amount") ?? throw new ArgumentException("amount"), Value("currency")), ct);
                    return Result("The current invoice correction policy was evaluated.", "Den aktuella policyn för fakturakorrigering har kontrollerats.",
                        new { Correction = decision }, id, "invoice", InvoicePath(id));
                }
                case RequestCorrection when _customerInvoiceCorrections is not null:
                {
                    var id = Id("invoiceId");
                    var kind = Value("correctionType");
                    var amount = ReadDecimal(payload, "amount") ?? throw new ArgumentException("amount");
                    var currency = Value("currency");
                    var decision = await _customerInvoiceCorrections.EvaluateAsync(new(company, id, kind, amount, currency), ct);
                    if (!decision.IsAllowed) return BusinessFailure(decision.ReasonCode);
                    if (!string.Equals(decision.SourceHash, Value("expectedSourceHash"), StringComparison.Ordinal))
                        return BusinessFailure(CustomerInvoiceCorrectionReasonCodes.SourceChanged);
                    var credit = payload.GetValueOrDefault("draft")?.Deserialize<CustomerInvoiceDraftInput>(CustomerInvoiceJson);
                    if (credit is not null && (credit.OriginalInvoiceId != id || credit.Lines is not { Count: > 0 and <= 25 }))
                        throw new ArgumentException("draft");
                    var correction = await _customerInvoiceCorrections.ProposeAsync(new(company, id, kind, amount, currency,
                        Value("reason"), Value("evidenceReference"), key, actor, request.CorrelationId, CreditDraft: credit), ct);
                    return Result("The customer invoice correction is ready for review.", "Kundfakturakorrigeringen är klar för granskning.",
                        new { Correction = correction }, id, "invoice",
                        correction.ApprovalRequestId is Guid correctionApproval ? ApprovalPath(correctionApproval) : InvoicePath(id));
                }
                case ReadInvoice when _customerInvoiceReads is not null && _collections is not null:
                {
                    var id = Id("invoiceId");
                    var invoice = await _customerInvoiceReads.GetInvoiceDetailAsync(new(company, id), ct);
                    if (invoice is null) return InvoiceUnavailable();
                    var collections = await _collections.GetInvoiceFollowUpAsync(company, [id], ct);
                    return Result("The invoice and collection evidence was read.", "Fakturan och underlaget för kunduppföljning har lästs.",
                        new { Invoice = invoice, Collections = collections }, id, "invoice", InvoicePath(id));
                }
                default:
                    return Failed("customer_invoice_workflow_unavailable", Text(
                        "This customer invoice action is unavailable.", "Den här kundfakturaåtgärden är inte tillgänglig."));
            }
        }
        catch (CustomerInvoiceDraftException ex) { return BusinessFailure(ex.ReasonCode); }
        catch (CustomerInvoiceDeliveryException ex)
        {
            return ex.ReasonCode switch
            {
                CustomerInvoiceDeliveryReasonCodes.PeppolProviderUnavailable or CustomerInvoiceDeliveryReasonCodes.PeppolCredentialsMissing =>
                    Failed(ex.ReasonCode, Text("Peppol is unavailable for this company. Review the invoice’s delivery settings.",
                        "Peppol är inte tillgängligt för det här företaget. Granska fakturans leveransinställningar.")),
                CustomerInvoiceDeliveryReasonCodes.PeppolOutcomePending or CustomerInvoiceDeliveryReasonCodes.ReconciliationRequired =>
                    Failed(ex.ReasonCode, Text("The previous delivery outcome is unresolved. Review it before requesting another attempt.",
                        "Resultatet av den tidigare leveransen är oklart. Granska det innan du begär ett nytt försök.")),
                CustomerInvoiceDeliveryReasonCodes.ArtifactNotReady =>
                    Failed(ex.ReasonCode, Text("The invoice PDF is still being prepared or needs review before delivery.",
                        "Fakturans PDF förbereds fortfarande eller behöver granskas före leverans.")),
                _ => BusinessFailure(ex.ReasonCode)
            };
        }
        catch (CustomerCollectionException ex)
        {
            return ex.ReasonCode switch
            {
                CustomerCollectionReasonCodes.ApprovalRequired => Failed(ex.ReasonCode, Text(
                    "The reminder still needs its Finance review. Open its approval before requesting delivery.",
                    "Betalningspåminnelsen behöver fortfarande ekonomigranskas. Öppna godkännandet innan du begär leverans.")),
                CustomerCollectionReasonCodes.StaleEvidence or CustomerCollectionReasonCodes.StaleVersion => Failed(ex.ReasonCode, Text(
                    "The receivables evidence changed. Review the current record before requesting the action again.",
                    "Underlaget för kundfordran ändrades. Granska den aktuella posten innan du begär åtgärden igen.")),
                CustomerCollectionReasonCodes.OwnerUnavailable => Failed(ex.ReasonCode, Text(
                    "Choose an active member of this company as the collection owner.",
                    "Välj en aktiv medlem i företaget som ansvarig för inkassoärendet.")),
                _ => BusinessFailure(ex.ReasonCode)
            };
        }
        catch (CustomerInvoiceCorrectionException ex) { return BusinessFailure(ex.ReasonCode); }
        catch (CustomerInvoiceScheduleException ex) { return BusinessFailure(ex.ReasonCode); }
        catch (FinanceValidationException) when (tool is ApplyAllocation or ProposeAllocation)
        {
            return BusinessFailure("customer_receivables_allocation_validation_failed");
        }
        catch (ArgumentException) { return InvalidInput(); }
        catch (FormatException) { return InvalidInput(); }
        catch (JsonException) { return InvalidInput(); }

        InternalToolExecutionResponse BusinessFailure(string reason) => Failed(reason, Text(
            "Open the current customer invoice workflow to review its blockers.",
            "Öppna det aktuella kundfakturaflödet för att granska vad som blockerar."));
        InternalToolExecutionResponse InvalidInput() => Failed("customer_invoice_workflow_invalid_input", Text(
            "Provide the required details for this customer invoice action.", "Ange de uppgifter som krävs för den här kundfakturaåtgärden."));
        InternalToolExecutionResponse InvoiceUnavailable() => Failed("customer_invoice_workflow_not_found", Text(
            "The invoice or payment is unavailable in this company.", "Fakturan eller betalningen är inte tillgänglig i det här företaget."));
    }

    private async Task<CustomerInvoiceIssueOptions> ReadCustomerInvoiceIssueOptionsAsync(CustomerInvoiceDraftDto draft,
        string workspacePath, CancellationToken ct)
    {
        if (_customerInvoiceStatutoryDocuments is null || _customerInvoiceAccountingAdministration is null)
            return new(draft.IssueDate, [], [], [], workspacePath, true);

        var series = await _customerInvoiceStatutoryDocuments.ListSeriesAsync(draft.CompanyId, ct);
        var years = await _customerInvoiceAccountingAdministration.GetFiscalYearsAsync(new(draft.CompanyId), ct);
        IReadOnlyList<AccountingSeriesPolicyDto> policies;
        try
        {
            policies = await _customerInvoiceAccountingAdministration.GetSeriesPoliciesAsync(draft.CompanyId, ct);
        }
        catch (AccountingConfigurationException)
        {
            // Keep the draft and readiness visible when posting configuration is incomplete.
            policies = [];
        }

        var documentSeries = series.Where(row => row.IsActive && row.DocumentType == draft.DocumentType &&
                row.FiscalYearStart <= draft.IssueDate && draft.IssueDate <= row.FiscalYearEnd)
            .OrderBy(row => row.Code, StringComparer.Ordinal).Take(20)
            .Select(row => new CustomerInvoiceIssueSeries(row.Id, row.Code)).ToArray();
        var fiscalPeriods = years.SelectMany(year => year.Periods).Where(row => !row.IsClosed && !row.IsReportingLocked &&
                row.StartDate <= draft.IssueDate && draft.IssueDate <= row.EndDate)
            .OrderBy(row => row.StartDate).ThenBy(row => row.Id).Take(20)
            .Select(row => new CustomerInvoiceIssuePeriod(row.Id, row.Name, row.StartDate, row.EndDate)).ToArray();
        var voucherSeries = policies.Where(row => row.SeriesKind == AccountingSeriesKinds.Voucher && row.IsActive &&
                row.SeriesCode != "?" && (row.SourceType is "*" or "customer_invoice") &&
                (row.TransactionType == "*" || row.TransactionType == draft.DocumentType) &&
                (row.FiscalYear is null || row.FiscalYear == draft.IssueDate.Year) &&
                row.PolicyPackKey == draft.PolicyPackKey && row.PolicyPackVersion == draft.PolicyPackVersion &&
                row.ProviderKey is null && row.LocationDimensionMemberId is null && row.Jurisdiction is null)
            .Select(row => row.SeriesCode).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(20).ToArray();

        return new(draft.IssueDate, documentSeries, fiscalPeriods, voucherSeries, workspacePath,
            documentSeries.Length == 0 || fiscalPeriods.Length == 0 || voucherSeries.Length == 0);
    }

    private sealed record CustomerInvoiceIssueSeries(Guid Id, string Code);
    private sealed record CustomerInvoiceIssuePeriod(Guid Id, string Name, DateOnly StartDate, DateOnly EndDate);
    private sealed record CustomerInvoiceIssueOptions(DateOnly AccountingDate, IReadOnlyList<CustomerInvoiceIssueSeries> DocumentSeries,
        IReadOnlyList<CustomerInvoiceIssuePeriod> FiscalPeriods, IReadOnlyList<string> VoucherSeriesCodes, string WorkspacePath,
        bool NeedsWorkspaceSelection);
}
