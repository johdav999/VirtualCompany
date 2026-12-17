using System.Globalization;
using System.Resources;
using VirtualCompany.Web.Localization.Shared;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VirtualCompany.Web.Services;

public static partial class ApprovalPresentationFormatter
{
    private static readonly ResourceManager WorkspaceText = new(typeof(WorkspaceResources));
    private static readonly ResourceManager CommonText = new(typeof(CommonResources));

    private static string Text(string key) => WorkspaceText.GetString(key) ?? throw new MissingManifestResourceException(key);

    private static string Text(string key, params object[] arguments) => string.Format(CultureInfo.CurrentCulture, Text(key), arguments);

    public static ApprovalRequestViewModel Format(ApprovalRequestViewModel approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        if (IsCatalogPublication(approval))
        {
            approval.DisplayType = approval.DisplayTitle = Text("ApprovalCatalogPublication");
            approval.DisplayStatus = HumanizeStatus(approval.Status);
            approval.DisplayReference = approval.AffectedEntities
                .FirstOrDefault(entity => entity.EntityType == approval.TargetEntityType && entity.Label != entity.EntityType)?.Label
                ?? approval.Review?.Evidence.FirstOrDefault()?.Label ?? string.Empty;
            approval.DisplayReason = Text("ApprovalCatalogPublicationReason");
            approval.DisplayDecisionSummary = approval.Status == "approved"
                ? Text("ApprovalCatalogPublicationApproved") : approval.DisplayReason;
            approval.DisplayTrigger = Text("ApprovalCatalogPublication");
            approval.DisplayAmount = null;
            approval.DisplayPaymentActivity = null;
            return approval;
        }
        if (IsEmailSend(approval))
        {
            approval.DisplayType = Text("ApprovalEmailSend");
            approval.DisplayTitle = Text("ApprovalEmailSend");
            approval.DisplayStatus = HumanizeStatus(approval.Status);
            approval.DisplayReference = ReadEmailPreview(approval)?.Subject ?? string.Empty;
            approval.DisplayReason = Text("ApprovalEmailReviewPrompt");
            approval.DisplayDecisionSummary = Text("ApprovalEmailDeliveryNotice");
            approval.DisplayTrigger = ResolveTrigger(approval);
            return approval;
        }
        if (approval.TargetEntityType is "marketing_channel_action" or "marketing_video_review")
        {
            var publishing = approval.TargetEntityType == "marketing_channel_action";
            approval.DisplayType = publishing ? Text("ApprovalMarketingPublication") : Text("ApprovalVideoCreativeReview");
            approval.DisplayTitle = publishing ? Text("ApprovalMarketingPublicationPending") : Text("ApprovalVideoVersionPending");
            approval.DisplayStatus = HumanizeStatus(approval.Status);
            approval.DisplayReference = approval.AffectedDataSummary;
            approval.DisplayReason = publishing ? Text("ApprovalMarketingPublicationReason") : Text("ApprovalVideoVersionReason");
            approval.DisplayDecisionSummary = publishing ? Text("ApprovalMarketingPublicationDecision") : Text("ApprovalVideoVersionDecision");
            approval.DisplayTrigger = Text("ApprovalMarketingReviewTrigger");
            approval.DisplayAmount = null;
            approval.DisplayPaymentActivity = null;
            return approval;
        }
        if (approval.TargetEntityType == "customer_invoice_draft")
        {
            approval.DisplayType = Text("ApprovalCustomerInvoice");
            approval.DisplayTitle = approval.Status == "pending" ? Text("ApprovalCustomerInvoicePending") : Text("ApprovalCustomerInvoiceReview");
            approval.DisplayStatus = HumanizeStatus(approval.Status);
            approval.DisplayReference = Text("ApprovalInvoiceDraftReference", approval.TargetEntityId);
            approval.DisplayAmount = TryGetDecimal(approval.ThresholdContext, "grossTotal") is decimal total
                ? $"{total:0.##} {TryReadString(approval.ThresholdContext, "currency")}" : null;
            approval.DisplayReason = Text("ApprovalCustomerInvoiceReason");
            approval.DisplayDecisionSummary = Text("ApprovalCustomerInvoiceDecision");
            approval.DisplayPaymentActivity = null;
            approval.DisplayTrigger = Text("ApprovalCustomerInvoiceTrigger");
            return approval;
        }

        if (approval.ApprovalType == "planning_work_review")
        {
            approval.DisplayType = Text("ApprovalOwnedFollowUp");
            approval.DisplayTitle = approval.Status == "pending" ? Text("ApprovalOwnedFollowUpPending") : Text("ApprovalOwnedFollowUpReview");
            approval.DisplayStatus = HumanizeStatus(approval.Status);
            approval.DisplayReference = approval.AffectedEntities.FirstOrDefault(x => x.EntityType == "task")?.Label ?? Text("ApprovalRecordedFollowUp");
            approval.DisplayReason = Text("ApprovalOwnedFollowUpReason");
            approval.DisplayDecisionSummary = Text("ApprovalOwnedFollowUpDecision");
            approval.DisplayTrigger = Text("ApprovalOwnedFollowUpTrigger");
            approval.DisplayAmount = null;
            approval.DisplayPaymentActivity = null;
            return approval;
        }

        if (approval.TargetEntityType == "annual_plan_version")
        {
            approval.DisplayType = Text("ApprovalAnnualPlan");
            approval.DisplayTitle = approval.Status == "pending" ? Text("ApprovalAnnualPlanPending") : Text("ApprovalAnnualPlanReview");
            approval.DisplayStatus = HumanizeStatus(approval.Status);
            approval.DisplayReference = approval.Review?.Comparison.FirstOrDefault(x => x.Field == "Annual version")?.Proposed ?? Text("ApprovalRecordedAnnualVersion");
            approval.DisplayReason = Text("ApprovalAnnualPlanReason");
            approval.DisplayDecisionSummary = Text("ApprovalAnnualPlanDecision");
            approval.DisplayTrigger = Text("ApprovalAnnualPlanTrigger");
            approval.DisplayAmount = null;
            approval.DisplayPaymentActivity = null;
            return approval;
        }

        var financeActionTitle = approval.TargetEntityType == "action"
            ? FinanceActionTitle(approval.ActionToolName ?? TryReadString(approval.ThresholdContext, "toolName"))
            : null;
        if (financeActionTitle is not null)
        {
            var posting = financeActionTitle == "ApprovalSupplierBillPosting";
            approval.DisplayType = Text(financeActionTitle);
            approval.DisplayTitle = approval.DisplayType;
            approval.DisplayStatus = HumanizeStatus(approval.Status);
            approval.DisplayReference = posting ? ResolveReference(approval, "Bill") : approval.AffectedDataSummary;
            approval.DisplayAmount = ResolveAmount(approval);
            approval.DisplayReason = Text(posting ? "ApprovalSupplierBillPostingReason" : "ApprovalFinanceActionReviewReason");
            approval.DisplayDecisionSummary = Text(posting ? "ApprovalSupplierBillPostingDecision" : "ApprovalFinanceActionReviewDecision");
            approval.DisplayTrigger = ResolveTrigger(approval);
            approval.DisplayPaymentActivity = null;
            return approval;
        }

        var displayType = ResolveDisplayType(approval);
        var reference = ResolveReference(approval, displayType);
        var amount = ResolveAmount(approval);
        var reason = ResolveReason(approval);
        var scenario = ResolveScenario(approval);
        var counterparty = ResolveCounterparty(approval);
        var paymentActivity = ResolvePaymentActivity(approval);
        var statusNote = ResolveStatusNote(approval);

        approval.DisplayType = Text("Approval" + displayType);
        approval.DisplayTitle = Text("ApprovalTypeRequiresApproval", approval.DisplayType);
        approval.DisplayStatus = HumanizeStatus(approval.Status);
        approval.DisplayReference = reference;
        approval.DisplayAmount = amount;
        approval.DisplayReason = reason;
        approval.DisplayDecisionSummary = BuildDecisionSummary(reference, amount, reason);
        approval.DisplayTrigger = ResolveTrigger(approval);
        approval.DisplayScenario = scenario;
        approval.DisplayCounterparty = counterparty;
        approval.DisplayPaymentActivity = paymentActivity;
        approval.DisplayStatusNote = statusNote;

        return approval;
    }

