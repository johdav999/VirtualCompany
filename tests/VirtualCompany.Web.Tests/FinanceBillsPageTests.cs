using System.Net;
using System.Net.Http.Json;
using VirtualCompany.Application.Finance;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared;
using VirtualCompany.Web.Components.Finance;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Pages.Finance;
using VirtualCompany.Web.Services;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class FinanceBillsPageTests
{
    [Fact]
    public void Spiris_bill_displays_its_origin_and_omits_Fortnox_workflow()
    {
        var company = Guid.NewGuid();
        var bill = new FinanceBillResponse
        {
            Id = Guid.NewGuid(), BillNumber = "SP-408", CounterpartyName = "Supplier AB",
            Amount = 600m, Currency = "SEK", Source = "spiris",
            ReceivedUtc = DateTime.UtcNow.Date, DueUtc = DateTime.UtcNow.Date.AddDays(10)
        };
        var detail = new FinanceBillDetailResponse
        {
            Id = bill.Id, BillNumber = bill.BillNumber, CounterpartyName = bill.CounterpartyName,
            Amount = bill.Amount, Currency = bill.Currency, Source = bill.Source,
            ReceivedUtc = bill.ReceivedUtc, DueUtc = bill.DueUtc,
            DocumentKind = "supplier_invoice", PostingStatus = "booked", SettlementStatus = "unpaid"
        };
        using var harness = CreateHarness(company, [bill], detail);
        var page = harness.Context.RenderComponent<BillsPage>(p => p.Add(x => x.CompanyId, company).Add(x => x.BillId, bill.Id));
        page.WaitForAssertion(() =>
        {
            Assert.Contains("Spiris", page.Find(".bill-detail-panel").TextContent);
            Assert.DoesNotContain("Fortnox", page.Find(".bill-detail-panel").TextContent);
            Assert.Empty(page.FindComponents<SupplierBillProgressFlow>());
        });
    }

    [Fact]
    public void Recorded_manual_booking_does_not_confirm_a_Fortnox_dispatch()
    {
        var company = Guid.NewGuid(); var id = Guid.NewGuid();
        var bill = new FinanceBillResponse { Id = id, BillNumber = "Manual", CounterpartyName = "Supplier", Amount = 400, Currency = "SEK", Status = "open", PostingStatus = "booked", SettlementStatus = "partially_paid", DocumentKind = "supplier_invoice", ReceivedUtc = DateTime.UtcNow, DueUtc = DateTime.UtcNow.AddDays(2) };
        var detail = new FinanceBillDetailResponse { Id = id, BillNumber = bill.BillNumber, CounterpartyName = bill.CounterpartyName, Amount = bill.Amount, Currency = bill.Currency, Status = bill.Status, PostingStatus = bill.PostingStatus, SettlementStatus = bill.SettlementStatus, DocumentKind = bill.DocumentKind, ReceivedUtc = bill.ReceivedUtc, DueUtc = bill.DueUtc, Source = "manual",
            PaidExpensePostingAvailability = new() { Message = "This supplier bill already appears booked in Fortnox.", BlockingReasons = ["This supplier bill already appears booked in Fortnox."] } };
        using var harness = CreateHarness(company, [bill], detail); harness.Navigation.NavigateTo($"http://localhost/finance/bills/{id}?companyId={company}");
        var cut = harness.Context.RenderComponent<BillsPage>(p => p.Add(x => x.CompanyId, company).Add(x => x.BillId, id));
        cut.WaitForAssertion(() => {
            var step = cut.FindComponent<SupplierBillProgressFlow>().Instance.Progress.Steps.Single(x => x.Title == "Sent to Fortnox");
            Assert.NotEqual(SupplierBillProgressStates.Completed, step.State);
            Assert.DoesNotContain("already appears booked in Fortnox", cut.Markup); Assert.Contains("in retained booking records", cut.Markup);
        });
    }
    [Fact]
    public void Bills_page_renders_list_selected_detail_and_agent_insights()
    {
        var companyId = Guid.Parse("d53590ef-f7ff-4b98-a372-a9f3133e0f6c");
        var billId = Guid.Parse("8dbde10a-cbd7-4fb3-aab8-459f0f55ed1f");
        var bills = new List<FinanceBillResponse>
        {
            new()
            {
                Id = billId,
                CounterpartyId = Guid.NewGuid(),
                CounterpartyName = "Northwind Supplies",
                BillNumber = "BILL-24018",
                ReceivedUtc = new DateTime(2026, 4, 18, 0, 0, 0, DateTimeKind.Utc),
                DueUtc = new DateTime(2026, 4, 22, 0, 0, 0, DateTimeKind.Utc),
                Amount = 845.30m,
                Currency = "USD",
                Status = "approved",
                PostingStatus = "booked",
                SettlementStatus = "partially_paid",
                DueStatus = "not_due",
                DocumentKind = "supplier_invoice",
                ProviderStatus = "booked=true;cancelled=false;fullyPaid=false;credit=false;balance=400"
            }
        };

        var billDetail = new FinanceBillDetailResponse
        {
            Id = billId,
            CounterpartyId = bills[0].CounterpartyId,
            CounterpartyName = bills[0].CounterpartyName,
            BillNumber = bills[0].BillNumber,
            ReceivedUtc = bills[0].ReceivedUtc,
            DueUtc = bills[0].DueUtc,
            Amount = bills[0].Amount,
            Currency = bills[0].Currency,
            Status = bills[0].Status,
            PostingStatus = bills[0].PostingStatus,
            SettlementStatus = bills[0].SettlementStatus,
            DueStatus = bills[0].DueStatus,
            DocumentKind = bills[0].DocumentKind,
            ProviderStatus = bills[0].ProviderStatus,
            LinkedDocument = new FinanceLinkedDocumentAccessResponse
            {
                AccessState = "missing",
                Message = "No linked document."
            },
            AgentInsights =
            [
                new NormalizedFinanceInsightResponse
                {
                    Id = Guid.NewGuid(),
                    Severity = "critical",
                    Status = "active",
                    CheckName = "Payables pressure",
                    Message = "This bill is overdue and needs attention.",
                    Recommendation = "Prioritize payment timing with treasury.",
                    UpdatedAt = new DateTime(2026, 4, 22, 8, 30, 0, DateTimeKind.Utc)
                }
            ]
        };

        using var harness = CreateHarness(companyId, bills, billDetail);
        harness.Navigation.NavigateTo($"http://localhost/finance/bills/{billId:D}?companyId={companyId:D}");

        var cut = harness.Context.RenderComponent<BillsPage>(parameters => parameters
            .Add(x => x.CompanyId, companyId)
            .Add(x => x.BillId, billId));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Bill list", cut.Markup);
            Assert.Contains("BILL-24018", cut.Markup);
            Assert.Contains("Northwind Supplies", cut.Markup);
            Assert.Contains("USD 845.30", cut.Markup);
            Assert.Contains("Partially paid", cut.Markup);
            Assert.Contains("Supplier invoice", cut.Markup);
            Assert.Contains("USD 445.30 paid; USD 400.00 remaining", cut.Markup);
            Assert.Contains("Agent insights", cut.Markup);
            Assert.Contains("This bill is overdue and needs attention.", cut.Markup);
            Assert.Contains("Prioritize payment timing with treasury.", cut.Markup);
        });
    }

    [Fact]
    public void Bills_page_embeds_payment_approval_and_records_the_decision()
    {
        var companyId = Guid.Parse("391d7881-f475-43ce-ac86-7e610e72946a");
        var billId = Guid.Parse("fc9df8a8-bcd9-4978-806c-a845a696aa43");
        var approvalId = Guid.Parse("6f66e311-4a3a-448b-ae23-d7223683d3b7");
        var stepId = Guid.Parse("809e6439-f5ae-477e-93ad-ece676622003");
        var proposal = new SupplierInvoicePaymentProposalResponse
        {
            Id = Guid.NewGuid(),
            BillId = billId,
            SupplierId = Guid.NewGuid(),
            SupplierName = "Prosa Test Services AB",
            Amount = 10_000m,
            Currency = "SEK",
            DueUtc = new DateTime(2026, 8, 24, 0, 0, 0, DateTimeKind.Utc),
            PaymentReference = "9",
            Status = "awaiting_approval",
            ApprovalRequestId = approvalId
        };
        var bill = new FinanceBillResponse
        {
            Id = billId,
            CounterpartyId = proposal.SupplierId,
            CounterpartyName = proposal.SupplierName,
            BillNumber = "9",
            ReceivedUtc = new DateTime(2026, 7, 25, 0, 0, 0, DateTimeKind.Utc),
            DueUtc = proposal.DueUtc,
            Amount = proposal.Amount,
            Currency = proposal.Currency,
            Status = "draft",
            PostingStatus = "draft",
            SettlementStatus = "unpaid",
            DueStatus = "not_due",
            DocumentKind = "supplier_invoice",
            Source = "fortnox",
            PaymentProposal = proposal
        };
        var detail = new FinanceBillDetailResponse
        {
            Id = bill.Id,
            CounterpartyId = bill.CounterpartyId,
            CounterpartyName = bill.CounterpartyName,
            BillNumber = bill.BillNumber,
            ReceivedUtc = bill.ReceivedUtc,
            DueUtc = bill.DueUtc,
            Amount = bill.Amount,
            Currency = bill.Currency,
            Status = bill.Status,
            PostingStatus = bill.PostingStatus,
            SettlementStatus = bill.SettlementStatus,
            DueStatus = bill.DueStatus,
            DocumentKind = bill.DocumentKind,
            Source = "fortnox",
            PaymentProposal = proposal,
            LinkedDocument = new FinanceLinkedDocumentAccessResponse { AccessState = "missing", Message = "No linked document." }
        };
        var approval = new ApprovalRequestViewModel
        {
            Id = approvalId,
            CompanyId = companyId,
            Status = "pending",
            RationaleSummary = "This payment exceeds the approval threshold.",
            Review = new() { CanDecide = true, Token = "payment-v1" },
            AffectedDataSummary = "Task: Approve payment proposal for Prosa Test Services AB | Amount: 10000 SEK",
            CurrentStep = new ApprovalStepViewModel { Id = stepId, SequenceNo = 1, Status = "pending", ApproverType = "role", ApproverRef = "owner" },
            Steps = [new ApprovalStepViewModel { Id = stepId, SequenceNo = 1, Status = "pending", ApproverType = "role", ApproverRef = "owner" }]
        };
        ApprovalDecisionRequest? recordedDecision = null;

        using var harness = CreateHarness(companyId, [bill], detail, approval, decision => recordedDecision = decision);
        harness.Navigation.NavigateTo($"http://localhost/finance/supplier-bills/{billId:D}?companyId={companyId:D}");
        var cut = harness.Context.RenderComponent<BillsPage>(parameters => parameters
            .Add(x => x.CompanyId, companyId)
            .Add(x => x.BillId, billId));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Bill progress", cut.Markup);
            Assert.Contains("Payment approved", cut.Markup);
            Assert.Contains("Action needed", cut.Markup);
            Assert.Contains("Approve payment", cut.Markup);
        });
        var approveButton = cut.FindAll("button").Single(button => button.TextContent.Contains("Approve payment", StringComparison.Ordinal));
        approveButton.Click();

        cut.WaitForAssertion(() =>
        {
            Assert.NotNull(recordedDecision);
            Assert.Equal(approvalId, recordedDecision!.ApprovalId);
            Assert.Equal(stepId, recordedDecision.StepId);
            Assert.Equal("approve", recordedDecision.Decision);
            Assert.Equal("payment-v1", recordedDecision.ReviewToken);
            Assert.NotNull(recordedDecision.ClientRequestId);
            Assert.Contains("Payment approved", cut.Markup);
        });
    }

    [Fact]
    public void Bills_page_allows_fortnox_registration_after_manual_payment_file_was_selected()
    {
        var companyId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var proposal = new SupplierInvoicePaymentProposalResponse
        {
            Id = Guid.NewGuid(),
            BillId = billId,
            SupplierId = Guid.NewGuid(),
            SupplierName = "Nordic Test Services AB",
            Amount = 15_000m,
            Currency = "SEK",
            DueUtc = new DateTime(2026, 8, 31, 0, 0, 0, DateTimeKind.Utc),
            PaymentReference = "TEST20260801001",
            Status = "ready_for_payment",
            ExportMode = "prepare_payment_file",
            ExportStatus = "export_requested",
            ExportProviderKey = "fortnox",
            ExportResponseSummary = "Manual payment file required. No bank payment was initiated automatically."
        };
        var bill = new FinanceBillResponse
        {
            Id = billId,
            CounterpartyId = proposal.SupplierId,
            CounterpartyName = proposal.SupplierName,
            BillNumber = "10",
            ReceivedUtc = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            DueUtc = proposal.DueUtc,
            Amount = proposal.Amount,
            Currency = proposal.Currency,
            Status = "approved",
            PostingStatus = "booked",
            SettlementStatus = "unpaid",
            DueStatus = "not_due",
            DocumentKind = "supplier_invoice",
            Source = "fortnox",
            PaymentProposal = proposal
        };
        var detail = new FinanceBillDetailResponse
        {
            Id = bill.Id,
            CounterpartyId = bill.CounterpartyId,
            CounterpartyName = bill.CounterpartyName,
            BillNumber = bill.BillNumber,
            ReceivedUtc = bill.ReceivedUtc,
            DueUtc = bill.DueUtc,
            Amount = bill.Amount,
            Currency = bill.Currency,
            Status = bill.Status,
            PostingStatus = bill.PostingStatus,
            SettlementStatus = bill.SettlementStatus,
            DueStatus = bill.DueStatus,
            DocumentKind = bill.DocumentKind,
            Source = "fortnox",
            PaymentProposal = proposal,
            LinkedDocument = new FinanceLinkedDocumentAccessResponse { AccessState = "missing", Message = "No linked document." }
        };

        using var harness = CreateHarness(companyId, [bill], detail);
        harness.Navigation.NavigateTo($"http://localhost/finance/supplier-bills/{billId:D}?companyId={companyId:D}");
        var cut = harness.Context.RenderComponent<BillsPage>(parameters => parameters
            .Add(x => x.CompanyId, companyId)
            .Add(x => x.BillId, billId));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Invoice received", cut.Markup);
            Assert.Contains("Details checked", cut.Markup);
            Assert.Contains("Supplier confirmed", cut.Markup);
            Assert.Contains("Bill business review", cut.Markup);
            Assert.Contains("Sent to Fortnox", cut.Markup);
            Assert.Contains("Payment approved", cut.Markup);
            Assert.Contains("Payment registered", cut.Markup);
            Assert.Contains("Paid and reconciled", cut.Markup);
            Assert.Single(cut.FindAll("button").Where(button =>
                button.TextContent.Contains("Register payment in Fortnox", StringComparison.Ordinal)));
            Assert.Empty(cut.FindAll("button").Where(button =>
                button.TextContent.Contains("Prepare payment file", StringComparison.Ordinal)));
        });
    }

    [Theory]
    [InlineData("not_ready", null, "Prepare accounting entry", 4)]
    [InlineData("awaiting_approval", "pending", "Accounting approval", 5)]
    [InlineData("ready_to_post", "approved", "Post to ledger", 6)]
    [InlineData("posted", "approved", "Payment approved", 7)]
    public void Internal_bill_progress_distinguishes_business_review_from_accounting(
        string accountingStatus, string? approvalStatus, string currentStep, int completedCount)
    {
        var companyId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var detail = new FinanceBillDetailResponse
        {
            Id = billId,
            BillNumber = "BILL-TEST",
            CounterpartyId = Guid.NewGuid(),
            CounterpartyName = "Example supplier",
            ReceivedUtc = new DateTime(2026, 12, 8),
            DueUtc = new DateTime(2027, 1, 7),
            Amount = 1250,
            Currency = "SEK",
            Status = "approved",
            PostingStatus = "draft",
            Accounting = new SupplierBillAccountingStateDto
            {
                BillId = billId,
                Status = accountingStatus,
                CanPost = accountingStatus == "ready_to_post",
                Approval = approvalStatus is null ? null : new() { Id = approvalId, Status = approvalStatus }
            }
        };
        using var harness = CreateHarness(companyId, [], detail,
            operatingMode: new() { CompanyId = companyId, AccountingAuthority = "internal_ledger" });
        var path = $"http://localhost/finance/supplier-bills/{billId:D}?companyId={companyId:D}";
        harness.Navigation.NavigateTo(path);
        var cut = harness.Context.RenderComponent<BillsPage>(parameters => parameters
            .Add(x => x.CompanyId, companyId).Add(x => x.BillId, billId));

        cut.WaitForAssertion(() =>
        {
            var workflow = cut.Find(".supplier-bill-progress");
            Assert.Contains($"{completedCount} of 10 steps complete", workflow.TextContent);
            Assert.Contains("Bill business review", workflow.TextContent);
            Assert.DoesNotContain("Sent to Fortnox", workflow.TextContent);
            var current = workflow.QuerySelector("[aria-current='step']")!;
            Assert.Equal(currentStep, current.QuerySelector("h4")!.TextContent.Trim());
            if (accountingStatus == "awaiting_approval")
                Assert.NotNull(current.QuerySelector(".bill-approval-review"));
            if (accountingStatus is "not_ready" or "ready_to_post")
                Assert.Equal($"{path}#native-accounting-heading", current.QuerySelector("a")?.GetAttribute("href"));
        });
    }

    [Theory]
    [InlineData(true, true, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, true)]
    public void Accounting_review_keeps_the_bill_selected_and_respects_the_server_review(
        bool canDecide, bool sameCompany, bool agentPosting, bool exactLink)
    {
        var companyId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var stepId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var detail = new FinanceBillDetailResponse
        {
            Id = billId, BillNumber = "BILL-17", Currency = "SEK", Amount = 1250,
            CounterpartyId = Guid.NewGuid(), CounterpartyName = "Example supplier",
            ReceivedUtc = new DateTime(2026, 12, 8), DueUtc = new DateTime(2027, 1, 7),
            Status = "approved", PostingStatus = "draft",
            Accounting = new()
            {
                BillId = billId, ProfileId = profileId, SourceVersion = 2,
                Status = agentPosting ? "ready_to_post" : "awaiting_approval", CanPost = agentPosting,
                Approval = agentPosting ? new() { Id = Guid.NewGuid(), Status = "approved" }
                    : new() { Id = approvalId, Status = "pending", SourceVersion = 2, PayloadHash = "bound" }
            },
            PostingApproval = agentPosting ? new(approvalId, "pending", true) : null
        };
        var approval = new ApprovalRequestViewModel
        {
            Id = approvalId, CompanyId = sameCompany ? companyId : Guid.NewGuid(), Status = "pending",
            TargetEntityType = "supplier_bill_accounting", ApprovalType = "supplier_bill_accounting_posting", TargetEntityId = profileId,
            ThresholdContext = new() { ["billId"] = billId.ToString("N"), ["sourceVersion"] = 2, ["payloadHash"] = "bound" },
            CurrentStep = new() { Id = stepId, Status = "pending", SequenceNo = 1 },
            RationaleSummary = "Review the proposed ledger entry.",
            Review = new() { CanDecide = canDecide, Token = "accounting-v2" }
        };
        ApprovalDecisionRequest? recorded = null;
        using var harness = CreateHarness(companyId, [], detail, approval, decision =>
        {
            recorded = decision;
            if (agentPosting)
                detail.PostingApproval = new(approvalId, "approved", true);
            else
            {
                detail.Accounting = new()
                {
                    BillId = billId, Status = "ready_to_post", CanPost = true,
                    Approval = new() { Id = approvalId, Status = "approved" }
                };
            }
        }, operatingMode: new() { CompanyId = companyId, AccountingAuthority = "internal_ledger" },
           accountingReferenceData: new() { BillId = billId, BaseCurrency = "SEK", DocumentCurrency = "SEK" });
        var uri = agentPosting
            ? $"http://localhost{FinanceRoutes.BuildBillPostingApprovalPath(billId, companyId, approvalId)}"
            : $"http://localhost/finance/supplier-bills/{billId:D}?companyId={companyId:D}";
        if (exactLink) uri += $"&approvalId={approvalId:D}#supplier-bill-approval";
        harness.Navigation.NavigateTo(uri);
        var page = harness.Context.RenderComponent<BillsPage>(parameters => parameters
            .Add(x => x.CompanyId, companyId).Add(x => x.BillId, billId));
        page.WaitForElement(exactLink ? "#supplier-bill-approval .vc-decision-review, #supplier-bill-approval [role=alert]" : agentPosting
            ? "#supplier-bill-posting-approval .bill-approval-review [role=alert], #supplier-bill-posting-approval .vc-decision-review"
            : "[aria-current='step'] .bill-approval-review [role=alert], [aria-current='step'] .vc-decision-review");
        if (agentPosting)
            Assert.DoesNotContain(page.FindAll("button"), button => button.TextContent.Trim() == "Post in Virtual Company");
        Assert.Equal(sameCompany, page.Markup.Contains(approval.RationaleSummary, StringComparison.Ordinal));
        if (!canDecide || !sameCompany)
        {
            Assert.Empty(page.FindAll(".vc-decision-actions"));
            Assert.Null(recorded);
            return;
        }

        page.Find(".vc-decision-actions textarea").Input("Evidence checked");
        page.Find(".vc-decision-actions button.btn-primary").Click();
        page.WaitForAssertion(() =>
        {
            Assert.Equal(approvalId, recorded?.ApprovalId);
            Assert.Equal(stepId, recorded?.StepId);
            Assert.Equal("approve", recorded?.Decision);
            Assert.Equal("Evidence checked", recorded?.Comment);
            Assert.Equal("accounting-v2", recorded?.ReviewToken);
            Assert.NotNull(recorded?.ClientRequestId);
            Assert.Equal(uri, harness.Navigation.Uri);
            Assert.Contains("Post to ledger", page.Find("[aria-current='step']").TextContent);
            Assert.Empty(page.FindAll(".vc-decision-actions"));
        });
    }

    [Theory]
    [InlineData(true, "Choose an expense or asset account")]
    [InlineData(false, "No expense or asset accounts are available")]
    public void Internal_bill_explains_why_accounting_submission_is_disabled(bool hasAccounts, string guidance)
    {
        var companyId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var detail = new FinanceBillDetailResponse
        {
            Id = billId, BillNumber = "BILL-TEST", Currency = "SEK", Amount = 1250,
            ReceivedUtc = new DateTime(2026, 12, 8), DueUtc = new DateTime(2027, 1, 7),
            Status = "approved", PostingStatus = "draft", Accounting = new() { BillId = billId, Status = "not_ready" }
        };
        using var harness = CreateHarness(companyId, [], detail,
            operatingMode: new() { CompanyId = companyId, AccountingAuthority = "internal_ledger" },
            accountingReferenceData: new()
            {
                BillId = billId, BaseCurrency = "SEK", DocumentCurrency = "SEK", GrossAmount = detail.Amount,
                CostAccounts = hasAccounts ? [new(accountId, "6500", "Supplies", "expense")] : []
            });
        var cut = harness.Context.RenderComponent<BillsPage>(parameters => parameters
            .Add(x => x.CompanyId, companyId).Add(x => x.BillId, billId));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains(guidance, cut.Find("#bill-accounting-account-help").TextContent);
            Assert.Equal(!hasAccounts, cut.Find("#bill-accounting-cost-account").HasAttribute("disabled"));
            Assert.All(cut.FindAll(".native-accounting-actions button"), button => Assert.True(button.HasAttribute("disabled")));
            Assert.Equal(2, cut.FindAll(".native-accounting-actions button").Count);
        });

        if (hasAccounts)
        {
            cut.Find("#bill-accounting-cost-account").Change(accountId.ToString("D"));
            Assert.Empty(cut.FindAll(".native-accounting-actions button[disabled]"));
            Assert.Empty(cut.FindAll("#bill-accounting-account-help"));
        }
    }

    [Theory]
    [InlineData(false, "Approval request not submitted", "alert")]
    [InlineData(true, "Approval request submitted", "status")]
    public void Internal_bill_shows_the_outcome_of_submitting_for_approval(bool submitted, string title, string role)
    {
        var companyId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var detail = new FinanceBillDetailResponse
        {
            Id = billId, BillNumber = "BILL-TEST", Currency = "SEK", Amount = 1250,
            ReceivedUtc = new DateTime(2026, 12, 8), DueUtc = new DateTime(2027, 1, 7),
            Status = "approved", PostingStatus = "draft", Accounting = new() { BillId = billId, Status = "not_ready" }
        };
        using var harness = CreateHarness(companyId, [], detail,
            operatingMode: new() { CompanyId = companyId, AccountingAuthority = "internal_ledger" },
            accountingReferenceData: new()
            {
                BillId = billId, BaseCurrency = "SEK", DocumentCurrency = "SEK", GrossAmount = detail.Amount,
                CostAccounts = [new(accountId, "6500", "Supplies", "expense")], SuggestedCostAccountId = accountId
            },
            submitAccountingResponse: () => submitted
                ? CreateJsonResponse(new SupplierBillAccountingSubmissionResult(
                    new() { BillId = billId, Status = "awaiting_approval", Approval = new() { Id = approvalId, Status = "pending" } },
                    approvalId, false))
                : new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = JsonContent.Create(new
                    {
                        code = "supplier_bill_evidence_required", detail = "Attach the source bill document before posting."
                    })
                });
        var cut = harness.Context.RenderComponent<BillsPage>(parameters => parameters
            .Add(x => x.CompanyId, companyId).Add(x => x.BillId, billId));
        cut.WaitForElements(".native-accounting-actions button", matchElementCount: 2).Single(button =>
            button.TextContent.Trim() == "Submit for accounting approval").Click();

        cut.WaitForAssertion(() =>
        {
            var outcome = cut.Find(".native-accounting-outcome");
            Assert.Equal(title, outcome.QuerySelector("strong")!.TextContent);
            Assert.Equal(role, outcome.GetAttribute("role"));
            Assert.Equal(submitted
                    ? $"/finance/supplier-bills/{billId:D}?companyId={companyId:D}&approvalId={approvalId:D}#supplier-bill-approval"
                    : "#bill-linked-document",
                outcome.QuerySelector("a")?.GetAttribute("href"));
            if (!submitted)
            {
                Assert.Contains("The source bill document is unavailable.", outcome.TextContent);
                Assert.Contains("Not requested", cut.Find(".native-accounting-evidence-grid").TextContent);
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Internal_bill_shows_the_review_controls_when_its_approval_is_stale(bool staleOnLoad)
    {
        var companyId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        const string staleCode = "supplier_bill_accounting_approval_stale";
        var detail = new FinanceBillDetailResponse
        {
            Id = billId, BillNumber = "BILL-TEST", Currency = "SEK", Amount = 1250,
            ReceivedUtc = new DateTime(2026, 12, 8), DueUtc = new DateTime(2027, 1, 7),
            Status = "approved", PostingStatus = "draft",
            Accounting = new()
            {
                BillId = billId, Status = staleOnLoad ? "blocked" : "ready_to_post", CanPost = !staleOnLoad,
                CanSubmit = staleOnLoad, SourceVersion = 2,
                BlockingReasonCode = staleOnLoad ? staleCode : null,
                Approval = new() { Id = Guid.NewGuid(), Status = "approved" }
            }
        };
        using var harness = CreateHarness(companyId, [], detail,
            operatingMode: new() { CompanyId = companyId, AccountingAuthority = "internal_ledger" },
            accountingReferenceData: new()
            {
                BillId = billId, BaseCurrency = "SEK", DocumentCurrency = "SEK", GrossAmount = detail.Amount,
                CostAccounts = [new(accountId, "6500", "Supplies", "expense")], SuggestedCostAccountId = accountId
            },
            postAccountingResponse: () => new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(new { code = staleCode, detail = "The source document changed." })
            });
        var cut = harness.Context.RenderComponent<BillsPage>(parameters => parameters
            .Add(x => x.CompanyId, companyId).Add(x => x.BillId, billId));

        if (!staleOnLoad)
            cut.WaitForElement(".native-accounting-readiness button").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Posting blocked", cut.Find(".native-accounting-outcome[role='alert']").TextContent);
            Assert.Contains("New approval required", cut.Find(".native-accounting-evidence-grid").TextContent);
            Assert.Empty(cut.FindAll(".native-accounting-readiness button"));
            Assert.Contains(cut.FindAll(".native-accounting-actions button"), button =>
                button.TextContent.Trim() == "Submit for accounting approval" && !button.HasAttribute("disabled"));
        });
    }

    private static BillsPageHarness CreateHarness(
        Guid companyId,
        List<FinanceBillResponse> bills,
        FinanceBillDetailResponse billDetail,
        ApprovalRequestViewModel? approval = null,
        Action<ApprovalDecisionRequest>? decisionObserver = null,
        FinanceOperatingModeDecisionDto? operatingMode = null,
        SupplierBillAccountingReferenceDataDto? accountingReferenceData = null,
        Func<HttpResponseMessage>? submitAccountingResponse = null,
        Func<HttpResponseMessage>? postAccountingResponse = null)
    {
        var context = new TestContext();
        context.Services.AddOptions();
        context.Services.AddLogging();
        context.Services.AddLocalization();
        context.Services.AddSingleton(new AgentWorkApiClient(new CompanyApiTransport(
            new HttpClient { BaseAddress = new Uri("http://localhost/") }), useOfflineMode: true));
        var presentationContext = new CompanyPresentationContext();
        presentationContext.SetFormattingCulture("en-US");
        context.Services.AddSingleton<ICompanyPresentationContext>(presentationContext);
        context.Services.AddSingleton<ILocalDateTimeFormatter, LocalDateTimeFormatter>();
        context.Services.AddSingleton<INumberFormatter, NumberFormatter>();
        context.Services.AddSingleton<IMoneyFormatter, MoneyFormatter>();
        context.Services.AddSingleton(new FinanceAccessResolver());

        context.Services.AddSingleton(new OnboardingApiClient(new HttpClient(new AsyncStubHttpMessageHandler((request, _) =>
        {
            return Task.FromResult(request.RequestUri?.AbsolutePath switch
            {
                "/api/auth/me" => CreateJsonResponse(CreateCurrentUser(companyId, "owner")),
                _ => CreateNotFoundResponse()
            });
        }))
        {
            BaseAddress = new Uri("http://localhost/")
        }));

        context.Services.AddSingleton(new FinanceApiClient(new HttpClient(new AsyncStubHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri?.AbsolutePath;
            if (path == $"/internal/companies/{companyId:D}/finance/bills" && request.Method == HttpMethod.Get)
            {
                return Task.FromResult(CreateJsonResponse(bills));
            }

            if (path == $"/internal/companies/{companyId:D}/finance/bills/{billDetail.Id:D}" && request.Method == HttpMethod.Get)
            {
                return Task.FromResult(CreateJsonResponse(billDetail));
            }

            if (path == $"/api/companies/{companyId:D}/finance/operating-mode" && operatingMode is not null)
            {
                return Task.FromResult(CreateJsonResponse(operatingMode));
            }

            if (path == $"/internal/companies/{companyId:D}/finance/bills/{billDetail.Id:D}/accounting/reference-data" &&
                accountingReferenceData is not null)
            {
                return Task.FromResult(CreateJsonResponse(accountingReferenceData));
            }

            if (path == $"/internal/companies/{companyId:D}/finance/bills/{billDetail.Id:D}/accounting/submit" &&
                request.Method == HttpMethod.Post && submitAccountingResponse is not null)
            {
                return Task.FromResult(submitAccountingResponse());
            }

            if (path == $"/internal/companies/{companyId:D}/finance/bills/{billDetail.Id:D}/accounting/post" &&
                request.Method == HttpMethod.Post && postAccountingResponse is not null)
            {
                return Task.FromResult(postAccountingResponse());
            }

            return Task.FromResult(CreateNotFoundResponse());
        }))
        {
            BaseAddress = new Uri("http://localhost/")
        }));

        context.Services.AddSingleton(new ApprovalApiClient(new HttpClient(new AsyncStubHttpMessageHandler(async (request, cancellationToken) =>
        {
            if (approval is null)
            {
                return CreateNotFoundResponse();
            }

            var approvalPath = $"/api/companies/{companyId:D}/approvals/{approval.Id:D}";
            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == approvalPath)
            {
                return CreateJsonResponse(approval);
            }

            if (request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath == $"{approvalPath}/decisions")
            {
                var decision = await request.Content!.ReadFromJsonAsync<ApprovalDecisionRequest>(cancellationToken: cancellationToken)
                    ?? throw new InvalidOperationException("Expected an approval decision payload.");
                decisionObserver?.Invoke(decision);
                approval.Status = decision.Decision.StartsWith("reject", StringComparison.OrdinalIgnoreCase) ? "rejected" : "approved";
                approval.CurrentStep!.Status = approval.Status;
                approval.CurrentStep.Comment = decision.Comment;
                return CreateJsonResponse(new ApprovalDecisionResultViewModel
                {
                    Approval = approval,
                    DecidedStep = approval.CurrentStep,
                    IsFinalized = true
                });
            }

            return CreateNotFoundResponse();
        }))
        {
            BaseAddress = new Uri("http://localhost/")
        }));

        return new BillsPageHarness(context, context.Services.GetRequiredService<FakeNavigationManager>());
    }

    private static CurrentUserContextViewModel CreateCurrentUser(Guid companyId, string membershipRole) =>
        new()
        {
            Memberships =
            [
                new CompanyMembershipViewModel
                {
                    MembershipId = Guid.NewGuid(),
                    CompanyId = companyId,
                    CompanyName = "Contoso Finance",
                    MembershipRole = membershipRole,
                    Status = "active"
                }
            ],
            ActiveCompany = new ResolvedCompanyContextViewModel
            {
                MembershipId = Guid.NewGuid(),
                CompanyId = companyId,
                CompanyName = "Contoso Finance",
                MembershipRole = membershipRole,
                Status = "active"
            }
        };

    private static HttpResponseMessage CreateJsonResponse<T>(T payload) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(payload)
        };

    private static HttpResponseMessage CreateNotFoundResponse() =>
        new(HttpStatusCode.NotFound)
        {
            Content = JsonContent.Create(new { title = "Not found", detail = "Not found." })
        };

    private sealed record BillsPageHarness(TestContext Context, FakeNavigationManager Navigation) : IDisposable
    {
        public void Dispose() => Context.Dispose();
    }

    private sealed class AsyncStubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public AsyncStubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request, cancellationToken);
    }
}
