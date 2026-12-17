using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Mailbox;

public sealed class SupportMailboxEvidenceReader(VirtualCompanyDbContext db, IMailboxProviderRegistry providers,
    IMailboxOAuthAccessTokenLeaseService tokens) : ISupportMailboxEvidenceReader
{
    public async Task<MailboxInboundMessage> MessageAsync(Guid company, Guid connection, string messageId, CancellationToken ct)
    {
        var (provider, token) = await OpenAsync(company, connection, ct);
        return await provider.GetMessageAsync(token, new(messageId), ct);
    }
    public async Task<MailboxAttachmentContent?> AttachmentAsync(Guid company, Guid connection, MailboxAttachmentFetchRequest request, CancellationToken ct)
    {
        var (provider, token) = await OpenAsync(company, connection, ct);
        return await provider.GetAttachmentContentAsync(token, request, ct);
    }
    private async Task<(IMailboxProviderClient, string)> OpenAsync(Guid company, Guid id, CancellationToken ct)
    {
        var connection = await db.MailboxConnections.SingleOrDefaultAsync(x => x.Id == id && x.CompanyId == company &&
            x.Status == MailboxConnectionStatus.Active && x.Purpose == MailboxPurpose.Support, ct)
            ?? throw new InvalidOperationException("The support mailbox is unavailable.");
        await TestCompanyReceivingMailboxIsolation.EnsureAsync(db, connection, ct);
        var provider = providers.Resolve(connection.Provider);
        var lease = await tokens.AcquireReadAsync(company, id, provider.ReadRequiredScopes, ct);
        return (provider, lease.AccessToken);
    }
}