    public static List<ApprovalRequestViewModel> Format(IEnumerable<ApprovalRequestViewModel> approvals) =>
        approvals.Select(Format).ToList();

    private static string? FinanceActionTitle(string? tool) => tool?.ToLowerInvariant() switch
    {
        "finance.supplier_bills.post_approved_accounting" => "ApprovalSupplierBillPosting",
        "finance.subscriptions.confirm_bill_match" or "finance.subscriptions.link_receipt" => "ApprovalSubscriptionEvidence",
        "finance.transactions.decide_import_conflict" or "finance.transactions.propose_reconciliation" or
            "finance.transactions.apply_reconciliation" => "ApprovalTransactionReview",
        "finance.issues.track_follow_up" or "finance.issues.update_follow_up" => "ApprovalFinanceIssueFollowUp",
        "finance.payments.prepare_batch" or "finance.payments.submit_batch_review" => "ApprovalPaymentBatchPreparation",
        "finance.payments.match_confirmed_settlement" => "ApprovalPaymentSettlementMatching",
        _ => null
    };

    internal static bool IsCatalogPublication(ApprovalRequestViewModel approval) =>
        string.Equals(approval.TargetEntityType, "catalog_offering_revision", StringComparison.OrdinalIgnoreCase);

    internal static bool IsEmailSend(ApprovalRequestViewModel approval) => approval.TargetEntityType == "action" &&
        (approval.ActionToolName ?? TryReadString(approval.ThresholdContext, "toolName")) == "mailbox.send_draft";

