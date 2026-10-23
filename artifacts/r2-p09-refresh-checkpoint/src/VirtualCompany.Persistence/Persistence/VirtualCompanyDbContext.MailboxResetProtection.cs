using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

public sealed partial class VirtualCompanyDbContext
{
    // Alias quarantine uses these retained physical identities. Changing or deleting
    // the source row would otherwise let another connection read the retired inbox.
    // Status, cursor, display name and credential erasure remain ordinary operations.
    private static readonly string[] RetiredMailboxIdentityProperties =
    [
        nameof(MailboxConnection.CompanyId), nameof(MailboxConnection.Provider),
        nameof(MailboxConnection.EmailAddress), nameof(MailboxConnection.MailboxExternalId),
        nameof(MailboxConnection.ExternalAccountConnectionId), nameof(MailboxConnection.ImapHost),
        nameof(MailboxConnection.AuthenticatedUsername)
    ];

    private async Task ProtectRetiredMailboxIdentitiesAsync(Guid companyId, CancellationToken ct)
    {
        var candidates = ChangeTracker.Entries<MailboxConnection>().Where(x => x.Entity.CompanyId == companyId &&
            (x.State == EntityState.Deleted || x.State == EntityState.Modified &&
                RetiredMailboxIdentityProperties.Any(name => x.Property(name).IsModified &&
                    !Equals(x.Property(name).OriginalValue, x.Property(name).CurrentValue)))).ToArray();
        if (candidates.Length == 0) return;
        var ids = candidates.Select(x => x.Entity.Id).ToArray();
        if (await TestCompanyMailboxResetBarriers.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId && ids.Contains(x.MailboxConnectionId), ct))
            throw new TestCompanyException("test_company_mailbox_identity_retired",
                "This mailbox identity is preserved by a test-company reset. Keep its retired connection and use a new isolated receiving mailbox; status changes and credential erasure remain available.");
    }
}
