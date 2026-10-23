using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Mailbox;

public sealed class TestCompanyMailboxResetParticipant(VirtualCompanyDbContext db, TimeProvider clock) : ITestCompanyResetParticipant, ITestCompanyResetScopeContributor
{
    public string Key => "mailbox.reset-isolation";
    public IReadOnlyCollection<Type> CoveredEntityTypes => [typeof(MailboxConnection), typeof(MailboxFolderSyncCursor), typeof(TestCompanyMailboxResetBarrier)];
    public async Task<TestCompanyResetParticipantPreview> PreviewAsync(TestCompanyExecutionEnvelope e, CancellationToken ct)
    {
        var connections = await db.MailboxConnections.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId).OrderBy(x => x.Id).ToListAsync(ct);
        var cursors = await db.MailboxFolderSyncCursors.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId).OrderBy(x => x.Id).ToListAsync(ct);
        var blockers = new List<string>();
        foreach (var c in connections)
        {
            if (await db.TestCompanyMailboxResetBarriers.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && x.MailboxConnectionId == c.Id, ct)) continue;
            try { await TestCompanyReceivingMailboxIsolation.EnsureAsync(db, c, ct, checkResetBarrier: false); }
            catch (InvalidOperationException) { blockers.Add("mailbox_shared_physical_account:" + c.Id); }
        }
        // Received business records are outside the baseline-only scope. Retain all
        // provider state; never delete mail, reset UID validity, or rewind a cursor.
        if (await db.EmailIngestionRuns.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId, ct)) blockers.Add("mailbox_ingestion_history_requires_fresh_company");
        var fingerprint = TestCompanyPopulationTemplateV1.Hash(TestCompanyResetInventory.Snapshot(db, typeof(MailboxConnection), connections) +
            TestCompanyResetInventory.Snapshot(db, typeof(MailboxFolderSyncCursor), cursors));
        return new(Key, blockers.Count == 0, fingerprint, connections.Select(x => "permanently_quarantine_read_connection:" + x.Id).ToArray(),
            ["Mailbox connections, cursor/UID validity, credentials and all provider messages. A reset requires a new isolated physical receiving mailbox for future ingestion."], blockers);
    }
    public async Task QuiesceAsync(TestCompanyExecutionEnvelope e, Guid resetId, CancellationToken ct)
    {
        if (TestCompanyResetContext.Current != resetId || db.Database.CurrentTransaction is null ||
            !await db.TestCompanyProfiles.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && x.ActiveResetId == resetId && x.ExecutionGeneration == e.Generation && x.ExecutionLifecycle == "fenced", ct))
            throw new TestCompanyException("reset_mailbox_grant_required", "Mailbox reset requires the owning fenced transaction.");
        var p = await PreviewAsync(e, ct);
        if (!p.Supported) throw new TestCompanyException("reset_mailbox_blocked", string.Join(", ", p.Blockers));
        foreach (var c in await db.MailboxConnections.IgnoreQueryFilters().Where(x => x.CompanyId == e.CompanyId).ToListAsync(ct))
            if (!await db.TestCompanyMailboxResetBarriers.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && x.MailboxConnectionId == c.Id, ct))
                db.TestCompanyMailboxResetBarriers.Add(new(e.CompanyId, c.Id, resetId, e.Generation, clock.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync(ct);
    }
    public Task RestoreAsync(TestCompanyExecutionEnvelope e, Guid id, string stage, CancellationToken ct) => stage == "preserve_mailbox_cutoff"
        ? QuiesceAsync(e, id, ct) : throw new TestCompanyException("reset_stage_unsupported", "Use the mailbox preservation stage.");
    public Task RecoverAsync(TestCompanyExecutionEnvelope e, Guid id, string stage, CancellationToken ct) => RestoreAsync(e, id, stage, ct);
    internal static async Task EnsureReadAllowedAsync(VirtualCompanyDbContext db, Guid company, Guid connection, CancellationToken ct)
    {
        // The permanent connection barrier is authoritative even if an older or
        // externally altered database no longer contains its mailbox source row.
        if (await db.TestCompanyMailboxResetBarriers.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == company && x.MailboxConnectionId == connection, ct))
            throw new TestCompanyException("test_company_mailbox_retired_by_reset", "This mailbox was isolated by a reset. Use a new isolated physical receiving mailbox; old messages and cursor history are preserved.");
        var retired = await db.MailboxConnections.IgnoreQueryFilters().AsNoTracking().Where(x =>
            db.TestCompanyMailboxResetBarriers.IgnoreQueryFilters().Any(b => b.CompanyId == x.CompanyId && b.MailboxConnectionId == x.Id)).ToListAsync(ct);
        var candidate = retired.Count == 0 ? null : await db.MailboxConnections.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == connection, ct);
        if (candidate is not null && retired.Any(x => TestCompanyReceivingMailboxIsolation.SameMailbox(candidate, x)))
            throw new TestCompanyException("test_company_mailbox_retired_by_reset", "This mailbox was isolated by a reset. Use a new isolated physical receiving mailbox; old messages and cursor history are preserved.");
    }
}