    internal static bool IsSupplierBillPosting(ApprovalRequestViewModel approval) => approval.TargetEntityType == "action" &&
        FinanceActionTitle(approval.ActionToolName ?? TryReadString(approval.ThresholdContext, "toolName")) == "ApprovalSupplierBillPosting";

    internal static ApprovedEmailPreview? ReadEmailPreview(ApprovalRequestViewModel approval)
    {
        if (!IsEmailSend(approval) || approval.Review?.Comparison is not { } fields)
            return null;

        var sender = Read("sender");
        var recipient = Read("recipient");
        var subject = Read("subject");
        var body = Read("body");
        return sender is not null && recipient is not null && subject is not null && body is not null
            ? new(sender, recipient, subject, body) : null;

        string? Read(string key) => fields.FirstOrDefault(field => field.Key == key)?.Proposed;
    }

    internal sealed record ApprovedEmailPreview(string Sender, string Recipient, string Subject, string Body);

    private static string ResolveDisplayType(ApprovalRequestViewModel approval)
    {
        if (approval.TargetEntityType == "supplier_bill_accounting" ||
            TryReadString(approval.ThresholdContext, "billNumber") is not null ||
            approval.AffectedEntities.Any(x => string.Equals(x.EntityType, "bill", StringComparison.OrdinalIgnoreCase)) ||
            approval.AffectedDataSummary.Contains("SIM-BILL-", StringComparison.OrdinalIgnoreCase))
        {
            return "Bill";
        }

        if (approval.TargetEntityType is "customer_invoice_accounting" or "customer_invoice_draft" ||
            approval.ApprovalType == "invoice_review" ||
            TryReadString(approval.ThresholdContext, "invoiceNumber") is not null ||
            approval.AffectedEntities.Any(x => string.Equals(x.EntityType, "invoice", StringComparison.OrdinalIgnoreCase)) ||
            approval.AffectedDataSummary.Contains("SIM-INV-", StringComparison.OrdinalIgnoreCase))
        {
            return "Invoice";
        }

        return "Payment";
    }

