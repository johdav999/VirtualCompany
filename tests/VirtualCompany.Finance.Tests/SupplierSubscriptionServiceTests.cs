using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Finance.Tests;

public sealed class SupplierSubscriptionServiceTests
{
    [Fact]
    public void Monthly_subscription_advances_from_month_end_without_drifting()
    {
        var subscription = CreateSubscription(nextExpectedBillDateUtc: new DateTime(2026, 1, 31, 12, 0, 0, DateTimeKind.Utc));
        subscription.Activate();

        subscription.AdvanceAfterConfirmedBill(new DateTime(2026, 1, 31, 8, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 2, 28, 0, 0, 0, DateTimeKind.Utc), subscription.NextExpectedBillDateUtc);

        subscription.AdvanceAfterConfirmedBill(new DateTime(2026, 2, 28, 8, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 3, 31, 0, 0, 0, DateTimeKind.Utc), subscription.NextExpectedBillDateUtc);
    }

    [Theory]
    [InlineData(0, 0, 5, "monthly")]
    [InlineData(100, -1, 5, "monthly")]
    [InlineData(100, 0, -1, "monthly")]
    [InlineData(100, 0, 5, "weekly")]
    public void Invalid_terms_are_rejected(decimal expectedAmount, decimal amountTolerance, int dateToleranceDays, string cadence)
    {
        Assert.ThrowsAny<ArgumentException>(() => CreateSubscription(
            expectedAmount: expectedAmount,
            amountTolerance: amountTolerance,
            dateToleranceDays: dateToleranceDays,
            cadence: cadence));
    }

    [Fact]
    public async Task Laura_previews_matches_without_creating_records_and_uses_tenant_owned_bills()
    {
        await using var fixture = await SupplierSubscriptionFixture.CreateAsync();
        var company = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var billId = Guid.NewGuid();
        await fixture.SeedCompanySupplierBillAndSubscriptionAsync(company, Guid.NewGuid(), billId, active: true);
        await fixture.SeedCompanySupplierBillAndSubscriptionAsync(foreign, Guid.NewGuid(), Guid.NewGuid(), active: true);
        var service = fixture.CreateService();

        var preview = await service.PreviewBillAsync(new(company, billId), default);

        Assert.False(preview.Recorded.HasContext);
        Assert.True(Assert.Single(preview.Candidates).WithinAutomaticThreshold);
        Assert.Empty(await fixture.DbContext.SupplierSubscriptionBillMatches.IgnoreQueryFilters().ToArrayAsync());
        var denied = await service.PreviewBillAsync(new(foreign, billId), default);
        Assert.Equal("not_found", denied.Recorded.Status);
        Assert.Empty(denied.Candidates);
    }

