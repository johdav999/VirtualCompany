using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Persistence.Migrations.Persistence.Migrations;

namespace VirtualCompany.Api.Tests;

public sealed class FinanceConversationRunPersistenceTests
{
    private static readonly DateTime Now = new(2026, 9, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Migration_adds_only_tenant_scoped_durable_run_tables_and_recovery_indexes()
    {
        var builder = new MigrationBuilder("Microsoft.EntityFrameworkCore.SqlServer");
        var migration = new AddDurableFinanceConversationRuns();
        migration.GetType().GetMethod("Up", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(migration, [builder]);

        var tables = builder.Operations.OfType<CreateTableOperation>().ToDictionary(x => x.Name);
        Assert.Equal(new[]
        {
            "finance_conversation_run_attempts", "finance_conversation_run_revisions",
            "finance_conversation_run_steps", "finance_conversation_runs"
        }, tables.Keys.OrderBy(x => x).ToArray());
        Assert.All(tables.Values, table => Assert.Contains(table.Columns,
            column => column.Name == "company_id" && !column.IsNullable));
        Assert.Contains(builder.Operations.OfType<CreateIndexOperation>(), index =>
            index.Table == "finance_conversation_runs" && index.IsUnique &&
            index.Columns.SequenceEqual(["company_id", "agent_id", "idempotency_key"]));
        Assert.Contains(builder.Operations.OfType<CreateIndexOperation>(), index =>
            index.Table == "finance_conversation_run_steps" && index.IsUnique &&
            index.Columns.SequenceEqual(["company_id", "business_idempotency_key"]));
        Assert.Contains(builder.Operations.OfType<CreateIndexOperation>(), index =>
            index.Table == "finance_conversation_runs" &&
            index.Columns.SequenceEqual(["status", "next_attempt_at", "lease_expires_at"]));
        Assert.DoesNotContain(builder.Operations, operation => operation is DropTableOperation or DropColumnOperation);
    }

    [Fact]
    public void Lifecycle_enforces_leases_bounded_attempts_cancellation_and_retention_redaction()
    {
        var companyId = Guid.NewGuid();
        var run = CreateRun(companyId);
        var step = CreateStep(companyId, run.Id, "read", FinanceConversationRunStepStatuses.Ready);
        run.Steps.Add(step);

        Assert.True(run.TryClaim("worker-a", Now, TimeSpan.FromMinutes(1)));
        Assert.False(run.TryClaim("worker-b", Now.AddSeconds(30), TimeSpan.FromMinutes(1)));
        Assert.True(run.TryClaim("worker-b", Now.AddMinutes(2), TimeSpan.FromMinutes(1)));
        run.ScheduleRetry("worker-b", Now.AddMinutes(2), Now.AddMinutes(3));
        Assert.Equal(1, run.AttemptCount);
        Assert.Equal(Now.AddMinutes(3), run.NextAttemptUtc);

        for (var attempt = 0; attempt < step.MaxAttempts; attempt++)
        {
            Assert.True(step.TryClaim("step-worker", Now.AddMinutes(4 + attempt), TimeSpan.FromSeconds(30)));
            step.ScheduleRetry("transient", "The bounded attempt can be retried safely.",
                Now.AddMinutes(5 + attempt), Now.AddMinutes(4 + attempt));
        }
        Assert.False(step.TryClaim("step-worker", Now.AddMinutes(20), TimeSpan.FromSeconds(30)));

        run.Cancel(Guid.NewGuid(), "Operator cancelled before another effect.", Now.AddMinutes(21));
        step.Cancel(Now.AddMinutes(21));
        Assert.Equal(FinanceConversationRunStatuses.Cancelled, run.Status);
        Assert.Equal(FinanceConversationRunStepStatuses.Cancelled, step.Status);
        Assert.Contains("not undone", run.SafeSummary, StringComparison.OrdinalIgnoreCase);

        var identity = step.Id;
        var businessKey = step.BusinessIdempotencyKey;
        var argumentHash = step.NormalizedArgumentsHash;
        step.Redact(Now.AddDays(91));
        run.MarkRedacted(Now.AddDays(91));
        Assert.Equal(identity, step.Id);
        Assert.Equal(businessKey, step.BusinessIdempotencyKey);
        Assert.Equal(argumentHash, step.NormalizedArgumentsHash);
        Assert.Equal("{}", step.NormalizedArgumentsJson);
        Assert.Equal("[]", step.EvidenceReferencesJson);
        Assert.NotNull(run.RedactedUtc);
    }

    [Fact]
    public void Approval_restart_and_failed_branch_remain_traceable_without_reinvocation_state()
    {
        var companyId = Guid.NewGuid();
        var run = CreateRun(companyId);
        var approvalId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approved = CreateStep(companyId, run.Id, "approved", FinanceConversationRunStepStatuses.Ready);
        var failed = CreateStep(companyId, run.Id, "failed", FinanceConversationRunStepStatuses.Ready, "[\"approved\"]");
        run.Steps.Add(approved);
        run.Steps.Add(failed);

        approved.AwaitApproval(executionId, approvalId, "{\"outcome\":\"approval_required\"}", Now);
        Assert.Equal(executionId, approved.ToolExecutionAttemptId);
        Assert.Equal(approvalId, approved.ApprovalRequestId);
        approved.Complete(executionId, "{\"journalId\":\"safe-reference\"}", "{\"outcome\":\"allowed\"}", Now.AddMinutes(1));
        failed.Fail("provider_rejected", "The provider rejected this independent branch.", Now.AddMinutes(2));
        run.SetState(FinanceConversationRunStatuses.PartiallyCompleted,
            "One durable branch completed and one failed with retained references.", Now.AddMinutes(2),
            "finance_run_partially_completed");

        Assert.Equal(executionId, approved.ToolExecutionAttemptId);
        Assert.Equal(FinanceConversationRunStatuses.PartiallyCompleted, run.Status);
        Assert.Equal("provider_rejected", failed.FailureCode);
        Assert.NotNull(failed.CompletedUtc);
    }

    [Fact]
    public async Task Sqlite_persistence_enforces_tenant_filters_uniqueness_concurrency_and_rollback()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlite(connection).Options;
        var companyA = Guid.NewGuid();
        var companyB = Guid.NewGuid();
        var runA = CreateRun(companyA);
        var runB = CreateRun(companyB);

        await using (var setup = new VirtualCompanyDbContext(options, new TestCompanyContextAccessor(null)))
        {
            await setup.Database.EnsureCreatedAsync();
            setup.Companies.AddRange(new Company(companyA, "Tenant A"), new Company(companyB, "Tenant B"));
            setup.FinanceConversationRuns.AddRange(runA, runB);
            await setup.SaveChangesAsync();
        }

        await using (var tenantA = new VirtualCompanyDbContext(options, new TestCompanyContextAccessor(companyA)))
        {
            var visible = await tenantA.FinanceConversationRuns.SingleAsync();
            Assert.Equal(runA.Id, visible.Id);
            Assert.NotNull(tenantA.Model.FindEntityType(typeof(FinanceConversationRun))!.GetQueryFilter());
            Assert.True(tenantA.Model.FindEntityType(typeof(FinanceConversationRun))!
                .FindProperty(nameof(FinanceConversationRun.Version))!.IsConcurrencyToken);
        }

        await using var first = new VirtualCompanyDbContext(options, new TestCompanyContextAccessor(companyA));
        await using var second = new VirtualCompanyDbContext(options, new TestCompanyContextAccessor(companyA));
        var firstCopy = await first.FinanceConversationRuns.SingleAsync(x => x.Id == runA.Id);
        var secondCopy = await second.FinanceConversationRuns.SingleAsync(x => x.Id == runA.Id);
        firstCopy.SetState(FinanceConversationRunStatuses.AwaitingApproval, "Waiting for approval.", Now.AddHours(1));
        await first.SaveChangesAsync();
        secondCopy.SetState(FinanceConversationRunStatuses.Failed, "A stale worker cannot overwrite the run.", Now.AddHours(1));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        await using var rollback = new VirtualCompanyDbContext(options, new TestCompanyContextAccessor(companyA));
        await using (var transaction = await rollback.Database.BeginTransactionAsync())
        {
            rollback.FinanceConversationRuns.Add(CreateRun(companyA));
            await rollback.SaveChangesAsync();
            await transaction.RollbackAsync();
        }
        rollback.ChangeTracker.Clear();
        Assert.Equal(1, await rollback.FinanceConversationRuns.CountAsync());
    }

    [Fact]
    public async Task Restart_recovers_the_persisted_tool_attempt_without_invoking_the_effect_again()
    {
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>()
            .UseInMemoryDatabase($"finance-run-restart-{Guid.NewGuid():N}").Options;
        await using var db = new VirtualCompanyDbContext(options, new TestCompanyContextAccessor(null));
        var companyId = Guid.NewGuid();
        var run = CreateRun(companyId);
        var step = CreateStep(companyId, run.Id, "read", FinanceConversationRunStepStatuses.Ready);
        run.Steps.Add(step);
        run.SetState(FinanceConversationRunStatuses.Ready, "Ready for durable continuation.", Now);
        var stableCorrelation = "fcr:" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(step.BusinessIdempotencyKey))).ToLowerInvariant();
        var prior = new ToolExecutionAttempt(Guid.NewGuid(), companyId, run.AgentId, step.ToolName,
            ToolActionType.Read, step.Scope, new Dictionary<string, JsonNode?>(), correlationId: stableCorrelation,
            startedAtUtc: Now, toolVersion: step.ToolVersion);
        prior.MarkExecuted(new Dictionary<string, JsonNode?> { ["outcome"] = "allowed" },
            new Dictionary<string, JsonNode?>
            {
                ["recordId"] = "retained-reference",
                ["data"] = new JsonObject { ["description"] = "Pending approval for the invoice", ["status"] = "queued" }
            }, Now.AddMinutes(1));
        db.FinanceConversationRuns.Add(run);
        db.ToolExecutionAttempts.Add(prior);
        await db.SaveChangesAsync();

