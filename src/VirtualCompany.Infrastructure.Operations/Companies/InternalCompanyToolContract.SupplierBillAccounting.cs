using System.Globalization;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class InternalCompanyToolContract
{
    private async Task<InternalToolExecutionResponse> ExecuteSupplierBillAccountingAsync(
        InternalToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var post = request.ToolName == SupplierBillAccountingAgentToolIds.PostApproved;
        var submit = request.ToolName == SupplierBillAccountingAgentToolIds.SubmitAccounting;
        var prepare = request.ToolName == SupplierBillAccountingAgentToolIds.PrepareAccounting;
        var paymentProposal = request.ToolName == SupplierBillAccountingAgentToolIds.RequestPaymentProposal;
        var action = post || submit || paymentProposal ? ToolActionType.Execute : prepare ? ToolActionType.Recommend : ToolActionType.Read;
        if (!EnsureAction(request, action, out var failure))
            return failure;

        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        string Text(string en, string sv) => swedish ? sv : en;
        if (_supplierBillAccounting is null)
            return Failed("supplier_bill_accounting_unavailable", Text("Supplier bill accounting is unavailable.",
                "Bokföring av leverantörsfakturor är inte tillgänglig."));
        if (ReadGuid(request.Payload, "billId") is not Guid billId || billId == Guid.Empty)
            return Failed(SupplierBillAccountingReasonCodes.BillNotFound, Text("Choose a supplier bill.", "Välj en leverantörsfaktura."));

        try
        {
            if (prepare || submit)
                return await PrepareOrSubmitSupplierBillAsync(request, billId, submit, swedish, cancellationToken);
            if (paymentProposal)
                return await RequestSupplierBillPaymentProposalAsync(request, billId, swedish, cancellationToken);

            if (!post)
            {
                var state = await _supplierBillAccounting.GetAsync(new(request.CompanyId, billId), cancellationToken);
                var detail = _supplierBillFinanceRead is null ? null : await _supplierBillFinanceRead.GetBillDetailAsync(
                    new(request.CompanyId, billId), cancellationToken);
                var payment = _supplierBillPayments is null ? null : await _supplierBillPayments.ReadReviewAsync(
                    new(request.CompanyId, billId), cancellationToken);
                var fortnox = _supplierBillDraftActions is null ? null : await _supplierBillDraftActions.ReadAgentReviewAsync(
                    request.CompanyId, billId, cancellationToken);
                var result = new JsonObject
                {
                    ["status"] = state.Status,
                    ["version"] = state.SourceVersion,
                    ["canSubmit"] = state.CanSubmit,
                    ["canPost"] = state.CanPost,
                    ["approvalId"] = state.Approval?.Id.ToString("D"),
                    ["approvalStatus"] = state.Approval?.Status,
                    ["voucherNumber"] = state.VoucherNumber,
                    ["businessReviewStatus"] = detail?.Status,
                    ["operationalPostingStatus"] = detail?.PostingStatus,
                    ["settlementStatus"] = detail?.SettlementStatus,
                    ["source"] = detail?.Source,
                    ["documentAccessState"] = detail?.LinkedDocument.AccessState,
                    ["providerDraftStatus"] = detail?.DraftAction?.Status,
                    ["fortnoxDraftReview"] = fortnox is null ? null : SupplierBillFortnoxReviewResult(fortnox, request.CompanyId, swedish),
                    ["paymentProposalStatus"] = detail?.PaymentProposal?.Status,
                    ["paymentExportStatus"] = detail?.PaymentProposal?.ExportStatus,
                    ["paymentApprovalId"] = detail?.PaymentProposal?.ApprovalRequestId,
                    ["remainingAmount"] = detail?.PaymentContext?.RemainingAmount,
                    ["currency"] = detail?.Currency,
                    ["linkedTransactions"] = Serialize(detail?.RelatedTransactions?.Take(8).Select(transaction =>
                        new { transaction.Id, transaction.TransactionUtc, transaction.Amount, transaction.Currency })),
                    ["paymentProposalReadiness"] = payment is null ? null : new JsonObject
                    {
                        ["outstandingAmount"] = payment.OutstandingAmount,
                        ["currency"] = payment.Currency,
                        ["dueUtc"] = payment.DueUtc,
                        ["settlementStatus"] = payment.SettlementStatus,
                        ["proposalId"] = payment.ProposalId,
                        ["approvalId"] = payment.ProposalApprovalId,
                        ["proposalStatus"] = payment.ProposalStatus,
                        ["exportStatus"] = payment.ExportStatus,
                        ["blockingReason"] = payment.BlockingReason,
                        ["explanation"] = payment.BlockingReason is { } reason ? SupplierBillPaymentMessage(reason, swedish) : null,
                        ["reconciliation"] = Serialize(payment.Reconciliation),
                        ["allocations"] = Serialize(payment.Allocations),
                        ["submission"] = payment.ReviewHash is { } reviewHash
                            ? new JsonObject { ["billId"] = billId.ToString("D"), ["expectedPaymentHash"] = reviewHash }
                            : null
                    },
                    ["items"] = SupplierBillRecords(billId, detail?.BillNumber)
                };
                return InternalToolExecutionResponse.Succeeded(Text("Supplier bill accounting state was read.",
                    "Leverantörsfakturans bokföringsstatus har lästs."), new() { ["result"] = result },
                    Metadata(request, "supplier_bill_accounting"));
            }

            if (request.ActorUserId is not Guid actorUserId || actorUserId == Guid.Empty ||
                request.ApprovedRequestId is not Guid approvalId || approvalId == Guid.Empty ||
                ReadLong(request.Payload, "expectedVersion") is not long version || version <= 0)
                return Failed(SupplierBillAccountingReasonCodes.ApprovalRequired,
                    Text("Posting requires approval for the current accounting entry.",
                        "Bokföring kräver godkännande av det aktuella bokföringsunderlaget."));

            var posted = await _supplierBillAccounting.PostAsync(new(request.CompanyId, billId, version,
                SupplierBillAccountingPostingIdentity.Build(billId, version),
                actorUserId, request.CorrelationId)
            {
                ExecutingAgentId = request.AgentId
            }, cancellationToken);
            return InternalToolExecutionResponse.Succeeded(Text("Supplier bill posted to the internal ledger.",
                "Leverantörsfakturan har bokförts i den interna huvudboken."),
                new() { ["posting"] = new JsonObject { ["voucherNumber"] = posted.State.VoucherNumber } },
                Metadata(request, "supplier_bill_accounting"));
        }
        catch (SupplierBillAccountingException ex)
        {
            return Failed(ex.ReasonCode, SupplierBillIssueMessage(ex.ReasonCode, ex.Message, swedish));
        }
        catch (SupplierBillPaymentReviewException ex)
        {
            return Failed(ex.ReasonCode, SupplierBillPaymentMessage(ex.ReasonCode, swedish));
        }
    }

    private async Task<InternalToolExecutionResponse> RequestSupplierBillPaymentProposalAsync(
        InternalToolExecutionRequest request, Guid billId, bool swedish, CancellationToken cancellationToken)
    {
        if (_supplierBillPayments is null)
            return Failed("supplier_bill_payment_unavailable", SupplierBillPaymentMessage("supplier_bill_payment_unavailable", swedish));
        if (request.ActorUserId is not Guid actorUserId || actorUserId == Guid.Empty || request.ApprovedRequestId.GetValueOrDefault() == Guid.Empty)
            return Failed(SupplierBillPaymentReviewReasons.ActorRequired, SupplierBillPaymentMessage(SupplierBillPaymentReviewReasons.ActorRequired, swedish));
        if (ReadString(request.Payload, "expectedPaymentHash") is not { } expectedHash)
            return Failed(SupplierBillPaymentReviewReasons.StaleReview, SupplierBillPaymentMessage(SupplierBillPaymentReviewReasons.StaleReview, swedish));

        var proposal = await _supplierBillPayments.RequestReviewedProposalAsync(new(request.CompanyId, billId, actorUserId, expectedHash), cancellationToken);
        var result = new JsonObject
        {
            ["proposalId"] = proposal.Id,
            ["approvalId"] = proposal.ApprovalRequestId,
            ["status"] = proposal.Status,
            ["amount"] = proposal.Amount,
            ["currency"] = proposal.Currency,
            ["items"] = SupplierBillRecords(billId, null)
        };
        return InternalToolExecutionResponse.Succeeded(swedish ? "Betalningsförslaget är klart för granskning." :
            "The payment proposal is ready for review.", new() { ["result"] = result }, Metadata(request, "supplier_bill_accounting"));
    }

    private static string SupplierBillPaymentMessage(string reason, bool swedish)
    {
        string Text(string en, string sv) => swedish ? sv : en;
        return reason switch
        {
            SupplierBillPaymentReviewReasons.BillNotFound => Text("This supplier bill is unavailable in the active company.",
                "Leverantörsfakturan är inte tillgänglig i det aktiva företaget."),
            SupplierBillPaymentReviewReasons.NotPosted => Text("Verify accounting posting before preparing the payment proposal.",
                "Verifiera att fakturan är bokförd innan du förbereder betalningsförslaget."),
            SupplierBillPaymentReviewReasons.AuthorityUnavailable => Text("Check the company’s accounting setup or provider connection before preparing the payment proposal.",
                "Kontrollera företagets bokföringsinställningar eller leverantörsanslutning innan du förbereder betalningsförslaget."),
            SupplierBillPaymentReviewReasons.NotPayable => Text("The bill has no eligible amount to propose for payment.",
                "Fakturan har inget belopp som kan föreslås för betalning."),
            SupplierBillPaymentReviewReasons.ExistingProposal => Text("The bill already has an active payment proposal.",
                "Fakturan har redan ett aktivt betalningsförslag."),
            SupplierBillPaymentReviewReasons.ReconcileExport => Text("Check the existing payment export and settlement evidence before making another proposal.",
                "Granska den befintliga betalningsexporten och betalningsunderlaget innan du skapar ett nytt förslag."),
            SupplierBillPaymentReviewReasons.StaleReview => Text("The payment evidence changed. Review the current bill again before requesting a proposal.",
                "Betalningsunderlaget har ändrats. Granska den aktuella fakturan innan du begär ett förslag."),
            SupplierBillPaymentReviewReasons.ActorRequired => Text("Requesting a payment proposal requires an authorized Finance user and approval.",
                "En behörig ekonomianvändare och ett godkännande krävs för att begära ett betalningsförslag."),
            _ => Text("Payment proposal details are unavailable. Open the bill to see the current step.",
                "Betalningsförslaget är inte tillgängligt. Öppna fakturan för att se aktuellt steg.")
        };
    }

    private async Task<InternalToolExecutionResponse> PrepareOrSubmitSupplierBillAsync(
        InternalToolExecutionRequest request, Guid billId, bool submit, bool swedish, CancellationToken cancellationToken)
    {
        string Text(string en, string sv) => swedish ? sv : en;
        if (request.ActorUserId is not Guid actorUserId || actorUserId == Guid.Empty ||
            (submit && request.ApprovedRequestId.GetValueOrDefault() == Guid.Empty))
            return Failed(SupplierBillAccountingReasonCodes.ApprovalRequired, Text(
                "A verified finance actor and any required approval are needed for this action.",
                "Åtgärden kräver en verifierad ekonomianvändare och eventuellt godkännande."));

        var query = new GetSupplierBillAccountingQuery(request.CompanyId, billId);
        var state = await _supplierBillAccounting!.GetAsync(query, cancellationToken);
        var reference = await _supplierBillAccounting.GetReferenceDataAsync(query, cancellationToken);
        var requestedAccountId = ReadGuid(request.Payload, "costAccountId");
        var accountId = requestedAccountId ?? reference.SuggestedCostAccountId;
        var selectedAccount = reference.CostAccounts.FirstOrDefault(account => account.Id == accountId);
        var taxRuleKey = ReadString(request.Payload, "taxRuleKey");
        var taxRule = taxRuleKey is not null
            ? reference.TaxRules.FirstOrDefault(rule => string.Equals(rule.Key, taxRuleKey, StringComparison.Ordinal))
            : reference.ReviewedDocumentTaxAmount == 0m
                ? reference.TaxRules.Where(rule => rule.AmountMethod == CustomerInvoiceTaxMethodValues.Exempt)
                    .Take(2).ToArray() is [var unambiguous] ? unambiguous : null
                : null;
        var amount = ReadDecimal(request.Payload, "amount");
        if (!amount.HasValue && taxRule is not null)
        {
            amount = taxRule.AmountMethod == CustomerInvoiceTaxMethodValues.Exclusive
                ? reference.ReviewedDocumentTaxAmount is decimal tax ? reference.GrossAmount - tax : null
                : reference.GrossAmount;
        }

        var input = new SupplierBillAccountingInput(reference.DefaultPeriodId ?? Guid.Empty,
            reference.DefaultVoucherSeriesCode ?? string.Empty, null,
            [new(reference.BillNumber ?? billId.ToString("D"), amount ?? reference.GrossAmount,
                accountId ?? Guid.Empty, taxRule?.Key ?? string.Empty)]);
        var preview = await _supplierBillAccounting.PreviewAsync(new(request.CompanyId, billId, input, actorUserId), cancellationToken);
        var issues = preview.Issues.ToList();
        if (string.IsNullOrWhiteSpace(preview.SourceDocumentHash) && issues.All(issue =>
                issue.ReasonCode != SupplierBillAccountingReasonCodes.EvidenceRequired))
            issues.Add(new(SupplierBillAccountingReasonCodes.EvidenceRequired, "Link the supplier bill source document before submitting the accounting entry."));
        if (taxRule is null)
            issues.Add(new(SupplierBillAccountingReasonCodes.TaxRuleUnsupported, "Select a purchase tax rule supported by the bill evidence."));
        else if (!amount.HasValue)
            issues.Add(new(SupplierBillAccountingReasonCodes.AmountMismatch, "Provide the verified amount excluding tax for the selected tax rule."));
        else if (preview.IsReady && reference.ReviewedDocumentTaxAmount is decimal reviewedTax &&
                reviewedTax != preview.RecoverableTaxAmount + preview.NonRecoverableTaxAmount)
            issues.Add(new(SupplierBillAccountingReasonCodes.AmountMismatch, "The preview tax does not match the reviewed supplier bill tax amount."));

        var blockers = issues.Where(issue => issue.IsBlocking).DistinctBy(issue => issue.ReasonCode).ToArray();
        var ready = preview.IsReady && blockers.Length == 0;
        var expectedVersion = state.SourceVersion ?? 0L;
        if (submit)
        {
            if (!ready)
            {
                var issue = blockers.First();
                return Failed(issue.ReasonCode, SupplierBillIssueMessage(issue.ReasonCode, issue.Explanation, swedish));
            }
            if (ReadLong(request.Payload, "expectedVersion") is not long submittedVersion || submittedVersion < 0 ||
                !string.Equals(ReadString(request.Payload, "expectedPreviewHash"), preview.PayloadHash, StringComparison.Ordinal))
                return Failed(SupplierBillAccountingReasonCodes.VersionConflict, SupplierBillIssueMessage(
                    SupplierBillAccountingReasonCodes.VersionConflict, "The accounting preview changed. Prepare it again before submitting.", swedish));

            var submission = await _supplierBillAccounting.SubmitAsync(new(request.CompanyId, billId, input,
                submittedVersion, FormattableString.Invariant($"supplier-bill-submit:{billId:N}:v{submittedVersion}:{preview.PayloadHash}"),
                actorUserId, request.CorrelationId)
            {
                ExpectedPreviewHash = preview.PayloadHash,
                OriginatingAgentApprovalId = request.ApprovedRequestId
            }, cancellationToken);
            var approvalLink = $"/approvals?companyId={request.CompanyId:D}&approvalId={submission.ApprovalRequestId:D}";
            var submissionResult = new JsonObject
            {
                ["status"] = submission.State.Status,
                ["version"] = submission.State.SourceVersion,
                ["approvalId"] = submission.ApprovalRequestId,
                ["approvalStatus"] = submission.State.Approval?.Status,
                ["approvalPath"] = approvalLink,
                ["reusedApproval"] = submission.IsIdempotentReplay,
                ["items"] = SupplierBillRecords(billId, reference.BillNumber)
            };
            return InternalToolExecutionResponse.Succeeded(Text("The supplier bill accounting approval is available.",
                "Bokföringsgodkännandet för leverantörsfakturan är tillgängligt."), new() { ["result"] = submissionResult },
                Metadata(request, "supplier_bill_accounting"));
        }

        var result = new JsonObject
        {
            ["isReady"] = ready,
            ["status"] = state.Status,
            ["version"] = expectedVersion,
            ["proposedVersion"] = preview.SourceVersion,
            ["approvalId"] = state.Approval?.Id,
            ["approvalStatus"] = state.Approval?.Status,
            ["voucherNumber"] = state.VoucherNumber,
            ["hasSourceDocument"] = !string.IsNullOrWhiteSpace(preview.SourceDocumentHash),
            ["grossAmount"] = reference.GrossAmount,
            ["currency"] = reference.DocumentCurrency,
            ["baseCurrency"] = reference.BaseCurrency,
            ["reviewedDocumentTaxAmount"] = reference.ReviewedDocumentTaxAmount,
            ["period"] = reference.OpenPeriods.FirstOrDefault(period => period.Id == input.FiscalPeriodId)?.Name,
            ["voucherSeriesCode"] = reference.DefaultVoucherSeriesCode,
            ["taxRuleKey"] = taxRule?.Key,
            ["costAccountCode"] = selectedAccount?.Code,
            ["costAccountName"] = selectedAccount?.Name,
            ["costAccountEvidence"] = requestedAccountId is null && selectedAccount is not null
                ? reference.SuggestedCostAccountEvidence : null,
            ["journalLines"] = ready ? Serialize(preview.JournalLines.Select(line =>
                new { line.AccountCode, line.AccountName, line.DebitAmount, line.CreditAmount, line.Currency })) : null,
            ["issues"] = Serialize(blockers.Select(issue => new
            {
                issue.ReasonCode, issue.PolicyReasonCode,
                explanation = SupplierBillIssueMessage(issue.ReasonCode, issue.Explanation, swedish)
            })),
            ["costAccountOptions"] = accountId is null ? Serialize(reference.CostAccounts.Take(12).Select(account =>
                new { account.Id, account.Code, account.Name })) : null,
            ["taxRuleOptions"] = taxRule is null ? Serialize(reference.TaxRules.Take(12).Select(rule =>
                new { rule.Key, rule.DisplayName, rule.AmountMethod })) : null,
            ["submission"] = ready ? new JsonObject
            {
                ["billId"] = billId.ToString("D"),
                ["costAccountId"] = accountId,
                ["taxRuleKey"] = taxRule!.Key,
                ["amount"] = amount,
                ["expectedVersion"] = expectedVersion,
                ["expectedPreviewHash"] = preview.PayloadHash
            } : null,
            ["items"] = SupplierBillRecords(billId, reference.BillNumber)
        };
        return InternalToolExecutionResponse.Succeeded(ready
            ? Text("Supplier bill accounting preview is ready for review.", "Leverantörsfakturans bokföringsförslag är klart för granskning.")
            : Text("Supplier bill accounting needs more evidence or coding.", "Leverantörsfakturans bokföring behöver mer underlag eller kontering."),
            new() { ["result"] = result }, Metadata(request, "supplier_bill_accounting"));
    }

    private static JsonArray SupplierBillRecords(Guid billId, string? billNumber) => new(new JsonObject
    {
        ["recordType"] = "bill", ["recordId"] = billId.ToString("D"), ["reference"] = billNumber
    });

    private static string SupplierBillIssueMessage(string reasonCode, string english, bool swedish) =>
        reasonCode == SupplierBillAccountingReasonCodes.BillNotFound
            ? swedish ? "Leverantörsfakturan är inte tillgänglig i det aktiva företaget." : "This supplier bill is unavailable in the active company."
            : !swedish ? english : reasonCode switch
            {
                SupplierBillAccountingReasonCodes.BillNotApproved => "Slutför fakturans verksamhetsgranskning innan du förbereder bokföringsunderlaget.",
                SupplierBillAccountingReasonCodes.ConfigurationUnavailable => "Slutför bokföringsinställningarna för företaget.",
                SupplierBillAccountingReasonCodes.AuthorityUnavailable => "Företagets bokföringsläge tillåter inte bokföring i den interna huvudboken. Öppna fakturan för att fortsätta hos rätt leverantör.",
                SupplierBillAccountingReasonCodes.DuplicateBill => "Granska den möjliga dubbletten innan fakturan bokförs.",
                SupplierBillAccountingReasonCodes.CostAccountMissing or SupplierBillAccountingReasonCodes.CostAccountInvalid => "Välj ett aktivt kostnads- eller tillgångskonto för fakturadatumet.",
                SupplierBillAccountingReasonCodes.TaxRuleUnsupported => "Välj en momsregel som stöds av bokföringsprinciperna och fakturaunderlaget.",
                SupplierBillAccountingReasonCodes.AmountMismatch => "Kontrollera radbelopp, moms och totalsumma mot fakturaunderlaget.",
                SupplierBillAccountingReasonCodes.PeriodUnavailable => "Fakturadatumet måste ligga i en öppen bokföringsperiod.",
                SupplierBillAccountingReasonCodes.VoucherSeriesUnavailable => "Välj en aktiv verifikationsserie.",
                SupplierBillAccountingReasonCodes.AccountRoleMissing => "Ett obligatoriskt bokföringskonto saknas i företagets inställningar.",
                SupplierBillAccountingReasonCodes.EvidenceRequired => "Länka leverantörsfakturans källdokument innan bokföringsunderlaget skickas för godkännande.",
                SupplierBillAccountingReasonCodes.CurrencyConversionMissing => "Den verifierade växelkursen för fakturadatumet saknas eller har ändrats.",
                SupplierBillAccountingReasonCodes.AlreadyPosted => "Leverantörsfakturan är redan bokförd.",
                SupplierBillAccountingReasonCodes.VersionConflict or SupplierBillAccountingReasonCodes.ApprovalStale => "Bokföringsunderlaget har ändrats. Förhandsgranska den aktuella versionen igen.",
                SupplierBillAccountingReasonCodes.ApprovalPending => "Bokföringsunderlaget väntar på godkännande.",
                _ => "Öppna leverantörsfakturan för att granska bokföringsuppgifterna och underlaget."
            };
}
