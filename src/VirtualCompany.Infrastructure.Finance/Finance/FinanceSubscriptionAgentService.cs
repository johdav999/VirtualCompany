using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using static VirtualCompany.Application.Finance.SupplierSubscriptionAgentToolIds;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinanceSubscriptionAgentService(ISupplierSubscriptionService subscriptions,
    ISupplierSubscriptionIntakeProposalService discovery, IFinanceOperationalReportService operationalReports,
    VirtualCompanyDbContext db, TimeProvider time) : IFinanceSubscriptionAgentService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const int PageSize = 25;

    public async Task<InternalToolExecutionResponse> ExecuteAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        var tool = request.ToolName;
        if (request.CompanyId == Guid.Empty || request.Scope != "finance" || !Contains(tool) ||
            request.ActionKind != ActionFor(tool) || string.Equals(tool, PreviewChange, StringComparison.Ordinal) && request.ActorUserId.GetValueOrDefault() == Guid.Empty)
            return Failure("finance_subscription_action_unavailable", "This subscription action is unavailable.",
                "Den här abonnemangsåtgärden är inte tillgänglig.");

        try
        {
            return tool switch
            {
                ListAgreements => await ListAgreementsAsync(request, ct),
                ReadAgreement => await ReadAgreementAsync(request, ct),
                ListDiscovery => await ListDiscoveryAsync(request, ct),
                ReadDiscovery => await ReadDiscoveryAsync(request, ct),
                ReadBillMatch => await ReadBillMatchAsync(request, ct),
                ReviewCostChanges => await ReviewCostsAsync(request, ct),
                PreviewChange => await PreviewChangeAsync(request, ct),
                ConfirmBillMatch or LinkReceipt => await ApplyReviewedMatchAsync(request, ct),
                ForecastCharges => await ForecastChargesAsync(request, ct),
                _ => throw new ArgumentOutOfRangeException(nameof(request))
            };
        }
        catch (UnauthorizedAccessException)
        {
            return Failure("finance_subscription_access_unavailable", "Subscription evidence is unavailable for this company.",
                "Underlag för abonnemang är inte tillgängligt för det här företaget.");
        }
        catch (SupplierSubscriptionReviewedActionException ex)
        {
            return ex.ReasonCode == "finance_subscription_review_stale"
                ? Failure(ex.ReasonCode, "The bill, agreement, match, or receipt changed. Review the current evidence before requesting approval.",
                    "Fakturan, avtalet, matchningen eller kvittot ändrades. Granska aktuellt underlag innan du begär godkännande.")
                : Failure(ex.ReasonCode, "The exact reviewed subscription action is unavailable.",
                    "Den granskade abonnemangsåtgärden är inte tillgänglig.");
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or JsonException)
        {
            return Failure("finance_subscription_invalid_input", "Check the subscription details and try again.",
                "Kontrollera abonnemangsuppgifterna och försök igen.");
        }
    }

    private async Task<InternalToolExecutionResponse> ListAgreementsAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        var status = Value(request, "status", 32);
        if (status is not null && !SupplierSubscriptionStatuses.IsSupported(status))
            throw new ArgumentException("status");
        var rows = await subscriptions.GetAsync(new GetSupplierSubscriptionsQuery(request.CompanyId, status, Value(request, "search", 120)), ct);
        var agreements = rows.Take(PageSize).Select(item => new
        {
            item.Id, item.SupplierName, item.Name, item.Currency, item.ExpectedAmount, item.Cadence,
            item.Status, item.Health, item.NextExpectedBillDateUtc, item.ReviewCount,
            Path = AgreementPath(request.CompanyId, item.Id)
        }).ToArray();
        return Success(request.CompanyId, Text("Supplier subscription agreements", "Leverantörsabonnemang"),
            new { Agreements = agreements, TotalCount = rows.Count, HasMore = rows.Count > agreements.Length },
            AgreementPath(request.CompanyId), agreements.Select(item => new Link(item.Id, "supplier_subscription", item.Name)));
    }

    private async Task<InternalToolExecutionResponse> ReadAgreementAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        var agreement = await subscriptions.GetAsync(new GetSupplierSubscriptionQuery(request.CompanyId, Id(request, "subscriptionId")), ct);
        if (agreement is null) return Missing();
        var matches = agreement.Matches.Take(PageSize).Select(match => Match(request.CompanyId, match)).ToArray();
        return Success(request.CompanyId, Text("Subscription terms and bill history reviewed.", "Abonnemangsvillkor och fakturahistorik har granskats."),
            new { Agreement = Agreement(agreement), Matches = matches, TotalMatchCount = agreement.Matches.Count,
                ContractPath = DocumentPath(request.CompanyId, agreement.ContractDocumentId) },
            AgreementPath(request.CompanyId, agreement.Id), [new(agreement.Id, "supplier_subscription", agreement.Name)]);
    }

    private async Task<InternalToolExecutionResponse> ListDiscoveryAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        var status = Value(request, "status", 32);
        if (status is not null && !SupplierSubscriptionIntakeProposalStatuses.IsSupported(status))
            throw new ArgumentException("status");
        var rows = await discovery.GetAsync(new GetSupplierSubscriptionIntakeProposalsQuery(request.CompanyId, status, Value(request, "search", 120)), ct);
        var proposals = rows.Take(PageSize).Select(item => new
        {
            item.Id, item.SupplierName, item.AgreementName, item.Currency, item.ExpectedAmount, item.Cadence,
            item.Status, item.Classification, item.ConfidenceScore, item.UpdatedUtc, Path = ProposalPath(request.CompanyId, item.Id)
        }).ToArray();
        return Success(request.CompanyId, Text("Discovered supplier agreements", "Upptäckta leverantörsavtal"),
            new { Proposals = proposals, TotalCount = rows.Count, HasMore = rows.Count > proposals.Length },
            AgreementPath(request.CompanyId), proposals.Select(item => new Link(item.Id, "supplier_subscription_proposal", item.AgreementName)));
    }

    private async Task<InternalToolExecutionResponse> ReadDiscoveryAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        var item = await discovery.GetAsync(new GetSupplierSubscriptionIntakeProposalQuery(request.CompanyId, Id(request, "proposalId")), ct);
        if (item is null) return Missing();
        return Success(request.CompanyId, Text("The discovered agreement and its review status were read.",
            "Det upptäckta avtalet och dess granskningsstatus har lästs."), new
        {
            Proposal = new { item.Id, item.SupplierName, item.Terms, item.Status, item.Classification,
                item.ConfidenceScore, item.SourceDocumentId, item.DecidedUtc, item.UpdatedUtc, item.AcceptedSubscriptionId },
            SourceDocumentPath = DocumentPath(request.CompanyId, item.SourceDocumentId),
            RequiresReview = item.Status is SupplierSubscriptionIntakeProposalStatuses.Detected or
                SupplierSubscriptionIntakeProposalStatuses.NeedsReview or SupplierSubscriptionIntakeProposalStatuses.Failed
        }, ProposalPath(request.CompanyId, item.Id), [new(item.Id, "supplier_subscription_proposal", item.Terms.Name)]);
    }

    private async Task<InternalToolExecutionResponse> ReadBillMatchAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        var billId = Id(request, "billId");
        var subscriptionId = OptionalId(request, "subscriptionId");
        var preview = await subscriptions.PreviewBillAsync(new(request.CompanyId, billId), ct);
        var context = preview.Recorded;
        if (context.Status == "not_found") return Missing();
        if (subscriptionId is Guid expected && await subscriptions.GetAsync(new GetSupplierSubscriptionQuery(request.CompanyId, expected), ct) is null)
            return Missing();
        var actions = request.ActorUserId is Guid actor
            ? await subscriptions.ReadReviewedActionsAsync(new(request.CompanyId, billId, subscriptionId, actor, request.AgentId), ct)
            : [];
        return Success(request.CompanyId, Text("Supplier bill matching and receipt evidence were checked.",
            "Fakturamatchning och kvittounderlag har kontrollerats."), new
        {
            context.Status,
            RecordedMatch = context.Match is { } recorded ? Match(request.CompanyId, recorded) : null,
            ReviewableActions = actions,
            Suggestions = context.Suggestions.Take(PageSize).Select(match => Match(request.CompanyId, match)).ToArray(),
            Candidates = preview.Candidates.Select(item => new { item.SubscriptionId, item.Agreement, item.ExpectedBillUtc,
                item.ExpectedAmount, item.ActualAmount, item.Currency, item.ConfidenceScore, item.WithinAutomaticThreshold,
                Path = AgreementPath(request.CompanyId, item.SubscriptionId) }).ToArray()
        }, BillPath(request.CompanyId, billId), [new(billId, "bill", context.Match?.BillNumber)]);
    }

    private async Task<InternalToolExecutionResponse> ApplyReviewedMatchAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        if (request.ApprovedRequestId is not Guid approval || request.ActorUserId is not Guid actor)
            return Failure("finance_subscription_review_required", "Open the approval for this subscription action.",
                "Öppna godkännandet för den här abonnemangsåtgärden.");
        var bill = Id(request, "billId");
        var agreement = Id(request, "subscriptionId");
        var confirm = request.ToolName == ConfirmBillMatch;
        var result = await subscriptions.ApplyReviewedActionAsync(new(request.CompanyId, bill, agreement,
            confirm ? Id(request, "matchId") : null, confirm ? null : Id(request, "documentId"),
            Required(request, "expectedEvidenceHash", 64), actor, request.AgentId, approval, request.ExecutionId), ct);
        var match = confirm ? result.Match : result.Suggestions.FirstOrDefault(item =>
            item.SubscriptionId == agreement && item.BillId == bill && item.MatchMethod == SupplierSubscriptionMatchMethods.ReceiptEvidence);
        return Success(request.CompanyId, confirm ? Text("The reviewed subscription bill match was confirmed.",
                "Den granskade matchningen mot abonnemanget har bekräftats.")
            : Text("The reviewed PDF receipt was linked for match review.", "Det granskade PDF-kvittot länkades för matchningsgranskning."),
            new { BillId = bill, SubscriptionId = agreement, result.Status, Match = match is null ? null : Match(request.CompanyId, match),
                AgreementPath = AgreementPath(request.CompanyId, agreement) }, BillPath(request.CompanyId, bill),
            [new(bill, "bill", match?.BillNumber)]);
    }

    private async Task<InternalToolExecutionResponse> PreviewChangeAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        var agreement = await subscriptions.GetAsync(new GetSupplierSubscriptionQuery(request.CompanyId, Id(request, "subscriptionId")), ct);
        if (agreement is null) return Missing();
        var revision = DateTimeOffset.Parse(Required(request, "expectedUpdatedUtc", 40), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal).UtcDateTime;
        if (agreement.UpdatedUtc.Ticks != revision.Ticks)
            return Failure("finance_subscription_stale_terms", "The agreement changed. Read the current terms before preparing a change.",
                "Avtalet ändrades. Läs de aktuella villkoren innan du förbereder en ändring.");
        var action = Required(request, "action", 20);
        var reason = Required(request, "reason", 500);
        var next = (action, agreement.Status) switch
        {
            ("activate", SupplierSubscriptionStatuses.Draft) or ("resume", SupplierSubscriptionStatuses.Paused) =>
                SupplierSubscriptionStatuses.Active,
            ("pause", SupplierSubscriptionStatuses.Active) => SupplierSubscriptionStatuses.Paused,
            ("cancel", SupplierSubscriptionStatuses.Active or SupplierSubscriptionStatuses.Paused) =>
                SupplierSubscriptionStatuses.Cancelled,
            ("amend_terms", SupplierSubscriptionStatuses.Draft or SupplierSubscriptionStatuses.Active or SupplierSubscriptionStatuses.Paused) =>
                agreement.Status,
            _ => null
        };
        if (next is null)
            return Failure("finance_subscription_change_unavailable", "The current agreement status does not allow that proposal.",
                "Avtalets aktuella status tillåter inte det förslaget.");

        var current = Terms(agreement);
        var proposed = current;
        if (action == "amend_terms")
        {
            if (request.Payload.GetValueOrDefault("terms") is not JsonObject fields || fields.Count == 0)
                throw new ArgumentException("terms");
            proposed = current with
            {
                ExpectedAmount = Decimal(fields, "expectedAmount") ?? current.ExpectedAmount,
                AmountTolerance = Decimal(fields, "amountTolerance") ?? current.AmountTolerance,
                Cadence = fields["cadence"]?.GetValue<string>() ?? current.Cadence,
                BillingDay = fields["billingDay"]?.GetValue<int>() ?? current.BillingDay,
                NextExpectedBillDate = ReadDate(fields["nextExpectedBillDate"]) ?? current.NextExpectedBillDate,
                EndDate = ReadDate(fields["endDate"]) ?? current.EndDate,
                DateToleranceDays = fields["dateToleranceDays"]?.GetValue<int>() ?? current.DateToleranceDays,
                NoticePeriodDays = fields["noticePeriodDays"]?.GetValue<int>() ?? current.NoticePeriodDays,
                AutoRenews = fields["autoRenews"]?.GetValue<bool>() ?? current.AutoRenews
            };
            // Validate the proposed terms with the same domain constructor used by the agreement register.
            _ = new SupplierSubscription(agreement.Id, request.CompanyId, agreement.CounterpartyId, agreement.Name,
                agreement.Currency, proposed.ExpectedAmount, proposed.Cadence, proposed.BillingDay, agreement.StartDateUtc,
                proposed.NextExpectedBillDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), proposed.AmountTolerance,
                proposed.DateToleranceDays, proposed.EndDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                agreement.ContractReference, agreement.Description, proposed.NoticePeriodDays, proposed.AutoRenews,
                agreement.ContractDocumentId, agreement.Status);
            if (proposed == current) throw new ArgumentException("terms");
        }
        else if (request.Payload.ContainsKey("terms"))
        {
            throw new ArgumentException("terms");
        }

        return Success(request.CompanyId, Text("Subscription change prepared for review.", "Abonnemangsändringen har förberetts för granskning."),
            new { Agreement = Agreement(agreement), Action = action, Reason = reason, Current = current, Proposed = proposed,
                CurrentStatus = agreement.Status, ProposedStatus = next, ExpectedUpdatedUtc = AsUtc(agreement.UpdatedUtc),
                RequiresHumanReview = true, Outcome = "preview_only" },
            AgreementPath(request.CompanyId, agreement.Id), [new(agreement.Id, "supplier_subscription", agreement.Name)]);
    }

    private static object Agreement(SupplierSubscriptionDetailDto value) => new
    {
        value.Id, value.CounterpartyId, value.SupplierName, value.Name, value.ContractReference, value.ContractDocumentId,
        value.Currency, value.Status, value.Health, UpdatedUtc = AsUtc(value.UpdatedUtc), Terms = Terms(value),
        value.StartDateUtc, SourceProposalId = value.SourceEvidence?.ProposalId
    };

    private static object Match(Guid company, SupplierSubscriptionMatchDto value) => new
    {
        value.Id, value.SubscriptionId, value.BillId, value.BillNumber, value.ExpectedBillDateUtc, value.PeriodStartUtc,
        value.PeriodEndUtc, value.ExpectedAmount, value.ActualAmount, value.AmountVariance, value.Currency,
        value.Status, value.MatchMethod, value.ConfidenceScore, value.DecidedUtc, Path = BillPath(company, value.BillId)
    };

    private static SubscriptionTerms Terms(SupplierSubscriptionDetailDto item) => new(
        item.ExpectedAmount, item.AmountTolerance, item.Cadence, item.BillingDay, DateOnly.FromDateTime(item.NextExpectedBillDateUtc),
        item.EndDateUtc is DateTime end ? DateOnly.FromDateTime(end) : null, item.DateToleranceDays, item.NoticePeriodDays, item.AutoRenews);

    private static DateTime AsUtc(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc);
    private static string AgreementPath(Guid company, Guid? id = null) =>
        $"/finance/supplier-subscriptions?companyId={company:D}" + (id is Guid selected ? $"&subscriptionId={selected:D}" : "");
    private static string ProposalPath(Guid company, Guid id) => $"{AgreementPath(company)}&proposalId={id:D}";
    private static string BillPath(Guid company, Guid id) => $"/finance/supplier-bills/{id:D}?companyId={company:D}";
    private static string? DocumentPath(Guid company, Guid? id) =>
        id is Guid document ? $"/company-documents/{document:D}?companyId={company:D}" : null;

    private static Guid Id(InternalToolExecutionRequest request, string key) =>
        OptionalId(request, key) ?? throw new ArgumentException(key);
    private static Guid? OptionalId(InternalToolExecutionRequest request, string key) =>
        request.Payload.GetValueOrDefault(key) is JsonNode value
            ? Guid.TryParse(value.ToString(), out var id) && id != Guid.Empty ? id : throw new ArgumentException(key) : null;
    private static string Required(InternalToolExecutionRequest request, string key, int max) =>
        Value(request, key, max) ?? throw new ArgumentException(key);
    private static string? Value(InternalToolExecutionRequest request, string key, int max) =>
        request.Payload.GetValueOrDefault(key) is JsonNode node
            ? node is JsonValue value && value.TryGetValue<string>(out var text) && text.Trim().Length is > 0 && text.Trim().Length <= max
                ? text.Trim() : throw new ArgumentException(key) : null;
    private static DateOnly? ReadDate(JsonNode? node) => node is null ? null :
        DateOnly.ParseExact(node.GetValue<string>(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static decimal? Decimal(JsonObject node, string key) => node[key] is null ? null : node[key]!.GetValue<decimal>();

    private static InternalToolExecutionResponse Success(Guid company, string summary, object evidence, string path,
        IEnumerable<Link>? items = null)
    {
        var result = JsonSerializer.SerializeToNode(evidence, JsonOptions)!.AsObject();
        result["companyId"] = company;
        result["path"] = path;
        result["items"] = JsonSerializer.SerializeToNode(items ?? [], JsonOptions);
        result["summary"] = summary;
        return InternalToolExecutionResponse.Succeeded(summary, new() { ["result"] = result });
    }

    private static InternalToolExecutionResponse Missing() => Failure("finance_subscription_record_unavailable",
        "The requested record is unavailable in this company.", "Den begärda posten är inte tillgänglig i det här företaget.");
    private static InternalToolExecutionResponse Failure(string code, string en, string sv) =>
        InternalToolExecutionResponse.Failed("failed", code, Text(en, sv));
    private static string Text(string en, string sv) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? sv : en;

    private sealed record Link(Guid RecordId, string RecordType, string? Reference);
    private sealed record SubscriptionTerms(decimal ExpectedAmount, decimal AmountTolerance, string Cadence, int BillingDay,
        DateOnly NextExpectedBillDate, DateOnly? EndDate, int DateToleranceDays, int NoticePeriodDays, bool AutoRenews);
}
