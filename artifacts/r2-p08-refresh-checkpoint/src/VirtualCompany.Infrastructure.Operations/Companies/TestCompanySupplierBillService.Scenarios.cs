using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class TestCompanySupplierBillService : ITestCompanySupplierScenarioService
{
    private static readonly string[] ScenarioKeys = ["normal", "duplicate", "missing-reference", "high-value", "credit-note", "overdue"];
    internal static TestCompanyDefinitionIdentity ScenarioIdentity(string key) => new("supplier-" + key, 1,
        TestCompanyPopulationTemplateV1.Hash($"supplier-{key}/1;pdf;vat25;signed-credit;ordinary-intake;net:1-1000000;count:1-5;dates:365past-90future"));
    private static string Expectation(string key) => key switch
    {
        "duplicate" => "duplicate_review",
        "missing-reference" => "missing_purchase_reference",
        "high-value" => "high_value_review",
        "credit-note" => "approved_credit_note",
        "overdue" => "approved_overdue_bill",
        _ => "approved_bill"
    };

    public async Task<IReadOnlyList<TestCompanySupplierScenarioDefinitionDto>> CapabilitiesAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        return ScenarioKeys.Select(key => new TestCompanySupplierScenarioDefinitionDto(ScenarioIdentity(key), Expectation(key),
            key is "duplicate" or "credit-note" ? 1 : 5, 1, 1_000_000,
            key switch
            {
                "duplicate" => "One business invoice, two intentional messages; duplicate intake is blocked for review.",
                "high-value" => "Total must exceed the current Finance bill approval threshold in its approval currency.",
                "credit-note" => "Select an approved original supplier invoice in this company, with matching supplier and currency; credit cannot exceed its amount.",
                "overdue" => "Due date must precede today's UTC business date. No provider or host clock is changed.",
                _ => "Current owner, active generation, controlled sender, isolated Finance mailbox and email policy are required."
            })).ToArray();
    }

    public async Task<TestCompanySupplierScenarioRunDto> RunScenarioAsync(Guid companyId, RunTestCompanySupplierScenarioRequest request, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        if (request.Input is null || !ScenarioKeys.Contains(request.Scenario) || request.Version != 1 || request.Generation < 0 ||
            request.NetAmount is < 1 or > 1_000_000 || decimal.Round(request.NetAmount, 2) != request.NetAmount)
            throw Invalid("Select a supported supplier scenario version and a net amount from 1.00 to 1000000.00 with at most two decimals.");
        var input = Normalize(request.Input);
        var reference = request.PurchaseReference?.Trim();
        if (reference is { Length: > 48 } || reference?.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') == true ||
            (request.Scenario == "missing-reference" ? !string.IsNullOrEmpty(reference) : string.IsNullOrEmpty(reference)) ||
            string.Equals(reference, "MISSING", StringComparison.OrdinalIgnoreCase) ||
            (request.Scenario is "duplicate" or "credit-note" && input.Count != 1) ||
            (request.Scenario == "credit-note" ? request.OriginalBillId is null || request.OriginalBillId == Guid.Empty : request.OriginalBillId is not null))
            throw Invalid("Use a 1–48 character purchase reference (letters, digits and hyphens), except for missing-reference. Duplicate/credit scenarios accept one invoice; only credit-note accepts an original bill ID.");
        var normalized = request with { Input = input, PurchaseReference = reference };
        return await execution.ExecuteAsync(new(companyId, request.Generation, actor, "supplier-scenario:" + input.IdempotencyKey), "generation", async token =>
        {
            // Recover identical requests before applying time-sensitive prerequisites again.
            var prior = await Runs(companyId).AsNoTracking().SingleOrDefaultAsync(x => x.ExecutionGeneration == request.Generation && x.IdempotencyKey == input.IdempotencyKey, token);
            if (prior is null)
            {
                var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
                if (input.InvoiceDate < today.AddDays(-365) || input.DueDate > today.AddDays(90) ||
                    (request.Scenario == "overdue" && input.DueDate >= today))
                    throw Invalid("Use invoice/due dates within the past 365 and next 90 days; overdue requires a past due date.");
                if (request.Scenario == "high-value")
                {
                    var policy = await db.FinancePolicyConfigurations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, token);
                    if (policy is null || policy.ApprovalCurrency != input.Currency || Total(request.NetAmount) <= policy.BillApprovalThreshold)
                        throw Invalid("Configure Finance policy in this currency and use a total exceeding its bill approval threshold.");
                }
                if (request.Scenario == "credit-note")
                {
                    var original = await db.FinanceBills.IgnoreQueryFilters().AsNoTracking().Include(x => x.Counterparty)
                        .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == request.OriginalBillId, token);
                    if (original is null || original.DocumentKind != FinanceDocumentKinds.SupplierInvoice || original.Status != "approved" ||
                        original.Currency != input.Currency || original.Counterparty.Name != input.SupplierName || Total(request.NetAmount) > original.Amount)
                        throw Invalid("Choose an approved original supplier invoice with matching supplier/currency and an amount covering this credit.");
                }
            }
            else if (prior.ExecutionGeneration != request.Generation)
                throw Invalid("This request key belongs to an older generation.", "test_company_supplier_conflict");
            var result = await SendAsyncCoreAsync(companyId, input, token, normalized);
            return await GetScenarioAsync(companyId, result.Id, token);
        }, ct);
    }

    public async Task<IReadOnlyList<TestCompanySupplierScenarioRunDto>> ListScenariosAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var ids = await Runs(companyId).AsNoTracking().Where(x => x.TemplateVersion != Version)
            .OrderByDescending(x => x.CreatedUtc).Select(x => x.Id).Take(50).ToListAsync(ct);
        var results = new List<TestCompanySupplierScenarioRunDto>();
        foreach (var id in ids) results.Add(await GetScenarioAsync(companyId, id, ct));
        return results;
    }

    public async Task<TestCompanySupplierScenarioRunDto> GetScenarioAsync(Guid companyId, Guid runId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var run = await LoadAsync(companyId, runId, ct) ?? throw Invalid("Supplier run was not found in this company.");
        var parameters = Scenario(run) ?? throw Invalid("This is a legacy supplier run; use the preserved supplier-bills route.");
        var identity = JsonNode.Parse(run.ParametersJson)?["scenarioDefinition"]?.Deserialize<TestCompanyDefinitionIdentity>(Json)
            ?? throw Invalid("The scenario definition was not retained.");
        var mapped = await MapAsync(run, ct);
        var expected = Expectation(parameters.Scenario);
        var observed = mapped.Status == "completed" ? expected : mapped.Steps.Any(x => x.WaitingCondition == expected)
            ? "expected_exception_observed" : mapped.Status;
        return new(mapped, identity, run.ExecutionGeneration, expected, parameters) { ObservedOutcome = observed };
    }

    private static string SerializeParameters(SendTestCompanySupplierBillsRequest p, RunTestCompanySupplierScenarioRequest? scenario)
    {
        if (scenario is null) return JsonSerializer.Serialize(p, Json);
        var node = JsonSerializer.SerializeToNode(p, Json)!.AsObject();
        node["scenarioDefinition"] = JsonSerializer.SerializeToNode(ScenarioIdentity(scenario.Scenario), Json);
        node["scenario"] = JsonSerializer.SerializeToNode(scenario, Json);
        return node.ToJsonString(Json);
    }
    private static RunTestCompanySupplierScenarioRequest? Scenario(TestCompanyRun run) =>
        JsonNode.Parse(run.ParametersJson)?["scenario"]?.Deserialize<RunTestCompanySupplierScenarioRequest>(Json);
    private static decimal Total(decimal net) => net + decimal.Round(net * .25m, 2, MidpointRounding.AwayFromZero);
    private static TestCompanySupplierInvoice ScenarioInvoice(TestCompanyRun run, int ordinal, RunTestCompanySupplierScenarioRequest scenario)
    {
        var p = Parameters(run);
        var duplicateCopy = scenario.Scenario == "duplicate" && ordinal > 0;
        if (scenario.Scenario == "duplicate") ordinal = 0;
        var net = scenario.NetAmount * (scenario.Scenario == "credit-note" ? -1 : 1);
        var original = JsonNode.Parse(run.ParametersJson)?["originalInvoiceNumber"]?.GetValue<string>();
        return new($"TEST-{run.Id:N}"[..29] + $"-{ordinal + 1:00}", p.SupplierName, p.BuyerName!, p.InvoiceDate, p.DueDate,
            p.Currency, 1, net, net, Total(net) - net, Total(net))
        { IsDuplicateCopy = duplicateCopy, IncludePurchaseReference = true, PurchaseReference = scenario.PurchaseReference, OriginalInvoiceNumber = original };
    }

    private async Task<bool> ObserveScenarioOutcomeAsync(TestCompanyRun run, TestCompanyRunStep step, DetectedBill bill, FinanceBill? operational, FinanceBillReviewState? review, CancellationToken ct)
    {
        var scenario = Scenario(run);
        if (scenario is null || review?.Status == FinanceBillInboxStatuses.Rejected) return false;
        if (bill.DuplicateCheckId is Guid checkId) Add(step, "bill_duplicate_check", checkId);
        var expected = Expectation(scenario.Scenario);
        if (scenario.Scenario is "duplicate" or "missing-reference" or "high-value")
        {
            var code = scenario.Scenario == "duplicate" ? "duplicate_invoice_number" : expected;
            if (bill.ValidationIssuesJson.Contains('"' + code + '"', StringComparison.Ordinal) && bill.ValidationStatus is "flagged" or "rejected" && operational is null)
            {
                step.Wait(expected, "The expected exception is present in ordinary bill review. No financial completion or approval is claimed.");
                return true;
            }
        }
        if (scenario.Scenario == "credit-note" && operational is not null && operational.DocumentKind != FinanceDocumentKinds.SupplierCreditNote)
        { step.Fail("credit_kind_mismatch", "The ordinary bill is not a credit note. Inspect intake before proceeding.", true); return true; }
        if (scenario.OriginalBillId is Guid originalId) Add(step, "original_finance_bill", originalId);
        await Task.CompletedTask;
        return false;
    }
}
