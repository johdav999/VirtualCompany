using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Mailbox;

public sealed class TestCompanySupplierMailboxGateway(VirtualCompanyDbContext db, IMailboxOAuthAccessTokenLeaseService leases,
    IMailboxTransportRegistry transports, ITestCompanyExternalActionGuard guard,
    IConnectedMailboxInboxScanOrchestrator scanner, IMailboxProviderRegistry providers) : ITestCompanySupplierMailboxGateway
{
    public async Task ValidateAsync(Guid companyId, Guid actorId, SendTestCompanySupplierBillsRequest p, CancellationToken ct)
    {
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.UserId == actorId &&
            x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct))
            throw new UnauthorizedAccessException("Active owner membership is required before supplier dispatch.");
        var sender = await ConnectionAsync(companyId, p.SenderConnectionId, ct);
        var receiver = await ConnectionAsync(companyId, p.ReceivingConnectionId, ct);
        if (p.SenderAddress is not null && !string.Equals(p.SenderAddress, sender.EmailAddress, StringComparison.OrdinalIgnoreCase) ||
            p.ReceivingAddress is not null && !string.Equals(p.ReceivingAddress, receiver.EmailAddress, StringComparison.OrdinalIgnoreCase))
            throw Invalid("A mailbox address changed after this run was requested. Preserve the run and restore its original binding.");
        if (sender.Id == receiver.Id || sender.Provider != MailboxProvider.StandardEmail || sender.Purpose == MailboxPurpose.Finance ||
            !sender.CapabilityFlags.HasFlag(MailboxCapability.SendMessages) || receiver.Purpose != MailboxPurpose.Finance ||
            !receiver.CapabilityFlags.HasFlag(MailboxCapability.ReadMessages) ||
            string.Equals(sender.EmailAddress, receiver.EmailAddress, StringComparison.OrdinalIgnoreCase))
            throw Invalid("Use a separate Standard Email supplier sender (Sales purpose) and a dedicated readable Finance receiving mailbox.");
        var address = receiver.EmailAddress.ToLower();
        await TestCompanyReceivingMailboxIsolation.EnsureAsync(db,receiver,ct);
        if (await db.MailboxConnections.IgnoreQueryFilters().AnyAsync(x => x.CompanyId != companyId &&
            x.Status == MailboxConnectionStatus.Active && x.EmailAddress.ToLower() == address, ct))
            throw Invalid("The receiving address is connected to another company. Connect an isolated receiving mailbox.");
        var context = await ContextAsync(companyId, sender.Id, ct);
        await TestCompanyMailboxProtection.EnsureTransportAllowedAsync(guard, context,
            Envelope(context.EmailAddress, receiver.EmailAddress, "<preflight@virtualcompany.invalid>", "preflight", []), false, ct);
    }
    public async Task<MailboxSubmissionResult> SubmitAsync(Guid companyId, Guid actorId, SendTestCompanySupplierBillsRequest p,
        string messageId, string invoiceNumber, byte[] pdf, CancellationToken ct)
    {
        await ValidateAsync(companyId, actorId, p, ct);
        var context = await ContextAsync(companyId, p.SenderConnectionId, ct);
        var receiver = await ConnectionAsync(companyId, p.ReceivingConnectionId, ct);
        if (!string.Equals(context.EmailAddress, p.SenderAddress, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(receiver.EmailAddress, p.ReceivingAddress, StringComparison.OrdinalIgnoreCase))
            throw Invalid("A mailbox binding changed before execution. Restore the retained run's sender and receiver before continuing.");
        var message = Envelope(p.SenderAddress!, p.ReceivingAddress!, messageId, invoiceNumber, pdf);
        // MailKit rechecks the actual policy and envelope immediately before SMTP execution.
        return await transports.Resolve(MailKitMailboxTransport.Key).SendAsync(context, message, ct);
    }
    public async Task<string?> FindSentAsync(Guid companyId, SendTestCompanySupplierBillsRequest p, string messageId, CancellationToken ct)
    {
        var context = await ContextAsync(companyId, p.SenderConnectionId, ct);
        return await transports.Resolve(MailKitMailboxTransport.Key).FindSentMessageAsync(context, messageId, ct);
    }
    public async Task ScanAsync(Guid companyId, Guid connectionId, CancellationToken ct)
    {
        var receiver = await ConnectionAsync(companyId, connectionId, ct);
        if (receiver.Purpose != MailboxPurpose.Finance || !receiver.CapabilityFlags.HasFlag(MailboxCapability.ReadMessages))
            throw Invalid("Reconnect the Finance receiving mailbox with incoming access.");
        await scanner.ExecuteConnectedMailboxScanAsync(new(companyId, receiver.UserId, receiver.Id, receiver.Provider, receiver.Purpose), ct);
    }
    private async Task<MailboxTransportContext> ContextAsync(Guid companyId, Guid id, CancellationToken ct) =>
        StandardMailboxSessionCodec.Decode((await leases.AcquireAsync(companyId, id, [], ct)).AccessToken);
    public async Task<bool> VerifyReceiptAsync(Guid companyId, Guid receivingConnectionId, string externalMessageId,
        string externalAttachmentId, string messageId, string contentHash, CancellationToken ct)
    {
        var receiver = await ConnectionAsync(companyId, receivingConnectionId, ct);
        var provider = providers.Resolve(receiver.Provider);
        var token = (await leases.AcquireReadAsync(companyId, receiver.Id, provider.ReadRequiredScopes, ct)).AccessToken;
        var message = await provider.GetMessageAsync(token, new(externalMessageId), ct);
        if (!string.Equals(message.InternetMessageId?.Trim('<', '>'), messageId.Trim('<', '>'), StringComparison.Ordinal)) return false;
        var attachment = await provider.GetAttachmentContentAsync(token, new(externalMessageId, externalAttachmentId), ct);
        return attachment is not null && string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(attachment.Content)),
            contentHash, StringComparison.OrdinalIgnoreCase);
    }
    private async Task<VirtualCompany.Domain.Entities.MailboxConnection> ConnectionAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.MailboxConnections.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id &&
            x.Status == MailboxConnectionStatus.Active, ct) ?? throw Invalid("This active mailbox does not belong to the selected company.");
    private static TestCompanyException Invalid(string message) => new("test_company_supplier_invalid", message);
    private static MailboxOutboundMessage Envelope(string from, string to, string id, string number, byte[] pdf) =>
        new(id, from, [to], [], [], $"Supplier invoice {number}", $"Please review the attached fictional supplier invoice {number}. Do not pay.",
            null, null, [], pdf.Length == 0 ? [] : [new(number + ".pdf", "application/pdf", pdf)]);
}
