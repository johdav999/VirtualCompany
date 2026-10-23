using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed class TestCompanyResetEligibility(VirtualCompanyDbContext db, IEnumerable<ITestCompanyResetParticipant> participants)
{
    // Only configuration and durable history with no mutable business dependencies
    // may survive without a capability participant. Every other populated table blocks.
    private static readonly HashSet<string> Preserved = new(StringComparer.Ordinal)
    {
        "CompanyMembership", "CompanyInvitation", "CompanyResponsibilityAssignment", "CompanyCurrencyDefinition", "Agent",
        "AgentAccessGrant", "AgentRoleBrief", "AgentCapabilityGrant", "AgentFinanceSettings", "AgentExecutionControl",
        "TestCompanyProfile", "TestCompanyActionPolicy", "TestCompanyApprovedConnection", "TestCompanyApprovedRecipient",
        "TestCompanyRun", "TestCompanyRunStep", "TestCompanyRunRecord", "TestCompanyExecutionAttempt",
        "TestCompanyResetPreview", "TestCompanyResetOperation", "CompanyOutboxMessage", "AuditEvent", "ActivityEvent",
        "BackgroundExecution", "BackgroundExecutionAttempt", "ExecutionExceptionRecord",
        "ExternalAccountConnection", "TestCompanySchedule", "TestCompanyScheduleOccurrence",
        "SimulatedBankBinding", "SimulatedBankTransaction", "SimulatedBankPayment", "TestCompanyAccountingBinding"
    };
    private static readonly HashSet<string> VolatileHistory = new(StringComparer.Ordinal)
    { "AuditEvent", "ActivityEvent", "BackgroundExecution", "BackgroundExecutionAttempt", "ExecutionExceptionRecord", "TestCompanyResetPreview", "TestCompanyResetOperation" };
    public async Task<TestCompanyResetParticipantPreview> PreviewAsync(TestCompanyExecutionEnvelope e, CancellationToken ct)
    {
        var coverage = participants.OfType<ITestCompanyResetScopeContributor>().SelectMany(x => x.CoveredEntityTypes).ToHashSet();
        var snapshots = new List<string>(); var blockers = new List<string>(); var retained = new List<string>();
        var sqlTables = db.Database.IsSqlServer() ? await TestCompanyResetInventory.SqlTablesAsync(db, ct) : null;
        var actualTables = sqlTables?.Select(t => t.TableSchema + "." + t.TableName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (sqlTables is not null) snapshots.Add("sql-company-tables:" + string.Join('|', sqlTables.Where(t => t.CompanyColumn != null)
            .Select(t => t.TableSchema + "." + t.TableName + ":" + t.CompanyColumn).Order(StringComparer.Ordinal)));
        var modelTables = db.Model.GetEntityTypes().Where(t => t.GetTableName() != null)
            .Select(t => (t.GetSchema() ?? "dbo") + "." + t.GetTableName()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (sqlTables is not null)
            foreach (var table in sqlTables.Where(t => t.CompanyColumn != null && !modelTables.Contains(t.TableSchema + "." + t.TableName)))
                if (await TestCompanyResetInventory.HasUnmappedCompanyRowsAsync(db, table, e.CompanyId, ct) != 0)
                    blockers.Add("unmapped_sql_dependency:" + table.TableSchema + "." + table.TableName);
        var company = await db.Companies.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == e.CompanyId, ct);
        snapshots.Add(TestCompanyResetInventory.Snapshot(db, typeof(Company), [company]));
        foreach (var model in db.Model.GetEntityTypes().Where(x => !x.IsOwned() && typeof(ICompanyOwnedEntity).IsAssignableFrom(x.ClrType)).OrderBy(x => x.ClrType.Name))
        {
            var type = model.ClrType;
            if (coverage.Contains(type) || VolatileHistory.Contains(type.Name)) continue;
            // Some legacy model-only entities never had a migration-created table.
            // An absent table cannot hold dependencies. Managed participant tables
            // are still mandatory and are queried by their owner without this fallback.
            if (actualTables is not null && !actualTables.Contains((model.GetSchema() ?? "dbo") + "." + model.GetTableName()))
            { retained.Add("absent_legacy_dependency_table:" + type.Name); continue; }
            if (!Preserved.Contains(type.Name))
            {
                if (await TestCompanyResetInventory.HasRowsAsync(db, type, e.CompanyId, ct)) blockers.Add("unsupported_dependency:" + type.Name);
                continue;
            }
            var rows = await TestCompanyResetInventory.ReadAsync(db, type, e.CompanyId, ct);
            if (rows.Count == 0) continue;
            if (rows.Count > 10000) blockers.Add("reset_scope_limit:" + type.Name);
            if (!Preserved.Contains(type.Name)) blockers.Add("unsupported_dependency:" + type.Name);
            else retained.Add(type.Name + ":" + rows.Count);
            if (type != typeof(TestCompanyExecutionAttempt) && type != typeof(CompanyOutboxMessage))
                snapshots.Add(type.Name + ":" + TestCompanyResetInventory.Snapshot(db, type, rows));
        }
        if (await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && x.State != "completed", ct))
            blockers.Add("execution_drain_or_reconciliation_required");
        if (await db.TestCompanyRunSteps.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && x.Status == "ambiguous", ct))
            blockers.Add("legacy_submission_reconciliation_required");
        var jobs = await db.CompanyOutboxMessages.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId &&
            x.Status != CompanyOutboxMessageStatus.Dispatched && x.Status != CompanyOutboxMessageStatus.Failed).OrderBy(x => x.Id).ToListAsync(ct);
        if (jobs.Any(x => x.Status == CompanyOutboxMessageStatus.InProgress || x.ClaimToken != null)) blockers.Add("outbox_claim_must_drain");
        if (jobs.Any(x => x.Topic != CompanyOutboxTopics.TestCompanyPopulationRequested))
            blockers.Add("unsupported_pending_work");
        snapshots.Add(TestCompanyResetInventory.Snapshot(db, typeof(CompanyOutboxMessage), jobs));
        return new("operations.dependency-coverage", blockers.Count == 0, TestCompanyPopulationTemplateV1.Hash(string.Join('\n', snapshots)),
            jobs.Select(x => "invalidate_pending_outbox:" + x.Id).ToArray(), retained, blockers);
    }
}