        var executor = new NeverInvokeExecutor();
        var processor = new FinanceConversationRunProcessor(db, executor, new MatchingAuthorityResolver(),
            new EmptyToolRegistry(), new RecordingAuditWriter(), new FixedClock(Now.AddMinutes(2)),
            Options.Create(new FinanceConversationRunOptions { LeaseSeconds = 30 }),
            NullLogger<FinanceConversationRunProcessor>.Instance);

        var result = await processor.RunOnceAsync(1, CancellationToken.None);

        Assert.Equal(1, result.CompletedRuns);
        Assert.Equal(0, executor.CallCount);
        db.ChangeTracker.Clear();
        var stored = await db.FinanceConversationRuns.IgnoreQueryFilters().Include(x => x.Steps).SingleAsync();
        Assert.Equal(FinanceConversationRunStatuses.Completed, stored.Status);
        Assert.Equal(prior.Id, Assert.Single(stored.Steps).ToolExecutionAttemptId);
    }

    [Theory]
    [InlineData("completed", FinanceConversationRunStepStatuses.Completed)]
    [InlineData("blocked", FinanceConversationRunStepStatuses.Blocked)]
    [InlineData("failed", FinanceConversationRunStepStatuses.Failed)]
    public async Task Approved_report_follows_its_owning_report_to_a_terminal_outcome(string outcome, string expectedStep)
    {
        await using var db = CreateProcessorDatabase();
        var company = Guid.NewGuid();
        var run = CreateRun(company);
        const string key = "finance.profit_loss";
        var arguments = new Dictionary<string, JsonNode?> { ["reportKey"] = key, ["parameters"] = new JsonObject() };
        var step = CreateWorkflowStep(run, ReportAgentToolIds.Generate, arguments);
        var execution = new ToolExecutionAttempt(Guid.NewGuid(), company, run.AgentId, step.ToolName, ToolActionType.Execute,
            step.Scope, arguments, toolVersion: step.ToolVersion);
        var approval = new ApprovalRequest(Guid.NewGuid(), company, run.AgentId, execution.Id, run.InitiatingUserId,
            step.ToolName, ToolActionType.Execute, null, new Dictionary<string, JsonNode?> { ["bound"] = true });
        execution.MarkAwaitingApproval(approval.Id, new Dictionary<string, JsonNode?>());
        step.AwaitApproval(execution.Id, approval.Id, "{}", Now);
        run.SetState(FinanceConversationRunStatuses.AwaitingApproval, "Waiting for review.", Now);
        db.AddRange(run, execution, approval);
        await db.SaveChangesAsync();
        var executor = new NeverInvokeExecutor();
        var clock = new FixedClock(Now.AddMinutes(1));
        var processor = CreateProcessor(db, executor, clock);

        await processor.RunOnceAsync(1, default);
        Assert.Equal(FinanceConversationRunStepStatuses.AwaitingApproval, (await ReadRunAsync(db)).Steps.Single().Status);
        var reviewed = await db.ApprovalRequests.IgnoreQueryFilters().Include(item => item.Steps).SingleAsync();
        reviewed.ApproveCurrentStep(reviewed.CurrentActionableStep!.Id, Guid.NewGuid(), null);
        var queuedAttempt = await db.ToolExecutionAttempts.IgnoreQueryFilters().SingleAsync();
        queuedAttempt.MarkAwaitingApproval(approval.Id, new Dictionary<string, JsonNode?>(),
            new Dictionary<string, JsonNode?> { [ActionApprovalTargetHandler.FinanceWorkflowQueuedKey] = true });
        await db.SaveChangesAsync();
        clock.Now = clock.Now.AddMinutes(1);
        await processor.RunOnceAsync(1, default);
        Assert.Equal(FinanceConversationRunStepStatuses.Queued, (await ReadRunAsync(db)).Steps.Single().Status);

        var report = new ReportRun(Guid.NewGuid(), company, run.InitiatingUserId, key, "finance", "P&L",
            $"finance-agent-report:{execution.Id:N}", new string('a', 64), "[]", "manual", Now);
        (await db.ToolExecutionAttempts.IgnoreQueryFilters().SingleAsync()).MarkExecuted(new Dictionary<string, JsonNode?>(),
            new Dictionary<string, JsonNode?> { ["data"] = new JsonObject
            {
                ["report"] = new JsonObject { ["run"] = new JsonObject { ["id"] = report.Id, ["status"] = "queued" } }
            } });
        db.ReportRuns.Add(report);
        await db.SaveChangesAsync();
        clock.Now = clock.Now.AddMinutes(1);
        await processor.RunOnceAsync(1, default);
        var waiting = (await ReadRunAsync(db)).Steps.Single();
        Assert.Equal(FinanceConversationRunStepStatuses.Queued, waiting.Status);
        Assert.Equal("queued", JsonNode.Parse(waiting.ResultSummaryJson!)!["workflowOutcome"]!["status"]!.GetValue<string>());

        var retained = await db.ReportRuns.IgnoreQueryFilters().SingleAsync();
        var token = Guid.NewGuid();
        Assert.True(retained.TryClaim(clock.Now, token));
        if (outcome == "failed") retained.Fail(token, "report_source_unavailable", "Report source is unavailable.", false, clock.Now);
        else retained.Complete(token, "{}", new string('b', 64), outcome == "blocked", clock.Now);
        await db.SaveChangesAsync();
        clock.Now = clock.Now.AddMinutes(1);
        await processor.RunOnceAsync(1, default);
        var observed = (await ReadRunAsync(db)).Steps.Single();
        Assert.Equal(expectedStep, observed.Status);
        Assert.Equal(outcome, JsonNode.Parse(observed.ResultSummaryJson!)!["workflowOutcome"]!["status"]!.GetValue<string>());
        Assert.Equal($"/finance/reports?companyId={company:D}&runId={report.Id:D}",
            JsonNode.Parse(observed.ResultSummaryJson!)!["workflowOutcome"]!["path"]!.GetValue<string>());
        Assert.Equal(0, executor.CallCount);
    }

    [Fact]
    public async Task Pending_invoice_delivery_is_observed_without_resending_and_foreign_receipt_cannot_complete_it()
    {
        await using var db = CreateProcessorDatabase();
        var company = Guid.NewGuid();
        var run = CreateRun(company);
        var invoice = Guid.NewGuid();
        var artifact = Guid.NewGuid();
        var arguments = new Dictionary<string, JsonNode?>
        {
            ["invoiceId"] = invoice, ["artifactId"] = artifact, ["channel"] = "email"
        };
        var key = FinanceApprovalContinuationBinding.BuildCustomerInvoiceWorkflowKey(arguments);
        var delivery = new CustomerInvoiceEmailDelivery(Guid.NewGuid(), company, invoice, artifact, new string('a', 64),
            "fixture@example.test", new string('b', 64), "Invoice", "Test safe delivery receipt", key, run.InitiatingUserId, Now);
        var foreign = new CustomerInvoiceEmailDelivery(Guid.NewGuid(), Guid.NewGuid(), invoice, artifact, new string('a', 64),
            "fixture@example.test", new string('b', 64), "Invoice", "Other company's receipt", key, run.InitiatingUserId, Now);
        foreign.Accepted("provider-foreign", Now);
        var step = CreateWorkflowStep(run, CustomerInvoiceWorkflowAgentTools.RequestDelivery, arguments);
        var execution = new ToolExecutionAttempt(Guid.NewGuid(), company, run.AgentId, step.ToolName, ToolActionType.Execute,
            step.Scope, arguments, toolVersion: step.ToolVersion);
        void SetReceipt(ToolExecutionAttempt attempt, Guid deliveryId)
        {
            attempt.MarkExecuted(new Dictionary<string, JsonNode?>(), new Dictionary<string, JsonNode?>
            {
                ["data"] = new JsonObject { ["result"] = new JsonObject { ["delivery"] = new JsonObject { ["id"] = deliveryId } } }
            });
        }
        SetReceipt(execution, foreign.Id);
        step.MarkQueued(execution.Id, "{}", "{}", Now);
        run.SetState(FinanceConversationRunStatuses.Queued, "Waiting for delivery.", Now);
        db.AddRange(run, execution, delivery, foreign);
        await db.SaveChangesAsync();
        var executor = new NeverInvokeExecutor();
        var clock = new FixedClock(Now.AddMinutes(1));
        var processor = CreateProcessor(db, executor, clock);
        await processor.RunOnceAsync(1, default);
        var held = (await ReadRunAsync(db)).Steps.Single();
        Assert.Equal(FinanceConversationRunStepStatuses.Reconciling, held.Status);
        Assert.Null(JsonNode.Parse(held.ResultSummaryJson!)!["workflowOutcome"]);

        SetReceipt(await db.ToolExecutionAttempts.IgnoreQueryFilters().SingleAsync(), delivery.Id);
        await db.SaveChangesAsync();
        clock.Now = clock.Now.AddMinutes(1);
        await processor.RunOnceAsync(1, default);
        Assert.Equal(FinanceConversationRunStepStatuses.Queued, (await ReadRunAsync(db)).Steps.Single().Status);

        var owned = await db.CustomerInvoiceEmailDeliveries.IgnoreQueryFilters().SingleAsync(item => item.CompanyId == company);
        owned.Accepted("provider-confirmed", clock.Now);
        await db.SaveChangesAsync();
        clock.Now = clock.Now.AddMinutes(1);
        await processor.RunOnceAsync(1, default);
        var finished = (await ReadRunAsync(db)).Steps.Single();
        Assert.Equal(FinanceConversationRunStepStatuses.Completed, finished.Status);
        Assert.Equal("accepted", JsonNode.Parse(finished.ResultSummaryJson!)!["workflowOutcome"]!["status"]!.GetValue<string>());
        Assert.Equal(0, executor.CallCount);
    }

    [Fact]
    public async Task Recovered_execution_restores_its_approval_link_before_projecting_the_result()
    {
        await using var db = CreateProcessorDatabase();
        var company = Guid.NewGuid();
        var run = CreateRun(company);
        var arguments = new Dictionary<string, JsonNode?> { ["name"] = "Monthly review" };
        var step = CreateWorkflowStep(run, ReportAgentToolIds.CreateSchedule, arguments);
        run.SetState(FinanceConversationRunStatuses.Ready, "Recover before admitting another action.", Now);
        var correlation = "fcr:" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(step.BusinessIdempotencyKey))).ToLowerInvariant();
        var attempt = new ToolExecutionAttempt(Guid.NewGuid(), company, run.AgentId, step.ToolName, ToolActionType.Execute,
            step.Scope, arguments, correlationId: correlation, toolVersion: step.ToolVersion);
        var approvalId = Guid.NewGuid();
        attempt.MarkAwaitingApproval(approvalId, new Dictionary<string, JsonNode?>());
        attempt.MarkExecuted(new Dictionary<string, JsonNode?>(), new Dictionary<string, JsonNode?>
        {
            ["data"] = new JsonObject { ["report"] = new JsonObject { ["status"] = "active" } }
        });
        db.AddRange(run, attempt);
        await db.SaveChangesAsync();

        var executor = new NeverInvokeExecutor();
        var processor = CreateProcessor(db, executor, new FixedClock(Now.AddMinutes(1)));
        await processor.RunOnceAsync(1, default);
        var recovered = (await ReadRunAsync(db)).Steps.Single();
        Assert.Equal(FinanceConversationRunStepStatuses.Completed, recovered.Status);
        Assert.Equal(approvalId, recovered.ApprovalRequestId);
        Assert.Equal(attempt.Id, recovered.ToolExecutionAttemptId);
        Assert.Equal(0, executor.CallCount);
    }

    private static VirtualCompanyDbContext CreateProcessorDatabase() => new(
        new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options,
        new TestCompanyContextAccessor(null));

    private static FinanceConversationRunProcessor CreateProcessor(VirtualCompanyDbContext db, NeverInvokeExecutor executor, TimeProvider clock) =>
        new(db, executor, new MatchingAuthorityResolver(), new EmptyToolRegistry(), new RecordingAuditWriter(), clock,
            Options.Create(new FinanceConversationRunOptions { LeaseSeconds = 30 }), NullLogger<FinanceConversationRunProcessor>.Instance);

    private static Task<FinanceConversationRun> ReadRunAsync(VirtualCompanyDbContext db) =>
        db.FinanceConversationRuns.IgnoreQueryFilters().AsNoTracking().Include(item => item.Steps).SingleAsync();

    private static FinanceConversationRunStep CreateWorkflowStep(FinanceConversationRun run, string tool, Dictionary<string, JsonNode?> arguments)
    {
        var step = new FinanceConversationRunStep(Guid.NewGuid(), run.CompanyId, run.Id, "workflow", 1, "[]", tool, "1.0.0",
            "execute", "finance", System.Text.Json.JsonSerializer.Serialize(arguments), new string('a', 64), "Observe the Finance workflow.",
            "[]", $"workbench:{run.Id:N}", FinanceConversationRunStepStatuses.Ready, Now);
        run.Steps.Add(step);
        return step;
    }

    private static FinanceConversationRun CreateRun(Guid companyId) => new(
        Guid.NewGuid(), companyId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid().ToString("N"),
        new string('a', 64), $"run-{Guid.NewGuid():N}", "authority-v1", new string('b', 64),
        "planning-v1", new string('c', 64), Now, Now.AddDays(90));

    private static FinanceConversationRunStep CreateStep(Guid companyId, Guid runId, string key, string status,
        string dependencies = "[]") => new(Guid.NewGuid(), companyId, runId, key,
        key == "read" || key == "approved" ? 1 : 2, dependencies, "finance.test", "1.0.0", "read",
        "finance:test", "{\"accountId\":\"safe\",\"secret\":\"[redacted]\"}", new string('d', 64),
        "Read an authoritative Finance record.", "[{\"sourceId\":\"audit-ref\"}]",
        $"business:{companyId:N}:{runId:N}:{key}", status, Now);

    private sealed class TestCompanyContextAccessor(Guid? companyId) : ICompanyContextAccessor
    {
        public Guid? CompanyId { get; private set; } = companyId;
        public Guid? UserId => null;
        public bool IsResolved => CompanyId.HasValue;
        public ResolvedCompanyMembershipContext? Membership => null;
        public void SetCompanyId(Guid? value) => CompanyId = value;
        public void SetCompanyContext(ResolvedCompanyMembershipContext? companyContext) => CompanyId = companyContext?.CompanyId;
    }

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public DateTime Now { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private sealed class MatchingAuthorityResolver : IAgentEffectiveAuthorityResolver
    {
        public Task<AgentEffectiveAuthorityDto> ResolveAsync(Guid companyId, Guid agentId,
            CancellationToken cancellationToken) => Task.FromResult(new AgentEffectiveAuthorityDto(
            companyId, agentId, "Finance agent", "Finance", "active", true, "supervised", "authority-v1",
            new string('b', 64), [], [], [], Now));
    }

    private sealed class NeverInvokeExecutor : IFinanceDurableToolExecutionService
    {
        public int CallCount { get; private set; }
        public Task<ExecuteAgentToolResultDto> ExecuteDurableAsync(Guid companyId, Guid agentId,
            Guid persistedActorUserId, ExecuteAgentToolCommand command, CancellationToken cancellationToken)
        {
            CallCount++;
            throw new InvalidOperationException("A persisted attempt must be recovered instead of invoked again.");
        }
    }

    private sealed class EmptyToolRegistry : ICompanyToolRegistry
    {
        public bool TryGetTool(string toolName, out TrustedToolRegistration registration)
        { registration = null!; return false; }
        public IReadOnlyList<TrustedToolRegistration> ListTools() => [];
        public bool TryGetToolDefinition(string toolName, out ToolDefinitionManifest definition)
        { definition = null!; return false; }
        public IReadOnlyList<ToolDefinitionManifest> ListToolDefinitions() => [];
    }

    private sealed class RecordingAuditWriter : IAuditEventWriter
    {
        public List<AuditEventWriteRequest> Events { get; } = [];
        public Task WriteAsync(AuditEventWriteRequest auditEvent, CancellationToken cancellationToken)
        { Events.Add(auditEvent); return Task.CompletedTask; }
    }
}
