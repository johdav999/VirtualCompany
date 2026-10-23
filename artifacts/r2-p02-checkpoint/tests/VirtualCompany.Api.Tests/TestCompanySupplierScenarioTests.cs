using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanySupplierScenarioTests
{
    internal static string Root(Guid company) => $"/api/test-companies/{company}/supplier-scenarios";
    internal static async Task<TestCompanySupplierScenarioRunDto> QueueAsync(HttpClient client, Guid company, RunTestCompanySupplierScenarioRequest request)
    {
        var response = await client.PostAsJsonAsync(Root(company), request);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TestCompanySupplierScenarioRunDto>())!;
    }
    internal static Task ApproveAsync(SupplierBillFactory factory, Guid company, Guid detected) => factory.ExecuteScopeAsync(async scope =>
    {
        using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company);
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var owner = await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Role == CompanyMembershipRole.Owner);
        await scope.ServiceProvider.GetRequiredService<IFinanceBillInboxService>().ApproveAsync(new(company, detected, owner.UserId, "Owner", "Reviewed retained supplier PDF."), CancellationToken.None);
    });

    [Theory]
    [InlineData("normal")]
    [InlineData("duplicate")]
    [InlineData("missing-reference")]
    [InlineData("high-value")]
    [InlineData("overdue")]
    public async Task Scenario_uses_real_pdf_scanner_extractor_and_ordinary_review(string scenario)
    {
        using var factory = new SupplierBillFactory();
        var (client, company, input) = await TestCompanySupplierBillTests.SetupAsync(factory); using var owned = client;
        if (scenario == "high-value") await factory.SeedAsync(async db =>
        {
            if (!await db.FinancePolicyConfigurations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == company))
                db.FinancePolicyConfigurations.Add(new(Guid.NewGuid(), company, "SEK", 10000, 10000, true));
            await db.SaveChangesAsync();
        });
        if (scenario == "overdue") input = input with { InvoiceDate = input.InvoiceDate.AddDays(-45), DueDate = input.InvoiceDate.AddDays(-15) };
        var request = new RunTestCompanySupplierScenarioRequest(scenario, 1, 0, input, scenario == "high-value" ? 500000 : 1000, scenario == "missing-reference" ? null : "PO-101");
        var queued = await QueueAsync(client, company, request);
        await TestCompanySupplierBillTests.DispatchAsync(factory, company, queued.Run.Id);
        var result = (await client.GetFromJsonAsync<TestCompanySupplierScenarioRunDto>(Root(company) + $"/{queued.Run.Id}"))!;
        Assert.Equal(scenario == "duplicate" ? 2 : 1, factory.Transport.SendCount);
        SavePdfEvidence(scenario, factory.Transport.Sent.Last().Attachments.Single().Content);
        Assert.All(result.Run.Steps.Where(x => x.Key != "observation"), step =>
        {
            Assert.Contains(step.Records, x => x.RecordType == "email_message");
            Assert.Contains(step.Records, x => x.RecordType == "bill_extraction");
            Assert.Contains(step.Records, x => x.RecordType == "bill_duplicate_check");
        });
        if (scenario is "normal" or "overdue")
        {
            var detected = result.Run.Steps.SelectMany(x => x.Records).Single(x => x.RecordType == "detected_bill").RecordId;
            await ApproveAsync(factory, company, detected);
            await TestCompanySupplierBillTests.DispatchAsync(factory, company, queued.Run.Id);
            var final = (await client.GetFromJsonAsync<TestCompanySupplierScenarioRunDto>(Root(company) + $"/{queued.Run.Id}"))!;
            Assert.Equal("completed", final.Run.Status);
            await factory.SeedAsync(async db =>
            {
                var bill = await db.FinanceBills.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.SourceDetectedBillId == detected);
                Assert.Equal(1250, bill.Amount);
                Assert.Equal(input.DueDate, DateOnly.FromDateTime(bill.DueUtc));
                if (scenario == "overdue") Assert.Equal("overdue", bill.DueStatus);
            });
        }
        else
        {
            var blocked = result.Run.Steps.Single(x => x.WaitingCondition == result.ExpectedOutcome);
            var detected = blocked.Records.Single(x => x.RecordType == "detected_bill").RecordId;
            await Assert.ThrowsAsync<InvalidOperationException>(() => ApproveAsync(factory, company, detected));
            Assert.Equal("waiting", result.Run.Status);
        }
        Assert.Equal(queued.Run.Id, (await QueueAsync(client, company, request)).Run.Id);
        await TestCompanySupplierBillTests.DispatchAsync(factory, company, queued.Run.Id);
        Assert.Equal(scenario == "duplicate" ? 2 : 1, factory.Transport.SendCount);
        if (scenario == "duplicate")
        {
            var messages = factory.Transport.Sent.ToArray();
            Assert.NotEqual(messages[0].MessageId, messages[1].MessageId);
            Assert.Equal(messages[0].Subject, messages[1].Subject);
            Assert.NotEqual(messages[0].Attachments.Single().Content, messages[1].Attachments.Single().Content);
        }
    }

    [Fact]
    public async Task Credit_retains_signed_pdf_original_reference_and_native_credit_kind_after_human_review()
    {
        using var factory = new SupplierBillFactory();
        var (client, company, input) = await TestCompanySupplierBillTests.SetupAsync(factory); using var owned = client;
        var original = await QueueAsync(client, company, new("normal", 1, 0, input, 1000, "PO-101"));
        await TestCompanySupplierBillTests.DispatchAsync(factory, company, original.Run.Id);
        var received = (await client.GetFromJsonAsync<TestCompanySupplierScenarioRunDto>(Root(company) + $"/{original.Run.Id}"))!;
        var detected = received.Run.Steps.SelectMany(x => x.Records).Single(x => x.RecordType == "detected_bill").RecordId;
        await ApproveAsync(factory, company, detected);
        var originalId = await factory.ExecuteDbContextAsync(db => db.FinanceBills.IgnoreQueryFilters().Where(x => x.CompanyId == company && x.SourceDetectedBillId == detected).Select(x => x.Id).SingleAsync());
        var credit = await QueueAsync(client, company, new("credit-note", 1, 0, input with { IdempotencyKey = "credit-1" }, 500, "PO-101", originalId));
        await TestCompanySupplierBillTests.DispatchAsync(factory, company, credit.Run.Id);
        var state = (await client.GetFromJsonAsync<TestCompanySupplierScenarioRunDto>(Root(company) + $"/{credit.Run.Id}"))!;
        var creditDetected = state.Run.Steps.SelectMany(x => x.Records).Single(x => x.RecordType == "detected_bill").RecordId;
        await ApproveAsync(factory, company, creditDetected);
        await TestCompanySupplierBillTests.DispatchAsync(factory, company, credit.Run.Id);
        Assert.Equal("completed", (await client.GetFromJsonAsync<TestCompanySupplierScenarioRunDto>(Root(company) + $"/{credit.Run.Id}"))!.Run.Status);
        await factory.SeedAsync(async db =>
        {
            var bill = await db.FinanceBills.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.SourceDetectedBillId == creditDetected);
            Assert.Equal(FinanceDocumentKinds.SupplierCreditNote, bill.DocumentKind); Assert.Equal(-625, bill.Amount);
            var intake = await db.DetectedBills.IgnoreQueryFilters().Include(x => x.Fields).SingleAsync(x => x.Id == creditDetected);
            Assert.Equal(-125, intake.VatAmount); Assert.Equal("valid", intake.ValidationStatus);
            Assert.Contains(intake.Fields, x => x.FieldName == "originalInvoiceNumber");
        });
        var bytes = await client.GetByteArrayAsync(TestCompanySupplierBillTests.Root(company) + $"/{credit.Run.Id}/pdf/bill_01");
        SavePdfEvidence("credit-note", bytes);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(bytes);
        Assert.Contains("CREDIT NOTE", pdf.GetPage(1).Text);
        Assert.Contains("-625.00", pdf.GetPage(1).Text);
    }

    private static void SavePdfEvidence(string name, byte[] bytes)
    {
        var directory = Environment.GetEnvironmentVariable("VIRTUALCOMPANY_SUPPLIER_PDF_EVIDENCE");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, name + ".pdf"), bytes);
    }

    [Fact]
    public async Task Ambiguous_duplicate_is_never_resent_and_blocks_reset_without_mutating_history()
    {
        using var factory = new SupplierBillFactory(); var (client, company, input) = await TestCompanySupplierBillTests.SetupAsync(factory); using var owned = client;
        var run = await QueueAsync(client, company, new("duplicate", 1, 0, input, 1000, "PO-101"));
        factory.Transport.LoseResponse = true; factory.Transport.Deliver = false;
        await TestCompanySupplierBillTests.DispatchAsync(factory, company, run.Run.Id);
        await TestCompanySupplierBillTests.DispatchAsync(factory, company, run.Run.Id);
        Assert.Equal(2, factory.Transport.SendCount);
        await factory.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var actor = await db.CompanyMemberships.IgnoreQueryFilters().Where(x => x.CompanyId == company && x.Role == CompanyMembershipRole.Owner).Select(x => x.UserId!.Value).SingleAsync();
            var participant = scope.ServiceProvider.GetServices<ITestCompanyResetParticipant>().Single(x => x.Key == "supplier-scenario-history");
            var preview = await participant.PreviewAsync(new(company, 0, actor, "reset-preview"), CancellationToken.None);
            Assert.False(preview.Supported); Assert.Contains("supplier_submission_reconciliation_required", preview.Blockers);
            Assert.Equal(preview.Fingerprint, (await participant.PreviewAsync(new(company, 0, actor, "reset-preview"), CancellationToken.None)).Fingerprint);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => participant.PreviewAsync(new(company, 0, Guid.NewGuid(), "foreign"), CancellationToken.None));
            Assert.Equal(2, await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company));
        });
    }

    [Fact]
    public async Task Revoked_policy_blocks_new_scenario_dispatch_and_rejected_review_stays_rejected()
    {
        using var factory = new SupplierBillFactory(); var (client, company, input) = await TestCompanySupplierBillTests.SetupAsync(factory); using var owned = client;
        var run = await QueueAsync(client, company, new("missing-reference", 1, 0, input, 1000));
        await TestCompanySupplierBillTests.DispatchAsync(factory, company, run.Run.Id);
        var received = (await client.GetFromJsonAsync<TestCompanySupplierScenarioRunDto>(Root(company) + $"/{run.Run.Id}"))!;
        Assert.Equal("expected_exception_observed", received.ObservedOutcome);
        var detected = received.Run.Steps.SelectMany(x => x.Records).Single(x => x.RecordType == "detected_bill").RecordId;
        await factory.ExecuteScopeAsync(async scope =>
        {
            using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company);
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var owner = await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Role == CompanyMembershipRole.Owner);
            await scope.ServiceProvider.GetRequiredService<IFinanceBillInboxService>().RejectAsync(new(company, detected, owner.UserId, "Owner", "Missing purchase reference."), CancellationToken.None);
        });
        await TestCompanySupplierBillTests.DispatchAsync(factory, company, run.Run.Id);
        Assert.Equal("failed", (await client.GetFromJsonAsync<TestCompanySupplierScenarioRunDto>(Root(company) + $"/{run.Run.Id}"))!.Run.Status);
        var next = await QueueAsync(client, company, new("normal", 1, 0, input with { IdempotencyKey = "revoked" }, 1000, "PO-101"));
        await TestCompanyPolicyTests.ConfigureAsync(client, company, new(1, [], [], []));
        await TestCompanySupplierBillTests.DispatchAsync(factory, company, next.Run.Id);
        Assert.Equal(1, factory.Transport.SendCount);
    }

    [Fact]
    public async Task Scenario_bounds_conflicts_foreign_access_and_stale_generation_fail_before_send()
    {
        using var factory = new SupplierBillFactory(); var (client, company, input) = await TestCompanySupplierBillTests.SetupAsync(factory); using var owned = client;
        var good = new RunTestCompanySupplierScenarioRequest("normal", 1, 0, input, 1000, "PO-101");
        foreach (var invalid in new[] { good with { Version = 2 }, good with { Generation = 1 }, good with { NetAmount = 0 }, good with { NetAmount = 1000001 }, good with { PurchaseReference = null }, good with { OriginalBillId = Guid.NewGuid() }, good with { Scenario = "unknown" }, good with { Scenario = "duplicate", Input = input with { Count = 2 } }, good with { Input = input with { SenderConnectionId = Guid.NewGuid() } } })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root(company), invalid)).StatusCode);
        var run = await QueueAsync(client, company, good);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Root(company), good with { NetAmount = 1001 })).StatusCode);
        var foreign = await TestCompanyPolicyTests.CreateAsync(factory, "scenario-foreign"); using var other = foreign.Client;
        other.DefaultRequestHeaders.Remove("X-Company-Id"); other.DefaultRequestHeaders.Add("X-Company-Id", company.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Root(company) + "/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Root(company) + $"/{run.Run.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync(Root(company), good)).StatusCode);
        Assert.Equal(6, (await client.GetFromJsonAsync<TestCompanySupplierScenarioDefinitionDto[]>(Root(company) + "/capabilities"))!.Length);
        Assert.Equal(0, factory.Transport.SendCount);
    }
}