    private static string ResolveReference(ApprovalRequestViewModel approval, string displayType)
    {
        var explicitReference = FirstNonEmpty(
            TryReadString(approval.ThresholdContext, "billNumber", "invoiceNumber"),
            ExtractReference(approval.AffectedDataSummary),
            approval.AffectedEntities
                .Select(entity => ExtractReference(entity.Label))
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)));

        if (!string.IsNullOrWhiteSpace(explicitReference))
        {
            return explicitReference!;
        }

        return displayType switch
        {
            "Bill" => Text("ApprovalBillReferenceMissing"),
            "Invoice" => Text("ApprovalInvoiceReferenceMissing"),
            _ => Text("ApprovalReferenceMissing")
        };
    }

    private static string? ResolveAmount(ApprovalRequestViewModel approval)
    {
        var amount = TryGetDecimal(approval.ThresholdContext, "amount") ??
            TryGetDecimal(approval.ThresholdContext, "invoiceAmount");
        var currency = TryReadString(approval.ThresholdContext, "currency", "invoiceCurrency");

        if (amount.HasValue && !string.IsNullOrWhiteSpace(currency))
        {
            return $"{amount.Value:0.##} {currency}";
        }

        var match = AmountRegex().Match(approval.AffectedDataSummary);
        return match.Success
            ? $"{match.Groups["amount"].Value} {match.Groups["currency"].Value}"
            : null;
    }

    private static string ResolveReason(ApprovalRequestViewModel approval)
    {
        var combinedText = string.Join(
            " ",
            new[]
            {
                approval.RationaleSummary,
                approval.ThresholdSummary,
                approval.DecisionSummary
            }.Where(value => !string.IsNullOrWhiteSpace(value)));

        if (combinedText.Contains("threshold", StringComparison.OrdinalIgnoreCase) ||
            combinedText.Contains("exceed", StringComparison.OrdinalIgnoreCase) ||
            approval.ThresholdContext.Count > 0)
        {
            return Text("ApprovalExceedsLimit");
        }

        return Text("ApprovalApprovalRequired");
    }

    private static string BuildDecisionSummary(string reference, string? amount, string reason)
    {
        if (!string.IsNullOrWhiteSpace(amount))
        {
            return Text("ApprovalPaymentAmountDecision", amount, reference, reason.ToLower(CultureInfo.CurrentUICulture));
        }

        return Text("ApprovalPaymentReferenceDecision", reference, reason.ToLower(CultureInfo.CurrentUICulture));
    }

    private static string ResolveTrigger(ApprovalRequestViewModel approval)
    {
        if (string.Equals(approval.RequestedByActorType, "system", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(approval.RequestedByActorType, "agent", StringComparison.OrdinalIgnoreCase))
        {
            return Text("ApprovalAutomaticTrigger");
        }

        return Text("ApprovalManualTrigger");
    }

    private static string? ResolveScenario(ApprovalRequestViewModel approval)
    {
        var scenario = FirstNonEmpty(
            TryReadString(approval.ThresholdContext, "scenario", "invoiceScenario"),
            TryReadString(approval.ThresholdContext, "thresholdCase"));

        return string.IsNullOrWhiteSpace(scenario)
            ? null
            : scenario!.Trim().ToUpperInvariant();
    }

    private static string? ResolveCounterparty(ApprovalRequestViewModel approval)
    {
        var explicitCounterparty = FirstNonEmpty(
            TryReadString(approval.ThresholdContext, "vendorName", "counterpartyName", "supplierName", "customerName"),
            ExtractLabeledValue(approval.AffectedDataSummary, "Counterparty"));

        return string.IsNullOrWhiteSpace(explicitCounterparty) ? null : explicitCounterparty;
    }

    private static string? ResolvePaymentActivity(ApprovalRequestViewModel approval)
    {
        var explicitSummary = ExtractLabeledValue(approval.AffectedDataSummary, "Payment activity");
        if (!string.IsNullOrWhiteSpace(explicitSummary))
        {
            return explicitSummary;
        }

        var transactionCount = TryGetNestedInt(approval.ThresholdContext, "relatedPaymentContext", "transactionCount");
        if (!transactionCount.HasValue || transactionCount.Value <= 0)
        {
            return null;
        }

        var totalPaidAmount = TryGetNestedDecimal(approval.ThresholdContext, "relatedPaymentContext", "totalPaidAmount");
        var currency = FirstNonEmpty(
            TryGetNestedString(approval.ThresholdContext, "relatedPaymentContext", "currency"),
            TryReadString(approval.ThresholdContext, "currency", "invoiceCurrency"));

        return totalPaidAmount.HasValue && !string.IsNullOrWhiteSpace(currency)
            ? Text("ApprovalTransactionTotal", transactionCount.Value, totalPaidAmount.Value, currency!)
            : Text("ApprovalRelatedTransactions", transactionCount.Value);
    }

    private static string? ResolveStatusNote(ApprovalRequestViewModel approval)
    {
        var status = FirstNonEmpty(
            TryReadString(approval.ThresholdContext, "status", "invoiceStatus"),
            ExtractLabeledValue(approval.AffectedDataSummary, "Status"));

        if (string.IsNullOrWhiteSpace(status))
        {
            return null;
        }

        return HumanizeToken(status!);
    }

    private static string HumanizeStatus(string status)
    {
        var known = SharedStatusPresenter.Resolve(status);
        return known.IsKnown ? CommonText.GetString(known.ResourceKey) ?? HumanizeToken(status) : HumanizeToken(status);
    }

    private static string HumanizeToken(string value)
    {
        var normalized = value.Replace('_', ' ').Replace('-', ' ').Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(normalized.ToLowerInvariant());
    }

    private static string? TryReadString(IReadOnlyDictionary<string, JsonNode?>? nodes, params string[] keys)
    {
        if (nodes is null)
        {
            return null;
        }

        foreach (var key in keys)
        {
            if (!nodes.TryGetValue(key, out var node) || node is null)
            {
                continue;
            }

            if (node is JsonValue value && value.TryGetValue<string>(out var stringValue) && !string.IsNullOrWhiteSpace(stringValue))
            {
                return stringValue.Trim();
            }

            var text = node.ToJsonString().Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }

        return null;
    }

    private static decimal? TryGetDecimal(IReadOnlyDictionary<string, JsonNode?>? nodes, string key)
    {
        if (nodes is null || !nodes.TryGetValue(key, out var node) || node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<decimal>(out var number))
        {
            return number;
        }

        return value.TryGetValue<string>(out var text) &&
            decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out number)
            ? number
            : null;
    }

    private static int? TryGetNestedInt(IReadOnlyDictionary<string, JsonNode?>? nodes, string parentKey, string childKey)
    {
        if (!TryGetNestedNode(nodes, parentKey, childKey, out var node) || node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<int>(out var number))
        {
            return number;
        }

        return value.TryGetValue<string>(out var text) &&
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number)
            ? number
            : null;
    }

    private static decimal? TryGetNestedDecimal(IReadOnlyDictionary<string, JsonNode?>? nodes, string parentKey, string childKey)
    {
        if (!TryGetNestedNode(nodes, parentKey, childKey, out var node) || node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<decimal>(out var number))
        {
            return number;
        }

        return value.TryGetValue<string>(out var text) &&
            decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out number)
            ? number
            : null;
    }

    private static string? TryGetNestedString(IReadOnlyDictionary<string, JsonNode?>? nodes, string parentKey, string childKey)
    {
        if (!TryGetNestedNode(nodes, parentKey, childKey, out var node))
        {
            return null;
        }

        if (node is JsonValue value && value.TryGetValue<string>(out var stringValue) && !string.IsNullOrWhiteSpace(stringValue))
        {
            return stringValue.Trim();
        }

        var text = node?.ToJsonString().Trim().Trim('"');
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static bool TryGetNestedNode(IReadOnlyDictionary<string, JsonNode?>? nodes, string parentKey, string childKey, out JsonNode? result)
    {
        result = null;
        if (nodes is null || !nodes.TryGetValue(parentKey, out var parent) || parent is not JsonObject parentObject)
        {
            return false;
        }

        return parentObject.TryGetPropertyValue(childKey, out result) && result is not null;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private static string? ExtractReference(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var match = ReferenceRegex().Match(value);
        return match.Success ? match.Value : null;
    }

    private static string? ExtractLabeledValue(string? source, string label)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        var parts = source.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.StartsWith(label + ":", StringComparison.OrdinalIgnoreCase))
            {
                return part[(label.Length + 1)..].Trim();
            }
        }

        return null;
    }

    [GeneratedRegex(@"SIM-(INV|BILL)-[A-Z0-9-]+", RegexOptions.IgnoreCase)]
    private static partial Regex ReferenceRegex();

    [GeneratedRegex(@"Amount:\s*(?<amount>[0-9]+(?:[.,][0-9]+)?)\s+(?<currency>[A-Z]{3})", RegexOptions.IgnoreCase)]
    private static partial Regex AmountRegex();
}
