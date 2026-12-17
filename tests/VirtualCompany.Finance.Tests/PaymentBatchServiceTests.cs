using System.Diagnostics.Metrics;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Finance.Tests;

public sealed class PaymentBatchServiceTests
{
    [Fact]
    public async Task Laura_prepares_only_reviewed_obligations_and_submits_a_separate_native_batch_approval()
    {
        await using var fixture = await Fixture.CreateAsync();
        var tool = new FinancePaymentsAgentService(fixture.Service, fixture.CreateExecutionReader());
        var selection = new Dictionary<string, JsonNode?>
        {
            ["plannedExecutionDate"] = JsonValue.Create(fixture.PlannedDate.ToString("yyyy-MM-dd")),
            ["obligations"] = new JsonArray(new JsonObject
            {
                ["obligationType"] = PaymentBatchObligationTypes.SupplierPaymentProposal,
                ["sourceId"] = fixture.ProposalId
            })
        };
        var preview = await ExecuteAsync(FinancePaymentsAgentTools.PreviewBatch, ToolActionType.Recommend, selection);
        Assert.True(preview.Success, preview.UserSafeSummary);
        var review = preview.Data["result"]!.AsObject();
        Assert.True(review["isReady"]!.GetValue<bool>());
        Assert.NotNull(review["reviewHash"]);
        Assert.DoesNotContain("1234567", review.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("•••• 567", review.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(await fixture.Db.PaymentBatches.AsNoTracking().ToListAsync());
        var prepare = selection.ToDictionary(pair => pair.Key, pair => pair.Value?.DeepClone());
        prepare["name"] = JsonValue.Create("Reviewed supplier obligations");
        prepare["expectedReviewHash"] = review["reviewHash"]!.DeepClone();
        var denied = await ExecuteAsync(FinancePaymentsAgentTools.PrepareBatch, ToolActionType.Execute, prepare);
        Assert.False(denied.Success);
        Assert.Equal("finance_payment_agent_approval_required", denied.ErrorCode);
        Assert.Empty(await fixture.Db.PaymentBatches.AsNoTracking().ToListAsync());

        var approvalId = Guid.NewGuid();
        await fixture.Service.RegisterBeneficiaryAsync(new(fixture.CompanyId, "supplier", fixture.SupplierId,
            "Nordic Supplies AB", PaymentRails.Bankgiro, "8765432", "•••• 432", "SEK",
            "beneficiary-check-new", new string('b', 64), fixture.CreatorId), default);
        var stale = await ExecuteAsync(FinancePaymentsAgentTools.PrepareBatch, ToolActionType.Execute, prepare, approvalId);
        Assert.False(stale.Success);
        Assert.Equal(PaymentAgentReasonCodes.ReviewChanged, stale.ErrorCode);
        Assert.Empty(await fixture.Db.PaymentBatches.AsNoTracking().ToListAsync());

        preview = await ExecuteAsync(FinancePaymentsAgentTools.PreviewBatch, ToolActionType.Recommend, selection);
        prepare["expectedReviewHash"] = preview.Data["result"]!["reviewHash"]!.DeepClone();
        var prepared = await ExecuteAsync(FinancePaymentsAgentTools.PrepareBatch, ToolActionType.Execute, prepare, approvalId);
        Assert.True(prepared.Success, prepared.UserSafeSummary);
        var batch = prepared.Data["result"]!;
        Assert.Equal(PaymentBatchStatuses.Validated, batch["status"]!.GetValue<string>());
        var batchId = batch["batchId"]!.GetValue<Guid>();
        Assert.Null(batch["approvalId"]);
        Assert.DoesNotContain("8765432", batch.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("•••• 432", batch.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal($"/finance/payments/batches/{batchId:D}?companyId={fixture.CompanyId:D}", batch["path"]!.GetValue<string>());
        var replay = await ExecuteAsync(FinancePaymentsAgentTools.PrepareBatch, ToolActionType.Execute, prepare, approvalId);
        Assert.Equal(batchId, replay.Data["result"]!["batchId"]!.GetValue<Guid>());
        Assert.Single(await fixture.Db.PaymentBatches.AsNoTracking().ToListAsync());

        var duplicate = await ExecuteAsync(FinancePaymentsAgentTools.PreviewBatch, ToolActionType.Recommend, selection);
        Assert.False(duplicate.Data["result"]!["isReady"]!.GetValue<bool>());
        Assert.Contains(PaymentBatchReasonCodes.ObligationDuplicate, duplicate.Data["result"]!.ToJsonString(), StringComparison.Ordinal);
        var submit = batch["submission"]!.AsObject().ToDictionary(pair => pair.Key, pair => pair.Value?.DeepClone());
        var submitApprovalId = Guid.NewGuid();
        var submitted = await ExecuteAsync(FinancePaymentsAgentTools.SubmitBatchReview, ToolActionType.Execute, submit, submitApprovalId);
        Assert.True(submitted.Success, submitted.UserSafeSummary);
        var decision = submitted.Data["result"]!;
        Assert.Equal(PaymentBatchStatuses.AwaitingApproval, decision["status"]!.GetValue<string>());
        Assert.NotEqual(submitApprovalId, decision["approvalId"]!.GetValue<Guid>());
        Assert.Single(await fixture.Db.PaymentBatchApprovalBindings.AsNoTracking().ToListAsync());
        Assert.Empty(await fixture.Db.PaymentBatchExecutions.AsNoTracking().ToListAsync());
        Assert.Empty(await fixture.Db.Payments.AsNoTracking().ToListAsync());

        Task<InternalToolExecutionResponse> ExecuteAsync(string toolName, ToolActionType action,
            Dictionary<string, JsonNode?> payload, Guid? approved = null) =>
            tool.ExecuteAsync(new(toolName, new(fixture.CompanyId, Guid.NewGuid(), Guid.NewGuid(), action, "finance",
                ActorUserId: fixture.CreatorId, ApprovedRequestId: approved), payload), default);
    }

    [Fact]
    public async Task Laura_requires_unique_confirmed_payment_evidence_before_a_bank_row_can_be_matched()
    {
        await using var fixture = await Fixture.CreateAsync();
        var batch = await fixture.CreateSubmittedBatchAsync();
        var executionService = fixture.CreateExecutionReader();
        var now = new DateTime(2026, 8, 31, 10, 0, 0, DateTimeKind.Utc);
        var bankAccount = await fixture.Db.CompanyBankAccounts.SingleAsync();
        var bankConnection = new BankConnection(Guid.NewGuid(), fixture.CompanyId, "enable-banking", "SE|FIXTURE",
            "Fixture bank", fixture.CreatorId, now);
        var execution = new PaymentBatchExecution(Guid.NewGuid(), fixture.CompanyId, batch.Summary.Id,
            batch.Summary.InstructionSetVersion, batch.Approval!.BindingId, bankConnection.Id, bankAccount.Id,
            bankConnection.ProviderKey, new string('a', 64), "retained-fixture-execution", fixture.CreatorId, null, now);
        const string providerReference = "fixture-bank-payment-sole-reference";
        execution.BeginSubmission(now);
        execution.RecordSubmission(providerReference, null, "ACSC", true, false, false, now);
        var instruction = Assert.Single(batch.Instructions);
        var obligation = Assert.Single(batch.Obligations);
        var paid = new Payment(Guid.NewGuid(), fixture.CompanyId, PaymentTypes.Outgoing, instruction.Amount, instruction.Currency,
            now, PaymentMethods.BankTransfer, PaymentStatuses.Completed, "Fixture bill payment");
        var allocation = new PaymentAllocation(Guid.NewGuid(), fixture.CompanyId, paid.Id, null, fixture.BillId,
            instruction.Amount, instruction.Currency);
        var retainedInstruction = new PaymentExecutionInstruction(Guid.NewGuid(), fixture.CompanyId, execution.Id,
            instruction.Id, obligation.Id, 1, instruction.Amount, instruction.Currency,
            "Fixture supplier", "•••• 123", now);
        retainedInstruction.RecordStatus("fixture-transfer-part", "ACSC", null, now);
        retainedInstruction.Materialize(paid.Id, allocation.Id, now);
        var statement = new BankStatementImport(Guid.NewGuid(), fixture.CompanyId, bankAccount.Id,
            "fixture-import", "PAY-AUG-31", new string('b', 64), fixture.CreatorId, now);
        var booked = Row("matching-booked-row", providerReference, 'c');
        var sameAmount = Row("same-amount-other-row", "different-provider-reference", 'd');
        fixture.Db.AddRange(bankConnection, execution, paid, allocation, retainedInstruction, statement, booked, sameAmount,
            Source(booked), Source(sameAmount));
        await fixture.Db.SaveChangesAsync();

        var summary = Assert.Single(await executionService.ListAgentExecutionSummariesAsync(fixture.CompanyId,
            [batch.Summary.Id], default));
        Assert.Equal(PaymentExecutionStatuses.ProviderCompleted, summary.Status);
        Assert.Null(summary.SettledUtc);

        var wrong = await executionService.ReviewAgentSettlementAsync(fixture.CompanyId, batch.Summary.Id, execution.Id,
            sameAmount.Id, default);
        Assert.Null(wrong.ReviewHash);
        Assert.Equal(PaymentAgentReasonCodes.ExactBankReferenceRequired, wrong.ReasonCode);

        var review = await executionService.ReviewAgentSettlementAsync(fixture.CompanyId, batch.Summary.Id, execution.Id,
            booked.Id, default);
        Assert.Null(review.ReasonCode);
        Assert.NotNull(review.ReviewHash);
        var rejected = await Assert.ThrowsAsync<PaymentExecutionException>(() => executionService.SettleAsync(
            new SettlePaymentBatchExecutionCommand(fixture.CompanyId, execution.Id, review.ExecutionVersion, booked.Id,
                booked.SourceVersion + 1, "stale-agent-settlement", fixture.CreatorId)
            {
                ExpectedBatchId = batch.Summary.Id, ExpectedAgentReviewHash = review.ReviewHash,
                OriginatingApprovalId = Guid.NewGuid()
            }, default));
        Assert.Equal(PaymentAgentReasonCodes.ReviewChanged, rejected.ReasonCode);
        Assert.Empty(await fixture.Db.PaymentBatchSettlements.AsNoTracking().ToListAsync());
        Assert.Empty(await fixture.Db.BankTransactionPaymentLinks.AsNoTracking().ToListAsync());

        var duplicate = Row("duplicate-provider-reference", "distinct-aggregator-row-id", 'e');
        var discovered = new BankDiscoveredAccount(Guid.NewGuid(), fixture.CompanyId, bankConnection.Id,
            "fixture-provider-account", "Fixture account", "•••• 123", bankAccount.Currency,
            BankAccountOwnershipStatuses.Verified, "Fixture ownership verified", now);
        var mapping = new BankAccountMapping(Guid.NewGuid(), fixture.CompanyId, discovered.Id, bankAccount.Id,
            1, fixture.CreatorId, "Fixture account mapping", now);
        var checkpoint = new BankFeedCheckpoint(Guid.NewGuid(), fixture.CompanyId, bankConnection.Id, discovered.Id,
            mapping.Id, mapping.Version, bankAccount.Id, bankConnection.ProviderKey, discovered.ProviderAccountId,
            "fixture-provider-account-access", now);
        var raw = new BankFeedRawSourceObject(Guid.NewGuid(), fixture.CompanyId, checkpoint.Id, Guid.NewGuid(),
            "fixture-duplicate-raw-row", "transaction", duplicate.RowContentHash!, "fixture-opaque-payload", "application/json",
            now.AddDays(1), now);
        var duplicateSource = new BankFeedSourceTransaction(Guid.NewGuid(), fixture.CompanyId, checkpoint.Id,
            "fixture-duplicate-source-identity", BankFeedSourceTransactionStatuses.Pending, null, now, now,
            duplicate.Amount, duplicate.Currency, duplicate.ReferenceText, duplicate.Counterparty, providerReference,
            duplicate.RowContentHash!, raw.Id, now);
        duplicateSource.PromoteToBooked(now, now, now, duplicate.Amount, duplicate.Currency, duplicate.ReferenceText,
            duplicate.Counterparty, providerReference, duplicate.RowContentHash!, raw.Id, duplicate.Id, now);
        fixture.Db.AddRange(duplicate, discovered, mapping, checkpoint, raw, duplicateSource);
        await fixture.Db.SaveChangesAsync();
        var ambiguous = await executionService.ReviewAgentSettlementAsync(fixture.CompanyId, batch.Summary.Id,
            execution.Id, booked.Id, default);
        Assert.Equal(PaymentAgentReasonCodes.ExactBankReferenceRequired, ambiguous.ReasonCode);
        Assert.Null(ambiguous.ReviewHash);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => executionService.ReviewAgentSettlementAsync(Guid.NewGuid(),
            batch.Summary.Id, execution.Id, booked.Id, default));

        fixture.Db.BankFeedSourceTransactions.Remove(duplicateSource);
        fixture.Db.AddRange(new User(fixture.CreatorId, "payment-reviewer@example.test", "Finance reviewer", "test", "payment-reviewer"),
            new CompanyMembership(Guid.NewGuid(), fixture.CompanyId, fixture.CreatorId, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        await fixture.Db.SaveChangesAsync();
        var approvalId = Guid.NewGuid();
        var matchCommand = new SettlePaymentBatchExecutionCommand(fixture.CompanyId, execution.Id, review.ExecutionVersion, booked.Id,
            booked.SourceVersion, FinancePaymentsAgentTools.OperationKey(approvalId, "settle"), fixture.CreatorId)
        {
            ExpectedBatchId = batch.Summary.Id, ExpectedAgentReviewHash = review.ReviewHash, OriginatingApprovalId = approvalId
        };
        var settled = await executionService.SettleAsync(matchCommand, default);
        Assert.Equal(PaymentExecutionStatuses.Settled, settled.Status);
        Assert.Equal(approvalId, settled.Settlement?.Id);
        Assert.Equal(booked.Id, settled.Settlement?.BankTransactionId);
        var link = Assert.Single(await fixture.Db.BankTransactionPaymentLinks.AsNoTracking().ToListAsync());
        Assert.Equal(paid.Id, link.PaymentId);
        var replay = await executionService.SettleAsync(matchCommand, default);
        Assert.True(replay.IsIdempotentReplay);
        Assert.Equal(settled.Settlement?.Id, replay.Settlement?.Id);
        Assert.Single(await fixture.Db.PaymentBatchSettlements.AsNoTracking().ToListAsync());

        BankTransaction Row(string identity, string reference, char checksum) =>
            new(Guid.NewGuid(), fixture.CompanyId, bankAccount.Id, now, now, -instruction.Amount, instruction.Currency,
                "Supplier payment", "Fixture supplier", reference, statement.SourceKey, rowIdentity: identity,
                rowContentHash: new string(checksum, 64));
        BankStatementImportRow Source(BankTransaction transaction) =>
            new(Guid.NewGuid(), fixture.CompanyId, statement.Id, transaction.Id,
                transaction.RowIdentity!, transaction.RowContentHash!, now);
    }

    [Fact]
    public async Task Lifecycle_creates_immutable_instructions_enforces_dual_approval_and_has_no_bank_side_effect()
    {
        await using var fixture = await Fixture.CreateAsync();
        var eligible = await fixture.Service.ListEligibleObligationsAsync(
            new(fixture.CompanyId), CancellationToken.None);
        var candidate = Assert.Single(eligible);
        Assert.True(candidate.IsEligible);

        var created = await fixture.Service.CreateAsync(new(fixture.CompanyId, "September supplier run",
            fixture.PlannedDate, "create-1", fixture.CreatorId), CancellationToken.None);
        var replay = await fixture.Service.CreateAsync(new(fixture.CompanyId, "September supplier run",
            fixture.PlannedDate, "create-1", fixture.CreatorId), CancellationToken.None);
        Assert.True(replay.Summary.IsIdempotentReplay);
        Assert.Equal(created.Summary.Id, replay.Summary.Id);

        var idempotencyConflict = await Assert.ThrowsAsync<PaymentBatchException>(() =>
            fixture.Service.CreateAsync(new(fixture.CompanyId, "Changed payload", fixture.PlannedDate,
                "create-1", fixture.CreatorId), CancellationToken.None));
        Assert.Equal(PaymentBatchReasonCodes.IdempotencyConflict, idempotencyConflict.ReasonCode);

        var added = await fixture.Service.AddObligationAsync(new(fixture.CompanyId, created.Summary.Id,
            PaymentBatchObligationTypes.SupplierPaymentProposal, fixture.ProposalId,
            created.Summary.Version, "add-1", fixture.CreatorId), CancellationToken.None);
        Assert.Equal(1250m, Assert.Single(added.Summary.Totals).Amount);
        Assert.Equal(1, added.Summary.ObligationCount);
        Assert.Equal("•••• 567", Assert.Single(added.Obligations).MaskedDestination);

        var versionConflict = await Assert.ThrowsAsync<PaymentBatchException>(() =>
            fixture.Service.ValidateAsync(new(fixture.CompanyId, created.Summary.Id,
                created.Summary.Version, "validate-stale", fixture.CreatorId), CancellationToken.None));
        Assert.Equal(PaymentBatchReasonCodes.VersionConflict, versionConflict.ReasonCode);
        Assert.Equal(added.Summary.Version, versionConflict.CurrentVersion);

        var validated = await fixture.Service.ValidateAsync(new(fixture.CompanyId, created.Summary.Id,
            added.Summary.Version, "validate-1", fixture.CreatorId), CancellationToken.None);
        Assert.Equal(PaymentBatchStatuses.Validated, validated.Summary.Status);
        Assert.True(validated.Validation!.IsValid);
        Assert.NotNull(validated.ExportArtifactHash);
        var instruction = Assert.Single(validated.Instructions);
        Assert.Equal(PaymentInstructionStatuses.Draft, instruction.Status);
        Assert.Equal(1250m, instruction.Amount);

        var submitCommand = new SubmitPaymentBatchCommand(fixture.CompanyId, created.Summary.Id,
            validated.Summary.Version, "submit-1", fixture.CreatorId);
        var submitted = await fixture.Service.SubmitAsync(submitCommand, CancellationToken.None);
        Assert.Equal(PaymentBatchStatuses.AwaitingApproval, submitted.Summary.Status);
        var submitReplay = await fixture.Service.SubmitAsync(submitCommand, CancellationToken.None);
        Assert.True(submitReplay.Summary.IsIdempotentReplay);
        Assert.Equal(1, await fixture.Db.PaymentBatchApprovalBindings.IgnoreQueryFilters()
            .CountAsync(x => x.BatchId == created.Summary.Id));
        var submitConflict = await Assert.ThrowsAsync<PaymentBatchException>(() =>
            fixture.Service.SubmitAsync(submitCommand with { ExpectedVersion = submitted.Summary.Version },
                CancellationToken.None));
        Assert.Equal(PaymentBatchReasonCodes.IdempotencyConflict, submitConflict.ReasonCode);

        var creatorDecision = await Assert.ThrowsAsync<PaymentBatchException>(() =>
            fixture.Service.ApproveAsync(new(fixture.CompanyId, created.Summary.Id,
                submitted.Summary.Version, "creator cannot approve", "approve-creator",
                fixture.CreatorId), CancellationToken.None));
        Assert.Equal(PaymentBatchReasonCodes.SegregationOfDuties, creatorDecision.ReasonCode);

        var firstApproval = await fixture.Service.ApproveAsync(new(fixture.CompanyId, created.Summary.Id,
            submitted.Summary.Version, "first independent review", "approve-1",
            fixture.FirstApproverId), CancellationToken.None);
        Assert.Equal(PaymentBatchStatuses.AwaitingApproval, firstApproval.Summary.Status);

        var duplicateApprover = await Assert.ThrowsAsync<PaymentBatchException>(() =>
            fixture.Service.ApproveAsync(new(fixture.CompanyId, created.Summary.Id,
                firstApproval.Summary.Version, "same approver", "approve-1-again",
                fixture.FirstApproverId), CancellationToken.None));
        Assert.Equal(PaymentBatchReasonCodes.SegregationOfDuties, duplicateApprover.ReasonCode);

        var approved = await fixture.Service.ApproveAsync(new(fixture.CompanyId, created.Summary.Id,
            firstApproval.Summary.Version, "second independent review", "approve-2",
            fixture.SecondApproverId), CancellationToken.None);
        Assert.Equal(PaymentBatchStatuses.Approved, approved.Summary.Status);
        Assert.Equal(PaymentInstructionStatuses.Approved, Assert.Single(approved.Instructions).Status);
        Assert.Contains("nothing is sent to a bank", approved.InternalApprovalNotice, StringComparison.OrdinalIgnoreCase);

        var readiness = await fixture.Service.CheckSendReadinessAsync(
            new(fixture.CompanyId, created.Summary.Id), CancellationToken.None);
        Assert.True(readiness.IsReady);
        Assert.Equal(PaymentBatchReasonCodes.Ready, readiness.ReasonCode);

        fixture.Db.ChangeTracker.Clear();
        var proposal = await fixture.Db.SupplierInvoicePaymentProposals.IgnoreQueryFilters()
            .SingleAsync(x => x.Id == fixture.ProposalId);
        var bill = await fixture.Db.FinanceBills.IgnoreQueryFilters().SingleAsync(x => x.Id == fixture.BillId);
        Assert.Equal(SupplierInvoicePaymentProposalStatuses.ReadyForPayment, proposal.Status);
        Assert.Equal(0m, bill.PaidAmount);
        Assert.Empty(await fixture.Db.BankTransactions.IgnoreQueryFilters().ToListAsync());
        Assert.Contains(fixture.Audit.Events, x => x.Action == AuditEventActions.PaymentBatchApproved && x.Outcome == AuditEventOutcomes.Approved);
    }

    [Fact]
    public async Task Beneficiary_change_invalidates_pending_approval_and_generated_artifacts()
    {
        await using var fixture = await Fixture.CreateAsync();
        var submitted = await fixture.CreateSubmittedBatchAsync();

        await fixture.Service.RegisterBeneficiaryAsync(new(fixture.CompanyId, "supplier", fixture.SupplierId,
            "Nordic Supplies AB", PaymentRails.Bankgiro, "8765432", "•••• 432", "SEK",
            "beneficiary-check-2", new string('b', 64), fixture.CreatorId), CancellationToken.None);

        var readiness = await fixture.Service.CheckSendReadinessAsync(
            new(fixture.CompanyId, submitted.Summary.Id), CancellationToken.None);
        Assert.False(readiness.IsReady);
        Assert.Equal(PaymentBatchReasonCodes.ApprovalStale, readiness.ReasonCode);
        var invalidated = await fixture.Service.GetAsync(new(fixture.CompanyId, submitted.Summary.Id),
            CancellationToken.None);
        Assert.NotNull(invalidated);
        Assert.Equal(PaymentBatchStatuses.Draft, invalidated!.Summary.Status);
        Assert.Null(invalidated.ExportArtifactHash);
        Assert.Empty(invalidated.Instructions);
        Assert.Equal(PaymentBatchApprovalBindingStatuses.Stale, invalidated.Approval!.Status);
        Assert.Contains(fixture.Audit.Events, x => x.Action == AuditEventActions.PaymentBatchChanged && x.Outcome == AuditEventOutcomes.Blocked);
    }

    [Fact]
    public async Task Service_rejects_cross_company_reads_and_writes()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Accessor.SetCompanyId(Guid.NewGuid());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.ListAsync(
            new(fixture.CompanyId), CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.CreateAsync(
            new(fixture.CompanyId, "Forbidden", fixture.PlannedDate, "forbidden", fixture.CreatorId),
            CancellationToken.None));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly ServiceProvider _metrics = new ServiceCollection().AddMetrics().BuildServiceProvider();
        private Fixture(SqliteConnection connection, VirtualCompanyDbContext db, PaymentBatchService service,
            Context accessor, AuditStub audit, Guid companyId, Guid creatorId, Guid firstApproverId,
            Guid secondApproverId, Guid supplierId, Guid billId, Guid proposalId, DateOnly plannedDate)
        {
            _connection = connection; Db = db; Service = service; Accessor = accessor; Audit = audit;
            CompanyId = companyId; CreatorId = creatorId; FirstApproverId = firstApproverId;
            SecondApproverId = secondApproverId; SupplierId = supplierId; BillId = billId;
            ProposalId = proposalId; PlannedDate = plannedDate;
        }

        public VirtualCompanyDbContext Db { get; }
        public PaymentBatchService Service { get; }
        public Context Accessor { get; }
        public AuditStub Audit { get; }
        public Guid CompanyId { get; }
        public Guid CreatorId { get; }
        public Guid FirstApproverId { get; }
        public Guid SecondApproverId { get; }
        public Guid SupplierId { get; }
        public Guid BillId { get; }
        public Guid ProposalId { get; }
        public DateOnly PlannedDate { get; }

        public PaymentBatchExecutionService CreateExecutionReader() =>
            new(Db, null!, new ReadOnlyProviderFixture(), null!, new CompanyBankTransactionService(Db, Accessor),
                Audit, new PaymentExecutionTelemetry(_metrics.GetRequiredService<IMeterFactory>()), Accessor,
                new FixedTimeProvider(new DateTime(2026, 8, 28, 8, 0, 0, DateTimeKind.Utc)));

        public async Task<PaymentBatchDetailDto> CreateSubmittedBatchAsync()
        {
            var created = await Service.CreateAsync(new(CompanyId, "Supplier run", PlannedDate,
                $"create-{Guid.NewGuid():N}", CreatorId), CancellationToken.None);
            var added = await Service.AddObligationAsync(new(CompanyId, created.Summary.Id,
                PaymentBatchObligationTypes.SupplierPaymentProposal, ProposalId, created.Summary.Version,
                $"add-{Guid.NewGuid():N}", CreatorId), CancellationToken.None);
            var validated = await Service.ValidateAsync(new(CompanyId, created.Summary.Id,
                added.Summary.Version, $"validate-{Guid.NewGuid():N}", CreatorId), CancellationToken.None);
            return await Service.SubmitAsync(new(CompanyId, created.Summary.Id,
                validated.Summary.Version, $"submit-{Guid.NewGuid():N}", CreatorId), CancellationToken.None);
        }

        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
            await connection.OpenAsync();
            var companyId = Guid.NewGuid(); var creatorId = Guid.NewGuid();
            var firstApproverId = Guid.NewGuid(); var secondApproverId = Guid.NewGuid();
            var supplierId = Guid.NewGuid(); var billId = Guid.NewGuid(); var proposalId = Guid.NewGuid();
            var accountId = Guid.NewGuid(); var now = new DateTime(2026, 8, 28, 8, 0, 0, DateTimeKind.Utc);
            var accessor = new Context(companyId, creatorId);
            var db = new VirtualCompanyDbContext(new DbContextOptionsBuilder<VirtualCompanyDbContext>()
                .UseSqlite(connection).Options, accessor);
            await db.Database.EnsureCreatedAsync();

            var supplier = new FinanceCounterparty(supplierId, companyId, "Nordic Supplies AB",
                "supplier", createdUtc: now, updatedUtc: now);
            var account = new FinanceAccount(accountId, companyId, "1930", "Operating account",
                FinanceAccountClassValues.Asset, "SEK", 5000m, now, accountClass: FinanceAccountClassValues.Asset,
                normalBalance: FinanceNormalBalanceValues.Debit, effectiveFrom: new DateOnly(2026, 1, 1),
                isPostingEnabled: true);
            var bill = new FinanceBill(billId, companyId, supplierId, "SUP-2026-1042", now,
                new DateTime(2026, 9, 4, 0, 0, 0, DateTimeKind.Utc), 1250m, "SEK", "approved",
                createdUtc: now, updatedUtc: now);
            var proposal = new SupplierInvoicePaymentProposal(proposalId, companyId, billId, supplierId,
                supplier.Name, 1250m, "SEK", bill.DueUtc, "OCR-1042", creatorId, now);
            proposal.MarkReadyForPayment(creatorId, now, "Supplier invoice was independently approved.");
            db.AddRange(new Company(companyId, "Payment batch test company"), supplier, account,
                new CompanyBankAccount(Guid.NewGuid(), companyId, accountId, "Operating account", "Test Bank",
                    "•••• 1930", "SEK", isPrimary: true, createdUtc: now, updatedUtc: now),
                new FinanceBalance(Guid.NewGuid(), companyId, accountId, now, 5000m, "SEK"), bill, proposal);
            await db.SaveChangesAsync();

            var audit = new AuditStub(); var options = new PaymentBatchPolicyOptions { DualApprovalThreshold = 1000m };
            var clock = new FixedTimeProvider(now);
            var service = new PaymentBatchService(db,
                new PaymentBatchEligibilityPolicy(Options.Create(options)), audit, accessor,
                Options.Create(options), new PaymentBatchTelemetry(), clock);
            await service.RegisterBeneficiaryAsync(new(companyId, "supplier", supplierId,
                supplier.Name, PaymentRails.Bankgiro, "1234567", "•••• 567", "SEK",
                "beneficiary-check-1", new string('a', 64), creatorId), CancellationToken.None);
            return new(connection, db, service, accessor, audit, companyId, creatorId,
                firstApproverId, secondApproverId, supplierId, billId, proposalId,
                new DateOnly(2026, 8, 31));
        }

        public async ValueTask DisposeAsync()
        {
            await _metrics.DisposeAsync();
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class ReadOnlyProviderFixture : IPaymentInitiationProviderRegistry
    {
        public IReadOnlyList<PaymentInitiationProviderDescriptor> GetProviders() => [];
        public IPaymentInitiationProvider GetRequired(string providerKey) => throw new InvalidOperationException("No bank writes in this fixture.");
    }

    internal sealed class AuditStub : IAuditEventWriter
    {
        public List<AuditEventWriteRequest> Events { get; } = [];
        public Task WriteAsync(AuditEventWriteRequest auditEvent, CancellationToken cancellationToken)
        { Events.Add(auditEvent); return Task.CompletedTask; }
    }

    internal sealed class Context(Guid companyId, Guid userId) : ICompanyContextAccessor
    {
        public Guid? CompanyId { get; private set; } = companyId;
        public Guid? UserId { get; } = userId;
        public bool IsResolved => CompanyId.HasValue;
        public ResolvedCompanyMembershipContext? Membership => null;
        public void SetCompanyId(Guid? value) => CompanyId = value;
        public void SetCompanyContext(ResolvedCompanyMembershipContext? value) => CompanyId = value?.CompanyId;
    }

    private sealed class FixedTimeProvider(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }
}