    [Fact]
    public async Task Expected_charges_remain_separate_from_a_linked_payable_and_other_currencies()
    {
        await using var fixture = await SupplierSubscriptionFixture.CreateAsync();
        var company = Guid.NewGuid();
        var supplier = Guid.NewGuid();
        var foreignCompany = Guid.NewGuid();
        var foreignSupplier = Guid.NewGuid();
        var billId = Guid.NewGuid();
        await fixture.SeedCompanySupplierBillAndSubscriptionAsync(company, supplier, billId, active: false);
        await fixture.SeedCompanySupplierBillAndSubscriptionAsync(foreignCompany, foreignSupplier, Guid.NewGuid(), active: true);
        var asOf = new DateOnly(2026, 1, 31);
        var through = new DateOnly(2026, 2, 20);
        var retained = CreateSubscription(company, supplier, "Already invoiced", nextExpectedBillDateUtc: new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc),
            status: SupplierSubscriptionStatuses.Active);
        var future = CreateSubscription(company, supplier, "Expected renewal", nextExpectedBillDateUtc: new DateTime(2026, 2, 5, 0, 0, 0, DateTimeKind.Utc),
            expectedAmount: 75m, status: SupplierSubscriptionStatuses.Active);
        var foreign = CreateSubscription(foreignCompany, foreignSupplier, "Foreign renewal", nextExpectedBillDateUtc: new DateTime(2026, 2, 5, 0, 0, 0, DateTimeKind.Utc),
            status: SupplierSubscriptionStatuses.Active);
        fixture.DbContext.SupplierSubscriptions.AddRange(retained, future, foreign);
        await fixture.DbContext.SaveChangesAsync();
        var subscriptions = fixture.CreateService();
        await subscriptions.LinkReceiptEvidenceAsync(new(company, retained.Id, billId, "Linked invoice evidence", Guid.NewGuid(), "Reviewer"), default);
        var report = new FinanceOperationalReportDto(company, asOf, asOf.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            through, "UTC", "fixture", "Booked", "Forecast", "SEK", null, [],
            [new(billId, "bill", "BILL-1", "Supplier", asOf.AddDays(10).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                0, "current", 100m, "SEK", "booked", asOf.ToDateTime(TimeOnly.MinValue), "")],
            [new("SEK", 0m, 0m, 100m, 0m, 1_000m, 0m, 100m, 900m)], [], []);
        var agent = fixture.CreateAgent(report);
        var projection = await agent.ProjectExpectedChargesAsync(report, null, default);
        var expected = Assert.Single(projection.Items);
        Assert.Equal(future.Id, expected.SubscriptionId);
        Assert.Equal(75m, expected.Amount);
        Assert.Equal("SEK", expected.Currency);
        Assert.Equal(new DateOnly(2026, 2, 5), expected.ExpectedDate);
        Assert.Contains($"subscriptionId={future.Id:D}", expected.Path, StringComparison.Ordinal);
        Assert.Equal(1, projection.AlreadyRecordedCount);
        Assert.Empty((await agent.ProjectExpectedChargesAsync(report with { CurrencyFilter = "USD" }, null, default)).Items);
        Assert.True((await agent.ProjectExpectedChargesAsync(report with { AsOfDate = asOf.AddDays(-1) }, null, default)).HistoricalCutoff);

        var output = await agent.ExecuteAsync(new(SupplierSubscriptionAgentToolIds.ForecastCharges,
            new(company, Guid.NewGuid(), Guid.NewGuid(), ToolActionType.Read, "finance"),
            new Dictionary<string, JsonNode?> { ["currency"] = "SEK" }), default);
        Assert.True(output.Success);
        var totals = Assert.Single(output.Data["result"]!["currencies"]!.AsArray());
        Assert.Equal(100m, totals!["recordedExpectedOutflows"]!.GetValue<decimal>());
        Assert.Equal(825m, totals["subscriptionAdjustedEndingCash"]!.GetValue<decimal>());

