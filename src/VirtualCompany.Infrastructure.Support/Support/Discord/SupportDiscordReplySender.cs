using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportDiscordReplySender(VirtualCompanyDbContext db, IDiscordSupportApi api, ISupportReplySafetyPolicy safety,
    TimeProvider clock, IAuditEventWriter audit) : ISupportDiscordReplySender
{
    public async Task<SupportDiscordSendResult> SendAsync(SupportReplyDeliveryRequestedMessage message, string body, CancellationToken ct)
    {
        await using var gate = await SupportDiscordCompanyLock.AcquireAsync(db, message.CompanyId, ct);
        var ticket = await db.SupportDiscordTickets.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == message.CompanyId && x.SupportCaseId == message.SupportCaseId, ct)
            ?? throw Failure("This case is not linked to a Discord ticket.");
        var connection = await db.SupportDiscordConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == message.CompanyId && x.Id == ticket.ConnectionId, ct);
        await SupportDiscordConnectionService.RequireActiveAsync(db, connection, ct);
        if (ticket.ProvisionState != "ready" || ticket.ChannelId is null) throw Failure("The private Discord ticket is not ready. Review its connection state.");
        await api.ValidateTicketAsync(connection.GuildId, ticket.ChannelId, ticket.StaffRoleId, ticket.RequesterId, ct);
        var draft = await db.SupportReplyDrafts.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == message.CompanyId && x.Id == message.DraftId && x.SupportCaseId == message.SupportCaseId, ct);
        await db.Entry(draft).ReloadAsync(ct);
        var supportCase = await db.SupportCases.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == message.CompanyId && x.Id == ticket.SupportCaseId, ct);
        await db.Entry(supportCase).ReloadAsync(ct);
        var hash = BodyHash(ticket, draft.DraftBody);
        var delivery = await db.SupportDiscordDeliveries.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == message.CompanyId && x.DraftId == draft.Id, ct);
        if (delivery is not null && delivery.BodyHash != hash) throw Failure("The retained Discord reply does not match this draft. Review the original delivery; it will not be resent.");
        if (delivery?.State == "sent")
        {
            await FinishAsync(connection, ticket, delivery, draft, supportCase, delivery.AttemptedUtc ?? Now, ct);
            return new(delivery.ProviderMessageId!, ticket.ChannelId, "discord:" + ticket.RequesterId);
        }
        if (delivery?.State is "attempting" or "reconciliation_required")
        {
            var prior = await FindConfirmedAsync(ticket, delivery, draft, ct);
            if (prior is not null)
            {
                delivery.Confirm(prior.Id); await FinishAsync(connection, ticket, delivery, draft, supportCase, prior.OccurredUtc, ct);
                return new(prior.Id, ticket.ChannelId, "discord:" + ticket.RequesterId);
            }
            delivery.Fail("Discord posting is uncertain. Reconcile the existing delivery; no additional post is authorised.", true);
            await db.SaveChangesAsync(ct); throw new SupportDiscordException("discord_delivery_uncertain", delivery.FailureSummary!, ambiguous: true);
        }
        if (message.Autonomous || draft.Status != SupportReplyDraftStatuses.Approved || draft.ApprovedByUserId is not Guid approver)
            throw Failure("Discord replies require a current human-approved draft.");
        if (body != draft.DraftBody || string.IsNullOrWhiteSpace(body) || body.Length > 2000) throw Failure("Discord replies must contain 1–2,000 characters and match the approved draft.");
        if (await HasPendingCustomerAsync(ticket, ct))
            throw Failure("A newer customer message is waiting to be synchronised. Reload the conversation and review a new draft before posting.");
        if (!await MemberAsync(message.CompanyId, message.RequestedByUserId, ct) || !await MemberAsync(message.CompanyId, approver, ct))
            throw new UnauthorizedAccessException("The requesting user or reviewer no longer has company access.");
        var decision = await safety.EvaluateAsync(message.CompanyId, supportCase.Id, draft.DraftBody, draft.SourceReferencesJson, ct);
        if (decision.Decision != "allow") throw Failure("The Discord reply no longer passes its knowledge and safety review.");
        if (delivery is null)
        {
            var nonce = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(message.IdempotencyKey)))[..24];
            delivery = new(message.CompanyId, ticket.Id, draft.Id, nonce, hash, Now, message.RequestedByUserId, message.ResolveAfterSend, supportCase.StateRevision);
            db.SupportDiscordDeliveries.Add(delivery); await db.SaveChangesAsync(ct);
        }
        delivery.Attempt(Now); await db.SaveChangesAsync(ct);
        try
        {
            var id = await api.SendReplyAsync(ticket.ChannelId, draft.DraftBody, delivery.Nonce, ct);
            delivery.Confirm(id); await FinishAsync(connection, ticket, delivery, draft, supportCase, Now, ct);
            return new(id, ticket.ChannelId, "discord:" + ticket.RequesterId);
        }
        catch (SupportDiscordException ex)
        {
            delivery.Fail(ex.Message, ex.Ambiguous); await db.SaveChangesAsync(ct); throw;
        }
    }
    public async Task ReconcileAsync(Guid company, Guid supportCaseId, Guid actor, CancellationToken ct)
    {
        if (!await MemberAsync(company, actor, ct)) throw new UnauthorizedAccessException();
        await using var gate = await SupportDiscordCompanyLock.AcquireAsync(db, company, ct);
        var ticket = await db.SupportDiscordTickets.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == company && x.SupportCaseId == supportCaseId, ct);
        if (ticket?.ChannelId is null) return;
        var connection = await db.SupportDiscordConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Id == ticket.ConnectionId, ct);
        await SupportDiscordConnectionService.RequireActiveAsync(db, connection, ct);
        await api.ValidateTicketAsync(connection.GuildId, ticket.ChannelId, ticket.StaffRoleId, ticket.RequesterId, ct);
        var deliveries = await db.SupportDiscordDeliveries.IgnoreQueryFilters().Where(x => x.CompanyId == company && x.TicketId == ticket.Id &&
            (x.State == "attempting" || x.State == "reconciliation_required" || x.State == "sent")).ToListAsync(ct);
        foreach (var delivery in deliveries)
        {
            var draft = await db.SupportReplyDrafts.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Id == delivery.DraftId && x.SupportCaseId == supportCaseId, ct);
            if (draft.SentUtc.HasValue) continue;
            var supportCase = await db.SupportCases.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Id == supportCaseId, ct);
            if (delivery.State == "sent") await FinishAsync(connection, ticket, delivery, draft, supportCase, delivery.AttemptedUtc ?? Now, ct);
            else
            {
                var prior = await FindConfirmedAsync(ticket, delivery, draft, ct);
                if (prior is not null) { delivery.Confirm(prior.Id); await FinishAsync(connection, ticket, delivery, draft, supportCase, prior.OccurredUtc, ct); }
                else { delivery.Fail("No matching Discord post was found in the inspected history. The outcome remains uncertain; do not create another delivery.", true); await db.SaveChangesAsync(ct); }
            }
        }
    }
    private async Task<DiscordConversationMessage?> FindConfirmedAsync(SupportDiscordTicket ticket, SupportDiscordDelivery delivery, SupportReplyDraft draft, CancellationToken ct)
    {
        if (delivery.BodyHash != BodyHash(ticket, draft.DraftBody)) throw Failure("The original Discord reply content changed. A reviewer must reconcile the provider history.");
        var found = await api.FindReplyAsync(ticket.ChannelId!, delivery.Nonce, delivery.AttemptedUtc ?? delivery.CreatedUtc, ct);
        if (found is not null && found.Body != draft.DraftBody) throw Failure("The matching Discord post contains different text. Review it before recording delivery.");
        return found;
    }
    private async Task FinishAsync(SupportDiscordConnection connection, SupportDiscordTicket ticket, SupportDiscordDelivery delivery, SupportReplyDraft draft, SupportCase supportCase, DateTime posted, CancellationToken ct)
    {
        if (draft.SentUtc.HasValue) return;
        if (delivery.BodyHash != BodyHash(ticket, draft.DraftBody)) throw Failure("The retained Discord delivery content changed.");
        draft.MarkSent(posted);
        var providerId = "discord:message:" + delivery.ProviderMessageId;
        if (!await db.SupportMessages.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == ticket.CompanyId && x.SupportCaseId == ticket.SupportCaseId && x.ProviderMessageId == providerId, ct))
            db.SupportMessages.Add(new(Guid.NewGuid(), ticket.CompanyId, ticket.SupportCaseId, SupportMessageDirections.Outbound, "discord", "support", "discord:" + ticket.RequesterId,
                draft.DraftBody, posted, providerMessageId: providerId, providerThreadId: "discord:" + connection.GuildId + ":" + ticket.ChannelId, replyDraftId: draft.Id));
        supportCase.LinkProviderMessage("discord:" + connection.GuildId + ":" + ticket.ChannelId, providerId);
        supportCase.MarkFirstResponseSent(posted);
        // Reconciliation records an old post without resolving a newer customer reply.
        if (supportCase.StateRevision == delivery.CaseRevision && !await HasPendingCustomerAsync(ticket, ct) && (supportCase.LastCustomerMessageUtc is null || supportCase.LastCustomerMessageUtc <= (delivery.AttemptedUtc ?? posted)))
            supportCase.SetStatus(delivery.ResolveAfterSend ? SupportCaseStatuses.Resolved : SupportCaseStatuses.WaitingForCustomer);
        db.SupportCaseEvents.Add(new(Guid.NewGuid(), ticket.CompanyId, ticket.SupportCaseId, SupportCaseEventTypes.ReplySent,
            "Approved support reply posted to Discord. Customer reading is not confirmed.", AuditActorTypes.Human, delivery.RequestedByUserId, posted));
        await audit.WriteAsync(new(ticket.CompanyId, AuditActorTypes.Human, delivery.RequestedByUserId, "support.reply.sent", "support_case", ticket.SupportCaseId.ToString("D"),
            AuditEventOutcomes.Succeeded, "Approved support reply posted to its private Discord conversation.", ["support", "discord", "outbox"],
            Metadata: new Dictionary<string, string?> { ["provider"] = "discord", ["providerMessageId"] = delivery.ProviderMessageId, ["channelId"] = ticket.ChannelId }), ct);
        await db.SaveChangesAsync(ct);
    }
    private Task<bool> MemberAsync(Guid company, Guid actor, CancellationToken ct) => db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == company && x.UserId == actor && x.Status == CompanyMembershipStatus.Active, ct);
    private Task<bool> HasPendingCustomerAsync(SupportDiscordTicket ticket, CancellationToken ct) => db.SupportDiscordInboxEvents.IgnoreQueryFilters().AsNoTracking()
        .AnyAsync(x => x.CompanyId == ticket.CompanyId && x.TicketId == ticket.Id && !x.Processed && !x.IsStaff, ct);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static string BodyHash(SupportDiscordTicket ticket, string body) => DiscordSupportIds.Hash(ticket.Id.ToString("N") + "|" + ticket.ChannelId + "|" + body);
    private static SupportDiscordException Failure(string message) => new("discord_reply_blocked", message);
}
