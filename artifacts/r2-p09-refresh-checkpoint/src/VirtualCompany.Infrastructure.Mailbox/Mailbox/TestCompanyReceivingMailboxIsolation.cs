using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
namespace VirtualCompany.Infrastructure.Mailbox;

internal static class TestCompanyReceivingMailboxIsolation
{
    public static async Task EnsureAsync(VirtualCompanyDbContext db,MailboxConnection connection,CancellationToken ct, bool checkResetBarrier = true)
    {
        if (checkResetBarrier) await TestCompanyMailboxResetParticipant.EnsureReadAllowedAsync(db, connection.CompanyId, connection.Id, ct);
        var currentIsTest=await db.Companies.IgnoreQueryFilters().AnyAsync(x=>x.Id==connection.CompanyId&&x.IsTestCompany,ct);
        var peers=await db.MailboxConnections.IgnoreQueryFilters().AsNoTracking().Where(x=>x.CompanyId!=connection.CompanyId&&x.Status==MailboxConnectionStatus.Active&&x.CapabilityFlags.HasFlag(MailboxCapability.ReadMessages)).ToListAsync(ct);
        var conflicts=peers.Where(x=>SameMailbox(connection,x)).ToArray();
        if(conflicts.Length==0)return;
        var companyIds=conflicts.Select(x=>x.CompanyId).ToArray();
        if(currentIsTest||await db.Companies.IgnoreQueryFilters().AnyAsync(x=>companyIds.Contains(x.Id)&&x.IsTestCompany,ct))
            throw new InvalidOperationException("This receiving mailbox is active in another company involving a test company. Use an isolated physical mailbox; aliases of the same IMAP account do not provide isolation. No messages were ingested by this scan.");
    }
    internal static bool SameMailbox(MailboxConnection a,MailboxConnection b) =>
        string.Equals(a.EmailAddress.Trim(),b.EmailAddress.Trim(),StringComparison.OrdinalIgnoreCase)||
        (a.ExternalAccountConnectionId.HasValue && a.ExternalAccountConnectionId == b.ExternalAccountConnectionId)||
        (a.Provider==b.Provider&&!string.IsNullOrWhiteSpace(a.MailboxExternalId)&&a.MailboxExternalId==b.MailboxExternalId)||
        (a.Provider==MailboxProvider.StandardEmail&&b.Provider==MailboxProvider.StandardEmail&&!string.IsNullOrWhiteSpace(a.AuthenticatedUsername)&&!string.IsNullOrWhiteSpace(a.ImapHost)&&
         string.Equals(a.AuthenticatedUsername.Trim(),b.AuthenticatedUsername?.Trim(),StringComparison.OrdinalIgnoreCase)&&string.Equals(a.ImapHost.Trim(),b.ImapHost?.Trim(),StringComparison.OrdinalIgnoreCase));
}