        var review = new InternalToolExecutionRequest(SupplierSubscriptionAgentToolIds.PreviewChange,
            new(company, Guid.NewGuid(), Guid.NewGuid(), ToolActionType.Recommend, "finance", ActorUserId: Guid.NewGuid()),
            new Dictionary<string, JsonNode?> { ["subscriptionId"] = future.Id.ToString("D"),
                ["expectedUpdatedUtc"] = future.UpdatedUtc.ToUniversalTime().AddDays(-1).ToString("O"),
                ["action"] = "amend_terms", ["reason"] = "New quote", ["terms"] = new JsonObject { ["expectedAmount"] = 80m } });
        Assert.Equal("finance_subscription_stale_terms", (await agent.ExecuteAsync(review, default)).ErrorCode);
        var current = review.Payload.ToDictionary(item => item.Key, item => item.Value?.DeepClone());
        current["expectedUpdatedUtc"] = DateTime.SpecifyKind(future.UpdatedUtc, DateTimeKind.Utc).ToString("O");
        var proposal = await agent.ExecuteAsync(review with { Payload = current }, default);
        Assert.True(proposal.Success);
        Assert.Equal(80m, proposal.Data["result"]?["proposed"]?["expectedAmount"]?.GetValue<decimal>());
        Assert.Equal(75m, (await subscriptions.GetAsync(new GetSupplierSubscriptionQuery(company, future.Id), default))!.ExpectedAmount);
    }

    [Fact]
    public async Task Approved_receipt_and_match_actions_use_exact_company_evidence_and_replay_once()
    {
        await using var fixture = await SupplierSubscriptionFixture.CreateAsync();
        var db = fixture.DbContext;
        var company = Guid.NewGuid();
        var supplier = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        await fixture.SeedCompanySupplierBillAndSubscriptionAsync(company, supplier, billId, active: true);
        await fixture.SeedCompanySupplierBillAndSubscriptionAsync(foreign, Guid.NewGuid(), Guid.NewGuid(), active: true);
        var agreement = await db.SupplierSubscriptions.IgnoreQueryFilters().SingleAsync(item => item.CompanyId == company);
        var alternative = CreateSubscription(company, supplier, "Competing agreement", status: SupplierSubscriptionStatuses.Active);
        var bill = await db.FinanceBills.IgnoreQueryFilters().SingleAsync(item => item.Id == billId);
        var document = new CompanyKnowledgeDocument(Guid.NewGuid(), company, "Supplier receipt", CompanyKnowledgeDocumentType.Reference,
            "receipt-fixture", null, "receipt.pdf", "application/pdf", ".pdf", 300,
            accessScope: new CompanyKnowledgeDocumentAccessScope(company, CompanyKnowledgeDocumentAccessScope.CompanyVisibility));
        document.MarkScanClean();
        db.CompanyKnowledgeDocuments.Add(document);
        db.Entry(bill).Property(item => item.DocumentId).CurrentValue = document.Id;
        db.SupplierSubscriptions.Add(alternative);
        db.Users.AddRange(new User(actor, "reviewer@example.test", "Reviewer", "test", actor.ToString("N")),
            new User(approver, "approver@example.test", "Approver", "test", approver.ToString("N")));
        db.CompanyMemberships.AddRange(
            new CompanyMembership(Guid.NewGuid(), company, actor, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
            new CompanyMembership(Guid.NewGuid(), company, approver, CompanyMembershipRole.FinanceApprover, CompanyMembershipStatus.Active));
        db.Agents.Add(new Agent(agentId, company, "finance", "Finance agent", "Finance Manager", "Finance", null, AgentSeniority.Senior));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new SupplierSubscriptionService(db, new PersistedSubscriptionAudit(db),
            NullLogger<SupplierSubscriptionService>.Instance, new FixtureReceiptAccess());

        var link = Assert.Single(await service.ReadReviewedActionsAsync(new(company, billId, agreement.Id, actor, agentId), default));
        Assert.Equal(SupplierSubscriptionAgentToolIds.LinkReceipt, link.Action);
        Assert.Equal(document.Id, link.DocumentId);
        Assert.Empty(await service.ReadReviewedActionsAsync(new(foreign, billId, agreement.Id, actor, agentId), default));
        var stale = await ApproveAsync(link);
        var changed = await db.SupplierSubscriptions.IgnoreQueryFilters().SingleAsync(item => item.Id == agreement.Id);
        changed.UpdateTerms(changed.Name, changed.Currency, changed.ExpectedAmount, changed.Cadence, changed.BillingDay,
            changed.StartDateUtc, changed.NextExpectedBillDateUtc, 1m, changed.DateToleranceDays, changed.EndDateUtc,
            changed.ContractReference, changed.Description, changed.NoticePeriodDays, changed.AutoRenews, changed.ContractDocumentId);
        await db.SaveChangesAsync();
        var denied = await Assert.ThrowsAsync<SupplierSubscriptionReviewedActionException>(() => service.ApplyReviewedActionAsync(stale, default));
        Assert.Equal("finance_subscription_review_stale", denied.ReasonCode);
        Assert.Empty(await db.SupplierSubscriptionBillMatches.IgnoreQueryFilters().ToArrayAsync());
        var current = Assert.Single(await service.ReadReviewedActionsAsync(new(company, billId, agreement.Id, actor, agentId), default));
        var pending = await ApproveAsync(current, approve: false);
        Assert.Equal("finance_subscription_review_required",
            (await Assert.ThrowsAsync<SupplierSubscriptionReviewedActionException>(() => service.ApplyReviewedActionAsync(pending, default))).ReasonCode);
        var wrongDocument = await ApproveAsync(current with { DocumentId = Guid.NewGuid() });
        Assert.Equal("finance_subscription_review_stale",
            (await Assert.ThrowsAsync<SupplierSubscriptionReviewedActionException>(() => service.ApplyReviewedActionAsync(wrongDocument, default))).ReasonCode);
        var approvedLink = await ApproveAsync(current);
        var linked = await service.ApplyReviewedActionAsync(approvedLink, default);
        var suggestion = Assert.Single(linked.Suggestions);
        Assert.Equal(SupplierSubscriptionMatchMethods.ReceiptEvidence, suggestion.MatchMethod);
        Assert.Equal(suggestion.Id, Assert.Single((await service.ApplyReviewedActionAsync(approvedLink, default)).Suggestions).Id);
        Assert.Empty(await service.ReadReviewedActionsAsync(new(company, billId, alternative.Id, actor, agentId), default));

        var confirm = Assert.Single(await service.ReadReviewedActionsAsync(new(company, billId, agreement.Id, actor, agentId), default));
        Assert.Equal(suggestion.Id, confirm.MatchId);
        Assert.Equal(SupplierSubscriptionAgentToolIds.ConfirmBillMatch, confirm.Action);
        var approvedConfirm = await ApproveAsync(confirm);
        var confirmed = await service.ApplyReviewedActionAsync(approvedConfirm, default);
        var replay = await service.ApplyReviewedActionAsync(approvedConfirm, default);
        Assert.Equal(suggestion.Id, confirmed.Match?.Id);
        Assert.Equal(confirmed.Match?.Id, replay.Match?.Id);
        Assert.Equal(2, await db.AuditEvents.IgnoreQueryFilters().CountAsync(item => item.RelatedToolExecutionAttemptId != null));
        Assert.Single(await db.SupplierSubscriptionBillMatches.IgnoreQueryFilters().ToArrayAsync());

        async Task<ApplyReviewedSupplierSubscriptionActionCommand> ApproveAsync(SupplierSubscriptionReviewedAction action, bool approve = true)
        {
            var args = new Dictionary<string, JsonNode?> { ["billId"] = billId.ToString("D"),
                ["subscriptionId"] = agreement.Id.ToString("D"), ["expectedEvidenceHash"] = action.EvidenceHash };
            if (action.MatchId is Guid matchId) args["matchId"] = matchId.ToString("D");
            else args["documentId"] = action.DocumentId!.Value.ToString("D");
            var attempt = new ToolExecutionAttempt(Guid.NewGuid(), company, agentId, action.Action, ToolActionType.Execute, "finance", args);
            var approval = new ApprovalRequest(Guid.NewGuid(), company, agentId, attempt.Id, actor, action.Action,
                ToolActionType.Execute, CompanyMembershipRole.FinanceApprover.ToStorageValue(),
                new Dictionary<string, JsonNode?> { ["expectedEvidenceHash"] = action.EvidenceHash });
            if (approve)
                approval.ApproveCurrentStep(approval.CurrentActionableStep!.Id, approver, "Reviewed");
            attempt.MarkAwaitingApproval(approval.Id, null);
            db.ToolExecutionAttempts.Add(attempt);
            db.ApprovalRequests.Add(approval);
            await db.SaveChangesAsync();
            return new(company, billId, agreement.Id, action.MatchId, action.DocumentId, action.EvidenceHash,
                actor, agentId, approval.Id, attempt.Id);
        }
    }

    [Fact]
    public async Task Eligible_bill_is_confirmed_once_and_advances_schedule_once()
    {
        await using var fixture = await SupplierSubscriptionFixture.CreateAsync();
        var companyId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        await fixture.SeedCompanySupplierBillAndSubscriptionAsync(companyId, supplierId, billId, active: true);

        var service = fixture.CreateService();
        var first = await service.EvaluateBillAsync(new EvaluateSupplierSubscriptionBillCommand(companyId, billId, Guid.NewGuid(), "Finance user"), CancellationToken.None);
        var second = await service.EvaluateBillAsync(new EvaluateSupplierSubscriptionBillCommand(companyId, billId, Guid.NewGuid(), "Finance user"), CancellationToken.None);

        Assert.Equal("confirmed", first.Status);
        Assert.Equal("confirmed", second.Status);
        Assert.NotNull(first.Match);

        var matches = await fixture.DbContext.SupplierSubscriptionBillMatches.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.BillId == billId).ToListAsync();
        Assert.Single(matches);
        Assert.Equal(SupplierSubscriptionMatchStatuses.Confirmed, matches[0].Status);

        var subscription = await fixture.DbContext.SupplierSubscriptions.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId);
        Assert.Equal(new DateTime(2026, 2, 28, 0, 0, 0, DateTimeKind.Utc), subscription.NextExpectedBillDateUtc);

        var bill = await fixture.DbContext.FinanceBills.IgnoreQueryFilters().SingleAsync(x => x.Id == billId);
        Assert.Equal("pending_approval", bill.Status);
        Assert.Equal(FinanceDocumentPostingStatuses.Draft, bill.PostingStatus);
    }

    [Fact]
    public async Task Ambiguous_bill_creates_suggestions_without_advancing_schedule()
    {
        await using var fixture = await SupplierSubscriptionFixture.CreateAsync();
        var companyId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        await fixture.SeedCompanySupplierBillAndSubscriptionAsync(companyId, supplierId, billId, active: true, subscriptionName: "Cloud platform");
        fixture.DbContext.SupplierSubscriptions.Add(CreateSubscription(companyId, supplierId, "Cloud platform secondary", status: SupplierSubscriptionStatuses.Active));
        await fixture.DbContext.SaveChangesAsync();

        var result = await fixture.CreateService().EvaluateBillAsync(new EvaluateSupplierSubscriptionBillCommand(companyId, billId, Guid.NewGuid(), "Finance user"), CancellationToken.None);

        Assert.Equal("needs_review", result.Status);
        Assert.Equal(2, result.Suggestions.Count);
        Assert.All(result.Suggestions, suggestion => Assert.Equal(SupplierSubscriptionMatchStatuses.Suggested, suggestion.Status));

        var subscriptions = await fixture.DbContext.SupplierSubscriptions.IgnoreQueryFilters().Where(x => x.CompanyId == companyId).ToListAsync();
        Assert.All(subscriptions, subscription => Assert.Equal(new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc), subscription.NextExpectedBillDateUtc));
    }

    [Fact]
    public async Task Confirming_one_suggestion_rejects_competing_suggestions_and_advances_once()
    {
        await using var fixture = await SupplierSubscriptionFixture.CreateAsync();
        var companyId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        await fixture.SeedCompanySupplierBillAndSubscriptionAsync(companyId, supplierId, billId, active: true, subscriptionName: "Cloud platform");
        fixture.DbContext.SupplierSubscriptions.Add(CreateSubscription(companyId, supplierId, "Cloud platform secondary", status: SupplierSubscriptionStatuses.Active));
        await fixture.DbContext.SaveChangesAsync();

        var service = fixture.CreateService();
        var evaluated = await service.EvaluateBillAsync(new EvaluateSupplierSubscriptionBillCommand(companyId, billId, Guid.NewGuid(), "Finance user"), CancellationToken.None);
        var confirmed = await service.DecideMatchAsync(new DecideSupplierSubscriptionMatchCommand(companyId, evaluated.Suggestions[0].Id, true, Guid.NewGuid(), "Finance user"), CancellationToken.None);

        Assert.Equal("confirmed", confirmed.Status);
        var matches = await fixture.DbContext.SupplierSubscriptionBillMatches.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.BillId == billId).ToListAsync();
        Assert.Single(matches, x => x.Status == SupplierSubscriptionMatchStatuses.Confirmed);
        Assert.Single(matches, x => x.Status == SupplierSubscriptionMatchStatuses.Rejected);
    }

    [Fact]
    public async Task Cross_company_supplier_is_rejected_without_disclosure()
    {
        await using var fixture = await SupplierSubscriptionFixture.CreateAsync();
        var companyAId = Guid.NewGuid();
        var companyBId = Guid.NewGuid();
        var supplierBId = Guid.NewGuid();
        fixture.DbContext.Companies.Add(new Company(companyAId, "Company A"));
        fixture.DbContext.Companies.Add(new Company(companyBId, "Company B"));
        fixture.DbContext.FinanceCounterparties.Add(new FinanceCounterparty(supplierBId, companyBId, "Other supplier", "supplier"));
        await fixture.DbContext.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.CreateService().CreateAsync(
            new CreateSupplierSubscriptionCommand(companyAId, supplierBId, "Other contract", "SEK", 100m, "monthly", 1, DateTime.UtcNow, DateTime.UtcNow, 0m, 5, null, null, null, 30, false, null, Guid.NewGuid(), "Finance user"),
            CancellationToken.None));
    }

    [Fact]
    public async Task Query_filters_scope_subscriptions_and_matches_by_company()
    {
        var companyAId = Guid.NewGuid();
        var companyBId = Guid.NewGuid();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using (var seedContext = CreateContext(connection, new TestCompanyContextAccessor(null, null)))
        {
            await seedContext.Database.EnsureCreatedAsync();
            var supplierAId = Guid.NewGuid();
            var supplierBId = Guid.NewGuid();
            var billAId = Guid.NewGuid();
            var billBId = Guid.NewGuid();
            var subscriptionA = CreateSubscription(companyAId, supplierAId, "A", status: SupplierSubscriptionStatuses.Active);
            var subscriptionB = CreateSubscription(companyBId, supplierBId, "B", status: SupplierSubscriptionStatuses.Active);
            seedContext.Companies.Add(new Company(companyAId, "Company A"));
            seedContext.Companies.Add(new Company(companyBId, "Company B"));
            seedContext.FinanceCounterparties.Add(new FinanceCounterparty(supplierAId, companyAId, "Supplier A", "supplier"));
            seedContext.FinanceCounterparties.Add(new FinanceCounterparty(supplierBId, companyBId, "Supplier B", "supplier"));
            seedContext.FinanceBills.Add(new FinanceBill(billAId, companyAId, supplierAId, "A-1", new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 2, 15, 0, 0, 0, DateTimeKind.Utc), 100m, "SEK", "pending_approval"));
            seedContext.FinanceBills.Add(new FinanceBill(billBId, companyBId, supplierBId, "B-1", new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 2, 15, 0, 0, 0, DateTimeKind.Utc), 100m, "SEK", "pending_approval"));
            seedContext.SupplierSubscriptions.Add(subscriptionA);
            seedContext.SupplierSubscriptions.Add(subscriptionB);
            seedContext.SupplierSubscriptionBillMatches.Add(new SupplierSubscriptionBillMatch(Guid.NewGuid(), companyAId, subscriptionA.Id, billAId, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc), 100m, 100m, SupplierSubscriptionMatchStatuses.Suggested, SupplierSubscriptionMatchMethods.Automatic, 100, "Company A match"));
            seedContext.SupplierSubscriptionBillMatches.Add(new SupplierSubscriptionBillMatch(Guid.NewGuid(), companyBId, subscriptionB.Id, billBId, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc), 100m, 100m, SupplierSubscriptionMatchStatuses.Suggested, SupplierSubscriptionMatchMethods.Automatic, 100, "Company B match"));
            await seedContext.SaveChangesAsync();
        }

        var accessor = new TestCompanyContextAccessor(companyAId, Guid.NewGuid());
        await using var dbContext = CreateContext(connection, accessor);
        Assert.Single(await dbContext.SupplierSubscriptions.ToListAsync());
        Assert.Single(await dbContext.SupplierSubscriptionBillMatches.ToListAsync());
        accessor.SetCompanyId(companyBId);
        Assert.Single(await dbContext.SupplierSubscriptions.ToListAsync());
        Assert.Single(await dbContext.SupplierSubscriptionBillMatches.ToListAsync());
    }

    [Fact]
    public async Task Receipt_evidence_link_creates_reviewable_match_without_advancing_or_approving_bill()
    {
        await using var fixture = await SupplierSubscriptionFixture.CreateAsync();
        var companyId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        await fixture.SeedCompanySupplierBillAndSubscriptionAsync(companyId, supplierId, billId, active: true);
        var subscription = await fixture.DbContext.SupplierSubscriptions.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId);

        var service = fixture.CreateService();
        var first = await service.LinkReceiptEvidenceAsync(new LinkSupplierSubscriptionReceiptEvidenceCommand(companyId, subscription.Id, billId, "Receipt for recurring cloud service.", Guid.NewGuid(), "Finance user"), CancellationToken.None);
        var second = await service.LinkReceiptEvidenceAsync(new LinkSupplierSubscriptionReceiptEvidenceCommand(companyId, subscription.Id, billId, "Receipt for recurring cloud service.", Guid.NewGuid(), "Finance user"), CancellationToken.None);

        Assert.Equal("needs_review", first.Status);
        Assert.Equal("needs_review", second.Status);
        Assert.Single(first.Suggestions);
        Assert.Equal(SupplierSubscriptionMatchStatuses.Suggested, first.Suggestions[0].Status);
        Assert.Equal(SupplierSubscriptionMatchMethods.ReceiptEvidence, first.Suggestions[0].MatchMethod);

        var matches = await fixture.DbContext.SupplierSubscriptionBillMatches.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.BillId == billId).ToListAsync();
        Assert.Single(matches);
        Assert.Equal(SupplierSubscriptionMatchStatuses.Suggested, matches[0].Status);

        var storedSubscription = await fixture.DbContext.SupplierSubscriptions.IgnoreQueryFilters().SingleAsync(x => x.Id == subscription.Id);
        Assert.Equal(new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc), storedSubscription.NextExpectedBillDateUtc);

        var bill = await fixture.DbContext.FinanceBills.IgnoreQueryFilters().SingleAsync(x => x.Id == billId);
        Assert.Equal("pending_approval", bill.Status);
        Assert.Equal(FinanceDocumentPostingStatuses.Draft, bill.PostingStatus);
    }
    private static SupplierSubscription CreateSubscription(
        Guid? companyId = null,
        Guid? counterpartyId = null,
        string name = "Cloud platform",
        decimal expectedAmount = 100m,
        decimal amountTolerance = 0m,
        int dateToleranceDays = 5,
        string cadence = "monthly",
        DateTime? nextExpectedBillDateUtc = null,
        string status = SupplierSubscriptionStatuses.Draft) =>
        new(
            Guid.NewGuid(),
            companyId ?? Guid.NewGuid(),
            counterpartyId ?? Guid.NewGuid(),
            name,
            "SEK",
            expectedAmount,
            cadence,
            31,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            nextExpectedBillDateUtc ?? new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc),
            amountTolerance,
            dateToleranceDays,
            null,
            null,
            null,
            30,
            true,
            null,
            status);

    private static VirtualCompanyDbContext CreateContext(SqliteConnection connection, ICompanyContextAccessor? accessor = null) =>
        new(new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlite(connection).Options, accessor);

    private sealed class SupplierSubscriptionFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        public VirtualCompanyDbContext DbContext { get; }
        private RecordingAuditWriter Audit { get; } = new();

        private SupplierSubscriptionFixture(SqliteConnection connection, VirtualCompanyDbContext dbContext)
        {
            _connection = connection;
            DbContext = dbContext;
        }

        public static async Task<SupplierSubscriptionFixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var dbContext = CreateContext(connection, new TestCompanyContextAccessor(null, null));
            await dbContext.Database.EnsureCreatedAsync();
            return new SupplierSubscriptionFixture(connection, dbContext);
        }

        public SupplierSubscriptionService CreateService() =>
            new(DbContext, Audit, NullLogger<SupplierSubscriptionService>.Instance);

        public FinanceSubscriptionAgentService CreateAgent(FinanceOperationalReportDto report)
        {
            var service = CreateService();
            return new(service, new SupplierSubscriptionIntakeProposalService(DbContext, service, Audit,
                NullLogger<SupplierSubscriptionIntakeProposalService>.Instance), new RetainedReport(report), DbContext,
                new FixedTime(report.ObservedAtUtc));
        }

        public async Task SeedCompanySupplierBillAndSubscriptionAsync(Guid companyId, Guid supplierId, Guid billId, bool active, string subscriptionName = "Cloud platform")
        {
            DbContext.Companies.Add(new Company(companyId, "Test company"));
            DbContext.FinanceCounterparties.Add(new FinanceCounterparty(supplierId, companyId, "Cloud Supplier", "supplier"));
            DbContext.FinanceBills.Add(new FinanceBill(
                billId,
                companyId,
                supplierId,
                "BILL-1",
                new DateTime(2026, 1, 31, 10, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 2, 15, 10, 0, 0, DateTimeKind.Utc),
                100m,
                "SEK",
                "pending_approval",
                postingStatus: FinanceDocumentPostingStatuses.Draft));
            DbContext.SupplierSubscriptions.Add(CreateSubscription(companyId, supplierId, subscriptionName, status: active ? SupplierSubscriptionStatuses.Active : SupplierSubscriptionStatuses.Draft));
            await DbContext.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await DbContext.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class RetainedReport(FinanceOperationalReportDto report) : IFinanceOperationalReportService
    {
        public Task<FinanceOperationalReportDto> GetAsync(GetFinanceOperationalReportQuery query, CancellationToken token) =>
            Task.FromResult(report);
    }

    private sealed class FixedTime(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc);
    }

    private sealed class RecordingAuditWriter : IAuditEventWriter
    {
        public List<AuditEventWriteRequest> Events { get; } = [];
        public Task WriteAsync(AuditEventWriteRequest auditEvent, CancellationToken cancellationToken)
        {
            Events.Add(auditEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class PersistedSubscriptionAudit(VirtualCompanyDbContext db) : IAuditEventWriter
    {
        public Task WriteAsync(AuditEventWriteRequest item, CancellationToken cancellationToken)
        {
            db.AuditEvents.Add(new AuditEvent(Guid.NewGuid(), item.CompanyId, item.ActorType, item.ActorId,
                item.Action, item.TargetType, item.TargetId, item.Outcome, item.RationaleSummary, item.DataSources,
                item.Metadata, item.CorrelationId, item.OccurredUtc));
            return Task.CompletedTask;
        }
    }

    private sealed class FixtureReceiptAccess : IKnowledgeAccessPolicyEvaluator
    {
        public bool CanAccess(CompanyKnowledgeAccessContext accessContext, CompanyKnowledgeDocument document) =>
            accessContext.CompanyId == document.CompanyId && accessContext.UserId.HasValue;
    }

    private sealed class TestCompanyContextAccessor : ICompanyContextAccessor
    {
        public TestCompanyContextAccessor(Guid? companyId, Guid? userId)
        {
            CompanyId = companyId;
            UserId = userId;
        }

        public Guid? CompanyId { get; private set; }
        public Guid? UserId { get; }
        public bool IsResolved => CompanyId.HasValue;
        public ResolvedCompanyMembershipContext? Membership => null;
        public void SetCompanyId(Guid? companyId) => CompanyId = companyId;
        public void SetCompanyContext(ResolvedCompanyMembershipContext? companyContext) => CompanyId = companyContext?.CompanyId;
    }
}

