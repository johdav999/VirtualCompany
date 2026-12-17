using System.Globalization;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class InternalCompanyToolContract
{
    private async Task<InternalToolExecutionResponse> ExecuteSupplierBillIntakeAsync(
        InternalToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var tool = request.ToolName;
        var isRead = tool is SupplierBillIntakeAgentTools.ListInbox or SupplierBillIntakeAgentTools.ReadInboxItem;
        if (!EnsureAction(request, isRead ? ToolActionType.Read : ToolActionType.Execute, out var failure))
            return failure;
        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        string Text(string en, string sv) => swedish ? sv : en;
        var metadata = Metadata(request, "supplier_bill_intake");
        var inboxPath = $"/finance/bill-inbox?companyId={request.CompanyId:D}";
        JsonObject? relevantRecord = null;
        try
        {
            if (tool == SupplierBillIntakeAgentTools.ScanMailbox)
            {
                if (_supplierBillMailbox is null || request.ActorUserId is not Guid userId || userId == Guid.Empty)
                    return Failed("finance_mailbox_unavailable", Text("The Finance mailbox is unavailable.", "Ekonomibrevlådan är inte tillgänglig."));
                var mailboxPath = $"/finance/mailbox?companyId={request.CompanyId:D}";
                relevantRecord = new() { ["path"] = mailboxPath };
                if (ReadGuid(request.Payload, "connectionId") is not Guid connectionId || connectionId == Guid.Empty)
                    return Failed("finance_mailbox_connection_required", Text("Open the Finance inbox to choose the active mailbox before scanning.",
                        "Öppna ekonomiinkorgen och välj den aktiva brevlådan innan du söker."), relevantRecord);
                var connection = await _supplierBillMailbox.GetStatusAsync(new(request.CompanyId, userId), cancellationToken);
                if (!connection.IsConnected || connection.MailboxConnectionId != connectionId)
                    return Failed("finance_mailbox_connection_changed", Text("The reviewed Finance mailbox is no longer active. Refresh the inbox before scanning.",
                        "Den granskade ekonomibrevlådan är inte längre aktiv. Uppdatera inkorgen innan du söker."), relevantRecord);
                if (connection.LastRun is { CompletedUtc: null } active)
                    return Success(Text("A Finance mailbox scan is already running.", "En sökning i ekonomibrevlådan pågår redan."),
                        new() { ["scanId"] = active.Id, ["status"] = "started", ["path"] = mailboxPath });
                var scan = await _supplierBillMailbox.TriggerManualScanAsync(new(request.CompanyId, userId, connectionId)
                {
                    RequireActiveConnection = true
                }, cancellationToken);
                var result = new JsonObject
                {
                    ["status"] = scan.Status, ["scanId"] = scan.IngestionRunId, ["candidateCount"] = scan.DetectedCandidateCount,
                    ["scannedMessageCount"] = scan.ScannedMessageCount, ["path"] = mailboxPath, ["inboxPath"] = inboxPath
                };
                return string.IsNullOrEmpty(scan.FailureDetails)
                    ? Success(Text("The Finance mailbox scan was requested.", "En sökning i ekonomibrevlådan har begärts."), result)
                    : Failed("finance_mailbox_scan_failed", Text("The mailbox scan reported a failure. Open the Finance mailbox for details.",
                        "Sökningen i ekonomibrevlådan misslyckades. Öppna ekonomibrevlådan för mer information."), result);
            }

            if (!isRead && (request.ActorUserId is not Guid || request.ActorUserId == Guid.Empty ||
                request.ApprovedRequestId is not Guid || request.ApprovedRequestId == Guid.Empty))
                return Failed("supplier_bill_approval_required", Text("This action requires an approved Finance review.",
                    "Åtgärden kräver ett godkänt ekonomibeslut."));

            if (tool == SupplierBillIntakeAgentTools.ApplyFortnoxDraftAction)
            {
                if (_supplierBillDraftActions is null || ReadGuid(request.Payload, "billId") is not Guid billId || billId == Guid.Empty)
                    return Failed("supplier_bill_not_found", Text("Choose the exact supplier bill.", "Välj den aktuella leverantörsfakturan."));
                var draftAction = ReadString(request.Payload, "action");
                var expectedHash = ReadString(request.Payload, "expectedProviderReviewHash");
                if (!SupplierBillIntakeAgentTools.IsDraftAction(draftAction) || !IsSupplierBillReviewHash(expectedHash))
                    return Failed("supplier_bill_review_required", Text("Read the bill’s current Fortnox review before requesting this action.",
                        "Öppna fakturans aktuella Fortnox-granskning innan du begär åtgärden."));
                var review = await _supplierBillDraftActions.ReadAgentReviewAsync(request.CompanyId, billId, cancellationToken);
                if (review is null)
                    return Failed("supplier_bill_not_found", Text("The supplier bill is unavailable in this company.",
                        "Leverantörsfakturan är inte tillgänglig i det här företaget."));
                relevantRecord = SupplierBillFortnoxReviewResult(review, request.CompanyId, swedish);
                if (!string.Equals(review.ReviewHash, expectedHash, StringComparison.Ordinal))
                    return Failed("supplier_bill_review_changed", Text("The Fortnox evidence changed. Review the current bill again.",
                        "Fortnox-underlaget har ändrats. Granska den aktuella fakturan igen."), relevantRecord);
                var blocker = draftAction switch
                {
                    SupplierBillIntakeAgentTools.AttachSource => review.AttachmentBlocker,
                    SupplierBillIntakeAgentTools.UpdateDraft => review.UpdateBlocker,
                    _ => review.BookingBlocker
                };
                if (blocker is not null)
                    return Failed(blocker, SupplierBillIntakeReason(blocker, swedish), relevantRecord);
                var provider = await _supplierBillDraftActions.ApplyAgentActionAsync(new(request.CompanyId, billId,
                    request.ApprovedRequestId!.Value, request.ActorUserId!.Value, ReviewedActor(), draftAction!, expectedHash!), cancellationToken);
                var result = SupplierBillFortnoxActionResult(provider, request.CompanyId);
                return provider.RequiresReconciliation
                    ? Failed("provider_outcome_requires_reconciliation", SupplierBillIntakeReason("provider_outcome_requires_reconciliation", swedish), result)
                    : Success(Text("Fortnox confirmed the supplier bill action.", "Fortnox bekräftade åtgärden för leverantörsfakturan."), result);
            }

            if (_supplierBillInbox is null)
                return Failed("supplier_bill_inbox_unavailable", Text("The Finance inbox is unavailable.",
                    "Ekonomiinkorgen är inte tillgänglig."));
            if (tool == SupplierBillIntakeAgentTools.ListInbox)
            {
                var limit = Math.Clamp(ReadLong(request.Payload, "limit") ?? 12L, 1, 25);
                var rows = await _supplierBillInbox.GetInboxAsync(new(request.CompanyId, (int)limit), cancellationToken);
                var mailbox = _supplierBillMailbox is not null && request.ActorUserId is Guid actorId && actorId != Guid.Empty
                    ? await _supplierBillMailbox.GetStatusAsync(new(request.CompanyId, actorId), cancellationToken) : null;
                var items = new JsonArray(rows.Select(row => new JsonObject
                {
                    ["recordType"] = "supplier_bill_inbox", ["recordId"] = row.Id.ToString("D"), ["inboxItemId"] = row.Id,
                    ["reference"] = row.BillReference, ["supplierName"] = row.SupplierName, ["amount"] = row.Amount,
                    ["currency"] = row.Currency, ["status"] = row.Status, ["detectedUtc"] = row.DetectedUtc,
                    ["duplicateWarningCount"] = row.DuplicateWarningCount, ["validationWarningCount"] = row.ValidationWarningCount,
                    ["path"] = SupplierBillInboxPath(request.CompanyId, row.Id)
                }).ToArray());
                return Success(rows.Count == 0 ? Text("No supplier bills were found in the Finance inbox.",
                    "Inga leverantörsfakturor hittades i ekonomiinkorgen.") : Text("Supplier bills in the Finance inbox.",
                    "Leverantörsfakturor i ekonomiinkorgen."), new()
                    {
                        ["items"] = items, ["path"] = inboxPath,
                        ["mailbox"] = mailbox is null ? null : new JsonObject
                        {
                            ["connectionId"] = mailbox.IsConnected ? mailbox.MailboxConnectionId : null,
                            ["status"] = mailbox.ConnectionStatus, ["isConnected"] = mailbox.IsConnected,
                            ["lastSuccessfulScanUtc"] = mailbox.LastSuccessfulScanAtUtc,
                            ["path"] = $"/finance/mailbox?companyId={request.CompanyId:D}"
                        }
                    });
            }

            if (ReadGuid(request.Payload, "inboxItemId") is not Guid inboxItemId || inboxItemId == Guid.Empty)
                return Failed("supplier_bill_inbox_item_not_found", Text("Choose the exact supplier bill inbox item.",
                    "Välj den aktuella leverantörsfakturan i inkorgen."));
            var detail = await _supplierBillInbox.ReadAgentReviewAsync(new(request.CompanyId, inboxItemId), cancellationToken);
            if (detail is null)
                return Failed("supplier_bill_inbox_item_not_found", Text("The supplier bill inbox item is unavailable in this company.",
                    "Leverantörsfakturan är inte tillgänglig i det här företagets inkorg."));
            relevantRecord = SupplierBillInboxResult(detail, request.CompanyId, swedish);
            if (tool == SupplierBillIntakeAgentTools.ReadInboxItem)
            {
                if (detail.OperationalBillId is Guid operationalId && _supplierBillDraftActions is not null &&
                    await _supplierBillDraftActions.ReadAgentReviewAsync(request.CompanyId, operationalId, cancellationToken) is { } draft)
                    relevantRecord["fortnoxDraftReview"] = SupplierBillFortnoxReviewResult(draft, request.CompanyId, swedish);
                return Success(Text("Supplier bill evidence and the current review status are available.",
                    "Underlag och aktuell granskningsstatus för leverantörsfakturan är tillgängliga."), relevantRecord);
            }

            var reviewHash = ReadString(request.Payload, "expectedReviewHash");
            if (tool == SupplierBillIntakeAgentTools.LinkSourcePdf)
            {
                var sourceHash = ReadString(request.Payload, "expectedSourceSha256");
                if (!IsSupplierBillReviewHash(reviewHash) || !IsSupplierBillReviewHash(sourceHash) ||
                    ReadGuid(request.Payload, "attachmentSnapshotId") is not Guid attachmentId || attachmentId == Guid.Empty)
                    return Failed("source_pdf_checksum_required", SupplierBillIntakeReason("source_pdf_checksum_required", swedish), relevantRecord);
                var linked = await _supplierBillInbox.LinkAgentSourcePdfAsync(new(request.CompanyId, inboxItemId,
                    attachmentId, sourceHash!, reviewHash!, request.ActorUserId!.Value, request.ApprovedRequestId!.Value), cancellationToken);
                return Success(Text("The verified supplier bill PDF was linked.", "Leverantörsfakturans verifierade PDF har länkats."),
                    SupplierBillLinkedSourcePdfResult(linked, request.CompanyId));
            }

            var rationale = ReadString(request.Payload, "rationale");
            if (!IsSupplierBillReviewHash(reviewHash) || string.IsNullOrWhiteSpace(rationale) || rationale.Length > 1000)
                return Failed("supplier_bill_review_required", Text("Read the current inbox item and provide a reason for the review.",
                    "Öppna den aktuella leverantörsfakturan i inkorgen och ange ett skäl för granskningsbeslutet."), relevantRecord);
            if (!string.Equals(detail.ReviewHash, reviewHash, StringComparison.Ordinal))
                return Failed("supplier_bill_review_changed", Text("The supplier bill evidence changed. Review it again.",
                    "Leverantörsfakturans underlag har ändrats. Granska det igen."), relevantRecord);
            if (tool == SupplierBillIntakeAgentTools.RequestFortnoxRegistration)
            {
                if (!detail.CanRequestFortnoxRegistration && detail.FortnoxRegistration?.HasPendingRequest != true &&
                    detail.FortnoxRegistration?.HasExecuted != true)
                    return Failed(detail.ProviderBlocker ?? "provider_registration_unavailable",
                        SupplierBillIntakeReason(detail.ProviderBlocker ?? "provider_registration_unavailable", swedish), relevantRecord);
                var registration = await _supplierBillInbox.RequestFortnoxRegistrationAsync(new(request.CompanyId,
                    inboxItemId, request.ActorUserId, ReviewedActor(), rationale) { ExpectedReviewHash = reviewHash }, cancellationToken);
                relevantRecord["fortnoxRegistration"] = SupplierBillRegistrationResult(registration, request.CompanyId,
                    detail.ProviderBlocker, swedish);
                return Success(Text("The Fortnox request is available for review.", "Fortnox-begäran är tillgänglig för granskning."), relevantRecord);
            }

            var reviewAction = ReadString(request.Payload, "action");
            if (!SupplierBillIntakeAgentTools.IsBusinessAction(reviewAction))
                return Failed("supplier_bill_review_action_invalid", Text("Choose a supported business review action.",
                    "Välj en tillgänglig åtgärd för verksamhetsgranskningen."), relevantRecord);
            if (!detail.CanReview || (reviewAction == SupplierBillIntakeAgentTools.Approve && !detail.CanApprove))
                return Failed("supplier_bill_business_review_blocked", Text("The supplier bill is not ready for this business review action.",
                    "Leverantörsfakturan är inte redo för den här granskningsåtgärden."), relevantRecord);
            var business = await _supplierBillInbox.ApplyAgentReviewAsync(new(request.CompanyId, inboxItemId,
                request.ApprovedRequestId!.Value, request.ActorUserId!.Value, ReviewedActor(), reviewAction!, rationale, reviewHash!), cancellationToken);
            return Success(Text("The supplier bill business review was recorded.", "Leverantörsfakturans verksamhetsgranskning har registrerats."),
                SupplierBillBusinessReviewResult(business, request.CompanyId));
        }
        catch (KeyNotFoundException)
        {
            return Failed("supplier_bill_record_not_found", Text("The requested Finance record is unavailable in this company.",
                "Den begärda ekonomiposten är inte tillgänglig i det här företaget."));
        }
        catch (InvalidOperationException exception) when (exception.Message.StartsWith("source_pdf_", StringComparison.Ordinal) ||
            exception.Message is "business_approval_required" or "supplier_bill_review_changed")
        {
            return Failed(exception.Message, SupplierBillIntakeReason(exception.Message, swedish), relevantRecord);
        }
        catch (InvalidOperationException)
        {
            return Failed("supplier_bill_action_blocked", Text("The action is blocked by the current record or provider state. Open the record to review the next step.",
                "Åtgärden blockeras av den aktuella posten eller leverantörens status. Öppna posten för att se nästa steg."), relevantRecord);
        }

        string ReviewedActor() => Text("Approved Finance workflow", "Godkänt ekonomiarbetsflöde");
        InternalToolExecutionResponse Success(string message, JsonObject result) =>
            InternalToolExecutionResponse.Succeeded(message, new() { ["result"] = result }, metadata);
        InternalToolExecutionResponse Failed(string code, string message, JsonObject? result = null) =>
            InternalToolExecutionResponse.Failed(code == "provider_outcome_requires_reconciliation" ? "reconciliation_required" : "blocked", code, message,
                result is null ? null : new() { ["result"] = result }, metadata);
    }

    private static bool IsSupplierBillReviewHash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    internal static string SupplierBillInboxPath(Guid companyId, Guid itemId) =>
        $"/finance/bill-inbox/{itemId:D}?companyId={companyId:D}";

    private static string SupplierBillProviderPath(Guid companyId, Guid billId) =>
        $"/finance/supplier-bills/{billId:D}?companyId={companyId:D}";

    private static JsonObject SupplierBillInboxResult(SupplierBillInboxAgentReview review, Guid companyId, bool swedish)
    {
        var blockers = new List<string>();
        if (!review.HasRetainedSource) blockers.Add("source_evidence_required");
        if (review.HasDuplicate) blockers.Add("duplicate_review_required");
        if (review.ValidationCodes.Count > 0) blockers.Add("bill_validation_required");
        return new()
        {
            ["inboxItemId"] = review.InboxItemId, ["path"] = SupplierBillInboxPath(companyId, review.InboxItemId),
            ["reference"] = review.BillReference, ["supplierName"] = review.SupplierName, ["status"] = review.Status,
            ["amount"] = review.Amount, ["vatAmount"] = review.VatAmount, ["currency"] = review.Currency,
            ["billDateUtc"] = review.BillDateUtc, ["dueDateUtc"] = review.DueDateUtc, ["reviewHash"] = review.ReviewHash,
            ["operationalBillId"] = review.OperationalBillId, ["hasRetainedSource"] = review.HasRetainedSource,
            ["hasPossibleDuplicate"] = review.HasDuplicate, ["validationCodes"] = Serialize(review.ValidationCodes),
            ["sourcePdf"] = review.SourcePdf is { } source ? new JsonObject
            {
                ["attachmentSnapshotId"] = source.AttachmentSnapshotId, ["sha256"] = source.Sha256, ["documentId"] = source.DocumentId,
                ["path"] = SupplierBillInboxPath(companyId, review.InboxItemId)
            } : null,
            ["businessReview"] = new JsonObject { ["canReview"] = review.CanReview, ["canApprove"] = review.CanApprove,
                ["reasons"] = new JsonArray(blockers.Select(code => new JsonObject
                    { ["code"] = code, ["explanation"] = SupplierBillIntakeReason(code, swedish) }).ToArray()) },
            ["fortnoxRegistration"] = SupplierBillRegistrationResult(review.FortnoxRegistration, companyId,
                review.ProviderBlocker, swedish, review.CanRequestFortnoxRegistration),
            ["items"] = SupplierBillInboxRecords(review.InboxItemId, review.OperationalBillId, review.BillReference)
        };
    }

    private static JsonObject SupplierBillRegistrationResult(FinanceBillFortnoxRegistrationDto? registration, Guid companyId,
        string? reason, bool swedish, bool? canRequest = null) => new()
    {
        ["canRequest"] = canRequest ?? (reason is null && registration?.CanRequest == true), ["status"] = registration?.Status,
        ["writeRequestId"] = registration?.WriteRequestId, ["approvalId"] = registration?.ApprovalId,
        ["approvalPath"] = registration?.ApprovalId is Guid approvalId ? $"/approvals?companyId={companyId:D}&approvalId={approvalId:D}" : null,
        ["hasExecuted"] = registration?.HasExecuted, ["actionKind"] = registration?.ActionKind,
        ["reason"] = reason, ["explanation"] = reason is null ? null : SupplierBillIntakeReason(reason, swedish)
    };

    private static JsonObject SupplierBillFortnoxReviewResult(SupplierBillFortnoxAgentReview review, Guid companyId, bool swedish) => new()
    {
        ["billId"] = review.BillId, ["reviewHash"] = review.ReviewHash, ["providerInvoiceNumber"] = review.ProviderInvoiceNumber,
        ["attachmentStatus"] = review.AttachmentStatus, ["draftStatus"] = review.DraftStatus,
        ["attachmentBlocker"] = review.AttachmentBlocker, ["updateBlocker"] = review.UpdateBlocker,
        ["bookingBlocker"] = review.BookingBlocker,
        ["attachmentExplanation"] = review.AttachmentBlocker is { } attachment ? SupplierBillIntakeReason(attachment, swedish) : null,
        ["updateExplanation"] = review.UpdateBlocker is { } update ? SupplierBillIntakeReason(update, swedish) : null,
        ["bookingExplanation"] = review.BookingBlocker is { } booking ? SupplierBillIntakeReason(booking, swedish) : null,
        ["path"] = SupplierBillProviderPath(companyId, review.BillId),
        ["items"] = SupplierBillRecords(review.BillId, review.BillNumber)
    };

    internal static JsonObject SupplierBillFortnoxActionResult(SupplierBillFortnoxAgentActionReceipt receipt, Guid companyId) => new()
    {
        ["billId"] = receipt.BillId, ["actionId"] = receipt.ActionId, ["action"] = receipt.Action,
        ["status"] = receipt.Status, ["requiresReconciliation"] = receipt.RequiresReconciliation,
        ["path"] = SupplierBillProviderPath(companyId, receipt.BillId), ["items"] = SupplierBillRecords(receipt.BillId, null)
    };

    internal static JsonObject SupplierBillBusinessReviewResult(SupplierBillInboxAgentReviewReceipt receipt, Guid companyId) => new()
    {
        ["inboxItemId"] = receipt.InboxItemId, ["reviewActionId"] = receipt.ReviewActionId, ["status"] = receipt.Status,
        ["operationalBillId"] = receipt.OperationalBillId, ["path"] = SupplierBillInboxPath(companyId, receipt.InboxItemId),
        ["billPath"] = receipt.OperationalBillId is Guid billId ? SupplierBillProviderPath(companyId, billId) : null,
        ["items"] = SupplierBillInboxRecords(receipt.InboxItemId, receipt.OperationalBillId, null)
    };

    internal static JsonObject SupplierBillLinkedSourcePdfResult(SupplierBillMailboxPdfLinkReceipt receipt, Guid companyId) => new()
    {
        ["inboxItemId"] = receipt.InboxItemId, ["billId"] = receipt.BillId, ["documentId"] = receipt.DocumentId, ["sha256"] = receipt.Sha256,
        ["status"] = "linked", ["path"] = SupplierBillProviderPath(companyId, receipt.BillId),
        ["items"] = SupplierBillInboxRecords(receipt.InboxItemId, receipt.BillId, null)
    };

    private static JsonArray SupplierBillInboxRecords(Guid inboxItemId, Guid? operationalBillId, string? reference)
    {
        var items = new JsonArray(new JsonObject { ["recordType"] = "supplier_bill_inbox", ["recordId"] = inboxItemId.ToString("D"),
            ["reference"] = reference });
        if (operationalBillId is Guid billId)
            items.Add(new JsonObject { ["recordType"] = "bill", ["recordId"] = billId.ToString("D"), ["reference"] = reference });
        return items;
    }

    internal static string SupplierBillIntakeReason(string reason, bool swedish) => (reason, swedish) switch
    {
        ("source_pdf_checksum_required", false) => "Scan the Finance mailbox to verify the exact source PDF before linking it.",
        ("source_pdf_checksum_required", true) => "Sök i ekonomibrevlådan för att verifiera den exakta käll-PDF:en innan du länkar den.",
        ("source_pdf_checksum_changed", false) => "The available PDF differs from the reviewed attachment. Review and verify the source again.",
        ("source_pdf_checksum_changed", true) => "Den tillgängliga PDF-filen skiljer sig från den granskade bilagan. Granska och verifiera källan igen.",
        ("source_pdf_bytes_unavailable", false) => "The original attachment could not be retrieved from the Finance mailbox.",
        ("source_pdf_bytes_unavailable", true) => "Originalbilagan kunde inte hämtas från ekonomibrevlådan.",
        ("source_pdf_mailbox_unavailable", false) => "Reconnect the Finance mailbox that received this PDF.",
        ("source_pdf_mailbox_unavailable", true) => "Återanslut ekonomibrevlådan som tog emot PDF-filen.",
        ("source_pdf_storage_unavailable" or "source_pdf_scan_required", false) => "The PDF must be stored and pass the document security scan before linking.",
        ("source_pdf_storage_unavailable" or "source_pdf_scan_required", true) => "PDF-filen måste sparas och godkännas i dokumentets säkerhetskontroll innan den länkas.",
        ("source_pdf_already_linked", false) => "A different source document is already linked to this bill.",
        ("source_pdf_already_linked", true) => "Ett annat källdokument är redan länkat till fakturan.",
        ("supplier_bill_review_changed", false) => "The supplier bill evidence changed. Review it again.",
        ("supplier_bill_review_changed", true) => "Leverantörsfakturans underlag har ändrats. Granska det igen.",
        ("source_evidence_required", false) => "Link the supplier bill’s source document or retained email before continuing.",
        ("source_evidence_required", true) => "Länka leverantörsfakturans originaldokument eller sparade e-post innan du fortsätter.",
        ("duplicate_review_required", false) => "Resolve the possible duplicate before approving or registering the bill.",
        ("duplicate_review_required", true) => "Utred den möjliga dubbletten innan du godkänner eller registrerar fakturan.",
        ("bill_validation_required", false) => "Resolve the invoice validation warnings in the Finance inbox.",
        ("bill_validation_required", true) => "Åtgärda fakturans valideringsvarningar i ekonomiinkorgen.",
        ("business_approval_required", false) => "Complete business review before sending the supplier bill to Fortnox.",
        ("business_approval_required", true) => "Slutför verksamhetsgranskningen innan du skickar leverantörsfakturan till Fortnox.",
        ("provider_connection_required" or "accounting_authority_provider_not_connected", false) => "Connect Fortnox for this company before continuing.",
        ("provider_connection_required" or "accounting_authority_provider_not_connected", true) => "Anslut Fortnox för det här företaget innan du fortsätter.",
        ("provider_invoice_reference_required", false) => "Confirm the exact Fortnox invoice link and active connection.",
        ("provider_invoice_reference_required", true) => "Bekräfta den exakta fakturalänken och den aktiva Fortnox-anslutningen.",
        ("provider_supplier_match_required", false) => "Confirm the supplier match in the active Fortnox connection.",
        ("provider_supplier_match_required", true) => "Bekräfta leverantörsmatchningen i den aktiva Fortnox-anslutningen.",
        ("verified_expense_coding_required", false) => "Confirm the expense account for the draft.",
        ("verified_expense_coding_required", true) => "Bekräfta kostnadskontot för utkastet.",
        ("verified_tax_required", false) => "Confirm the draft’s VAT amount from the invoice.",
        ("verified_tax_required", true) => "Bekräfta utkastets momsbelopp mot fakturan.",
        ("provider_source_attachment_required", false) => "Attach the current source document in Fortnox before bookkeeping.",
        ("provider_source_attachment_required", true) => "Bifoga det aktuella källdokumentet i Fortnox innan du bokför fakturan.",
        ("provider_draft_coding_review_required", false) => "Review and update the draft coding in Fortnox before bookkeeping.",
        ("provider_draft_coding_review_required", true) => "Granska och uppdatera utkastets kontering i Fortnox innan du bokför fakturan.",
        ("provider_source_already_attached", false) => "Fortnox already has the current source document.",
        ("provider_source_already_attached", true) => "Fortnox har redan det aktuella källdokumentet.",
        ("provider_draft_required" or "supplier_invoice_required", false) => "The action requires an open supplier invoice draft in Fortnox.",
        ("provider_draft_required" or "supplier_invoice_required", true) => "Åtgärden kräver ett öppet leverantörsfakturautkast i Fortnox.",
        ("provider_outcome_requires_reconciliation", false) => "Check the outcome in Fortnox before trying this action again.",
        ("provider_outcome_requires_reconciliation", true) => "Kontrollera utfallet i Fortnox innan du försöker igen.",
        (_, false) => "Open the bill to review the accounting authority and Fortnox requirements.",
        (_, true) => "Öppna fakturan för att granska bokföringsansvaret och Fortnox-kraven."
    };
}
