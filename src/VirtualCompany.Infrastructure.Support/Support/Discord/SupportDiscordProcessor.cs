using System.Data;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportDiscordProcessor(VirtualCompanyDbContext db, IDiscordSupportApi api, ICompanyExecutionScopeFactory scopes,
    ISupportTriageService triage, ISupportAgentOrchestrationService agents, ISupportDiscordReplySender replies,
    IOptionsMonitor<SupportDiscordOptions> options, TimeProvider clock, IAuditEventWriter audit, ILogger<SupportDiscordProcessor> logger,
    ICompanyContextAccessor companyContext, SupportDiscordTicketHandoff handoff) : ISupportDiscordProcessor
{
    public async Task ProcessAsync(CancellationToken ct)
    {
        if (!options.CurrentValue.Configured) return;
        var companies = await db.SupportDiscordConnections.IgnoreQueryFilters().AsNoTracking().Where(x => x.Enabled && x.FailureSummary == null)
            .OrderBy(x => x.LastSyncUtc).Select(x => x.CompanyId).Take(50).ToListAsync(ct);
        foreach (var company in companies)
        {
            db.ChangeTracker.Clear(); using var companyScope = scopes.BeginScope(company);
            try
            {
                await using (var gate = await SupportDiscordCompanyLock.AcquireAsync(db, company, ct))
                {
                    var connection = await db.SupportDiscordConnections.SingleAsync(x => x.CompanyId == company, ct);
                    await SupportDiscordConnectionService.RequireActiveAsync(db, connection, ct);
                    if (!connection.CommandRegistered) { await api.RegisterCommandAsync(connection.GuildId, ct); connection.Registered(Now); await db.SaveChangesAsync(ct); }
                    var tickets = await db.SupportDiscordTickets.Where(x => x.CompanyId == company && x.ConnectionId == connection.Id).OrderBy(x => x.LastPolledUtc).ThenBy(x => x.CreatedUtc).Take(20).ToListAsync(ct);
                    foreach (var ticket in tickets)
                    {
                        await ProvisionAsync(connection, ticket, ct);
                        if (ticket.ChannelId is null) { ticket.Polled(Now); await db.SaveChangesAsync(ct); continue; }
                        await api.ValidateTicketAsync(connection.GuildId, ticket.ChannelId, ticket.StaffRoleId, ticket.RequesterId, ct);
                        await handoff.ProcessAsync(connection, ticket, ct);
                        var supportCase = await db.SupportCases.SingleAsync(x => x.CompanyId == company && x.Id == ticket.SupportCaseId, ct);
                        if (supportCase.Status != ticket.SyncedCaseStatus)
                        {
                            await api.SetTicketStatusAsync(ticket.ChannelId, TicketName(supportCase), ct);
                            ticket.StatusSynced(supportCase.Status); await db.SaveChangesAsync(ct);
                        }
                        var messages = await api.ReadMessagesAsync(ticket.ChannelId, ticket.LastMessageId ?? ticket.InteractionId, ct);
                        foreach (var message in messages)
                        {
                            await StageMessageAsync(connection, ticket, message, "create", ct, true);
                            if (message.Revision is { } revision && DateTime.TryParse(revision, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var edited))
                                await StageMessageAsync(connection, ticket, message with { OccurredUtc = DateTime.SpecifyKind(edited, DateTimeKind.Utc) }, "edit", ct);
                        }
                        ticket.Polled(Now); await db.SaveChangesAsync(ct);
                    }
                    var eventIds = await db.SupportDiscordInboxEvents.Where(x => x.CompanyId == company && !x.Processed)
                        .OrderBy(x => x.OccurredUtc).ThenBy(x => x.Id).Select(x => x.Id).Take(100).ToListAsync(ct);
                    foreach (var eventId in eventIds)
                        await db.Database.CreateExecutionStrategy().ExecuteAsync(token => ApplyMessageAsync(company, eventId, token), ct);

                    // Processing a durable inbox event can reset the context on retry.
                    connection = await db.SupportDiscordConnections.SingleAsync(x => x.CompanyId == company, ct);
                    connection.Synced(Now); await db.SaveChangesAsync(ct);
                }
                // AI work runs outside the provider/configuration lock. Its native
                // execution key and the persisted flags recover a lost checkpoint.
                try { await PrepareRepliesAsync(company, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    logger.LogWarning("Discord support drafting will resume from its native execution record for company {CompanyId}; category {Category}.", company, ex.GetType().Name);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                db.ChangeTracker.Clear();
                var connection = await db.SupportDiscordConnections.SingleAsync(x => x.CompanyId == company, ct);
                connection.Failed(ex is SupportDiscordException or UnauthorizedAccessException ? ex.Message : "Support synchronisation stopped. Refresh the connection and review the current cases before continuing.");
                await db.SaveChangesAsync(ct);
                logger.LogWarning("Discord support synchronisation stopped for company {CompanyId}; category {Category}.", company, ex is SupportDiscordException fault ? fault.Code : ex.GetType().Name);
            }
        }
    }
    private async Task ProvisionAsync(SupportDiscordConnection connection, SupportDiscordTicket ticket, CancellationToken ct)
    {
        if (ticket.ProvisionState is "ready" or "blocked") return;
        var marker = "vc-support:" + ticket.CompanyId.ToString("N") + ":" + ticket.Id.ToString("N");
        var found = await api.FindTicketAsync(connection.GuildId, marker, ct);
        if (found is null && ticket.ProvisionState != "pending")
        {
            ticket.Failed("Discord conversation creation is uncertain. Reconcile the original ticket; no second channel will be created automatically.", true);
            await db.SaveChangesAsync(ct); return;
        }
        if (found is null)
        {
            var supportCase = await db.SupportCases.SingleAsync(x => x.CompanyId == ticket.CompanyId && x.Id == ticket.SupportCaseId, ct);
            ticket.Attempt(Now); await db.SaveChangesAsync(ct);
            try { found = await api.CreateTicketAsync(connection.GuildId, connection.SupportChannelId!, ticket.StaffRoleId, ticket.RequesterId, TicketName(supportCase), marker, ct); }
            catch (SupportDiscordException ex) { ticket.Failed(ex.Message, ex.Ambiguous); await db.SaveChangesAsync(ct); return; }
        }
        await api.ValidateTicketAsync(connection.GuildId, found, ticket.StaffRoleId, ticket.RequesterId, ct);
        ticket.Ready(found);
        var linked = await db.SupportCases.SingleAsync(x => x.CompanyId == ticket.CompanyId && x.Id == ticket.SupportCaseId, ct);
        linked.LinkProviderMessage("discord:" + connection.GuildId + ":" + found, linked.ProviderMessageId);
        await audit.WriteAsync(new(ticket.CompanyId, AuditActorTypes.System, null, "support.discord.ticket_ready", "support_case", ticket.SupportCaseId.ToString("D"), AuditEventOutcomes.Succeeded, "Private Discord support conversation linked to the existing case.", ["support", "discord"]), ct);
        await db.SaveChangesAsync(ct);
    }
    public async Task ReceiveGatewayAsync(string eventName, JsonObject payload, CancellationToken ct)
    {
        if (eventName == "MESSAGE_DELETE_BULK")
        {
            foreach (var deletedId in payload["ids"] as JsonArray ?? [])
                await ReceiveGatewayAsync("MESSAGE_DELETE", new JsonObject { ["guild_id"] = payload["guild_id"]?.DeepClone(), ["channel_id"] = payload["channel_id"]?.DeepClone(), ["id"] = deletedId?.DeepClone() }, ct);
            return;
        }
        if (!options.CurrentValue.Configured || eventName is not ("MESSAGE_CREATE" or "MESSAGE_UPDATE" or "MESSAGE_DELETE")) return;
        var guild = payload["guild_id"]?.GetValue<string>(); var channel = payload["channel_id"]?.GetValue<string>();
        if (!DiscordSupportIds.Valid(guild) || !DiscordSupportIds.Valid(channel)) return;
        var connection = await db.SupportDiscordConnections.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.GuildId == guild && x.Enabled, ct);
        if (connection is null) return;
        using var companyScope = scopes.BeginScope(connection.CompanyId);
        await using var gate = await SupportDiscordCompanyLock.AcquireAsync(db, connection.CompanyId, ct);
        await SupportDiscordConnectionService.RequireActiveAsync(db, connection, ct);
        var ticket = await db.SupportDiscordTickets.SingleOrDefaultAsync(x => x.CompanyId == connection.CompanyId && x.ConnectionId == connection.Id && x.ChannelId == channel, ct);
        if (ticket is null) return;
        if (eventName == "MESSAGE_CREATE") { await StageMessageAsync(connection, ticket, DiscordSupportApi.ParseMessage(payload), "create", ct); return; }
        var id = DiscordSupportIds.Require(payload["id"]?.GetValue<string>());
        var existing = await db.SupportMessages.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == connection.CompanyId && x.SupportCaseId == ticket.SupportCaseId && x.ProviderMessageId == "discord:message:" + id, ct);
        if (eventName == "MESSAGE_UPDATE" && payload["content"] is null) return;
        var staged = existing is null ? await db.SupportDiscordInboxEvents.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == connection.CompanyId && x.TicketId == ticket.Id && x.MessageId == id && x.Kind == "create", ct) : null;
        if (existing is null && staged is null) return;
        var user = existing is null ? staged!.SenderId : existing.Sender.StartsWith("discord:") ? existing.Sender[8..] : "";
        if (!DiscordSupportIds.Valid(user)) return;
        var revision = payload["edited_timestamp"]?.GetValue<string>() ?? "deleted";
        var at = DateTime.TryParse(revision, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var updated) ? DateTime.SpecifyKind(updated, DateTimeKind.Utc) : Now;
        if (staged is not null && at <= staged.OccurredUtc) at = staged.OccurredUtc.AddTicks(1);
        var message = new DiscordConversationMessage(id, user, eventName == "MESSAGE_DELETE" ? "[Message deleted on Discord]" : payload["content"]!.GetValue<string>(), null, false, [], at, revision);
        await StageMessageAsync(connection, ticket, message, eventName == "MESSAGE_DELETE" ? "delete" : "edit", ct);
    }
    private async Task StageMessageAsync(SupportDiscordConnection connection, SupportDiscordTicket ticket, DiscordConversationMessage message, string kind, CancellationToken ct, bool advanceCursor = false)
    {
        if (message.Bot) { if (advanceCursor) { ticket.Seen(message.Id); await db.SaveChangesAsync(ct); } return; }
        var staff = message.UserId != ticket.RequesterId && ticket.StaffRoleId is { } role &&
            (message.Roles.Contains(role) || (await api.ReadMemberRolesAsync(connection.GuildId, message.UserId, ct)).Contains(role));
        if (message.UserId != ticket.RequesterId && !staff)
        { if (advanceCursor) { ticket.Seen(message.Id); await db.SaveChangesAsync(ct); } return; }
        var key = message.Id + ":" + kind + ":" + DiscordSupportIds.Hash(kind == "create" ? "original" : message.Revision ?? "original")[..24];
        if (await db.SupportDiscordInboxEvents.AnyAsync(x => x.CompanyId == ticket.CompanyId && x.EventKey == key, ct))
        { if (advanceCursor) { ticket.Seen(message.Id); await db.SaveChangesAsync(ct); } return; }
        db.SupportDiscordInboxEvents.Add(new(ticket.CompanyId, ticket.Id, key, message.Id, message.UserId,
            string.IsNullOrWhiteSpace(message.Body) ? "[Discord message contains no readable text]" : message.Body[..Math.Min(8000, message.Body.Length)], kind, staff, message.OccurredUtc));
        if (advanceCursor) ticket.Seen(message.Id);
        await db.SaveChangesAsync(ct);
    }
    private async Task ApplyMessageAsync(Guid company, Guid eventId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var item = await db.SupportDiscordInboxEvents.SingleOrDefaultAsync(
            x => x.CompanyId == company && x.Id == eventId && !x.Processed, ct);
        if (item is null) return;

        var ticket = await db.SupportDiscordTickets.SingleAsync(x => x.CompanyId == company && x.Id == item.TicketId, ct);
        var connection = await db.SupportDiscordConnections.SingleAsync(x => x.CompanyId == company && x.Id == ticket.ConnectionId, ct);
        if (ticket.ChannelId is null) return;
        await api.ValidateTicketAsync(connection.GuildId, ticket.ChannelId, ticket.StaffRoleId, ticket.RequesterId, ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var supportCase = await db.SupportCases.Include(x => x.ReplyDrafts).SingleAsync(x => x.CompanyId == company && x.Id == ticket.SupportCaseId, ct);
        var existing = await db.SupportMessages.SingleOrDefaultAsync(x => x.CompanyId == company && x.SupportCaseId == ticket.SupportCaseId && x.ProviderMessageId == "discord:message:" + item.MessageId, ct);
        var changed = false;
        if (item.Kind == "create" && existing is null)
        {
            db.SupportMessages.Add(new(Guid.NewGuid(), company, supportCase.Id, item.IsStaff ? SupportMessageDirections.Outbound : SupportMessageDirections.Inbound,
                "discord", "discord:" + item.SenderId, "discord:" + ticket.ChannelId, item.Body, item.OccurredUtc,
                providerMessageId: "discord:message:" + item.MessageId, providerThreadId: "discord:" + connection.GuildId + ":" + ticket.ChannelId));
            changed = true;
        }
        else if (item.Kind != "create" && existing is not null) changed = existing.ApplyProviderUpdate(item.Body, item.OccurredUtc, item.Kind == "delete");
        if (changed)
        {
            if (item.IsStaff) supportCase.MarkFirstResponseSent(item.OccurredUtc);
            else
            {
                supportCase.MarkCustomerMessage(item.OccurredUtc);
                if (supportCase.Status is SupportCaseStatuses.Resolved or SupportCaseStatuses.Closed) supportCase.SetStatus(SupportCaseStatuses.Reopened);
                else if (supportCase.Status == SupportCaseStatuses.WaitingForCustomer) supportCase.SetStatus(SupportCaseStatuses.New);
                foreach (var draft in supportCase.ReplyDrafts.Where(x => !x.SentUtc.HasValue && x.Status is not (SupportReplyDraftStatuses.Superseded or SupportReplyDraftStatuses.Rejected))) draft.Reject();
            }
            db.SupportCaseEvents.Add(new(Guid.NewGuid(), company, supportCase.Id, SupportCaseEventTypes.MessageReceived,
                item.Kind == "create" ? "Discord conversation message received." : "Discord conversation message " + (item.Kind == "delete" ? "deleted; earlier drafts need review." : "edited; earlier drafts need review."), AuditActorTypes.System, null, Now));
            await audit.WriteAsync(new(company, AuditActorTypes.System, null, "support.discord.message_" + item.Kind, "support_case", supportCase.Id.ToString("D"), AuditEventOutcomes.Succeeded, "Discord conversation synchronised; customer identity remains unverified.", ["support", "discord"]), ct);
        }
        item.Complete(); await db.SaveChangesAsync(ct);
        if (changed && !item.IsStaff) await triage.TriageAsync(company, Guid.Empty, supportCase.Id, ct);
        await tx.CommitAsync(ct);
    }
    private async Task PrepareRepliesAsync(Guid company, CancellationToken ct)
    {
        var tickets = await db.SupportDiscordTickets.Where(x => x.CompanyId == company && x.ProvisionState == "ready" && !x.InitialDraftRequested).Take(20).ToListAsync(ct);
        foreach (var ticket in tickets)
        {
            await using var runGate = await SupportDiscordCompanyLock.AcquireAsync(db, ticket.SupportCaseId, ct);
            await db.Entry(ticket).ReloadAsync(ct);
            if (ticket.InitialDraftRequested) continue;
            await SetOriginatingMembershipAsync(company, ct);
            await triage.TriageAsync(company, Guid.Empty, ticket.SupportCaseId, ct);
            var run = await agents.RunAsync(company, Guid.Empty, ticket.SupportCaseId, new RunSupportAgentRequest("discord-ticket:" + ticket.Id.ToString("N"), ForceReview: true), ct);
            if (run is not null) { ticket.DraftRequested(); await db.SaveChangesAsync(ct); }
        }
        var events = await db.SupportDiscordInboxEvents.Where(x => x.CompanyId == company && x.Processed && !x.AgentRequested && !x.IsStaff).OrderBy(x => x.OccurredUtc).Take(20).ToListAsync(ct);
        foreach (var item in events)
        {
            var ticket = await db.SupportDiscordTickets.SingleAsync(x => x.CompanyId == company && x.Id == item.TicketId, ct);
            await using var runGate = await SupportDiscordCompanyLock.AcquireAsync(db, ticket.SupportCaseId, ct);
            await db.Entry(item).ReloadAsync(ct);
            if (item.AgentRequested) continue;
            await SetOriginatingMembershipAsync(company, ct);
            var run = await agents.RunAsync(company, Guid.Empty, ticket.SupportCaseId, new RunSupportAgentRequest("discord-event:" + item.Id.ToString("N"), ForceReview: true), ct);
            if (run is not null) { item.DraftRequested(); await db.SaveChangesAsync(ct); }
        }
    }
    private async Task SetOriginatingMembershipAsync(Guid company, CancellationToken ct)
    {
        // The installation's real authorizer grants background drafting access.
        // Native knowledge retrieval rechecks this persisted membership; an
        // unauthenticated provider request never becomes a synthetic admin.
        var connection = await db.SupportDiscordConnections.SingleAsync(x => x.CompanyId == company, ct);
        await SupportDiscordConnectionService.RequireActiveAsync(db, connection, ct);
        var member = await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == company && x.UserId == connection.ConnectedByUserId && x.Status == CompanyMembershipStatus.Active)
            .Select(x => new ResolvedCompanyMembershipContext(x.Id, x.CompanyId, x.UserId!.Value, x.Company.Name, x.Role, x.Status,
                x.Company.Timezone, x.Company.Currency, x.Company.SizeBand, x.Company.IsTestCompany)).SingleAsync(ct);
        companyContext.SetCompanyContext(member);
    }
    public async Task<SupportDiscordTicketDto?> GetTicketAsync(Guid company, Guid supportCase, CancellationToken ct)
    {
        var ticket = await db.SupportDiscordTickets.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company && x.SupportCaseId == supportCase, ct);
        if (ticket is null) return null;
        var connection = await db.SupportDiscordConnections.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == company && x.Id == ticket.ConnectionId, ct);
        var delivery = await db.SupportDiscordDeliveries.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == company && x.TicketId == ticket.Id).OrderByDescending(x => x.CreatedUtc).FirstOrDefaultAsync(ct);
        return new(ticket.Id, supportCase, ticket.ProvisionState, ticket.ChannelId is null ? null : "https://discord.com/channels/" + connection.GuildId + "/" + ticket.ChannelId,
            ticket.FailureSummary, delivery?.State, delivery?.FailureSummary, ticket.ProvisionState == "blocked", ticket.ProvisionState is "attempting" or "reconciliation_required" || delivery?.State is "attempting" or "reconciliation_required");
    }
    public async Task<SupportDiscordTicketDto?> RecoverAsync(Guid company, Guid actor, Guid supportCase, CancellationToken ct)
    {
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == company && x.UserId == actor && x.Status == CompanyMembershipStatus.Active, ct)) throw new UnauthorizedAccessException();
        using var companyScope = scopes.BeginScope(company);
        await using (var gate = await SupportDiscordCompanyLock.AcquireAsync(db, company, ct))
        {
            var ticket = await db.SupportDiscordTickets.SingleOrDefaultAsync(x => x.CompanyId == company && x.SupportCaseId == supportCase, ct);
            if (ticket is null) return null;
            var connection = await db.SupportDiscordConnections.SingleAsync(x => x.CompanyId == company && x.Id == ticket.ConnectionId, ct);
            await SupportDiscordConnectionService.RequireActiveAsync(db, connection, ct);
            if (ticket.ProvisionState == "blocked") { await api.ValidateSettingsAsync(connection.GuildId, connection.SupportChannelId!, ticket.StaffRoleId, ct); ticket.Retry(); await db.SaveChangesAsync(ct); }
            await ProvisionAsync(connection, ticket, ct);
        }
        await replies.ReconcileAsync(company, supportCase, actor, ct);
        return await GetTicketAsync(company, supportCase, ct);
    }
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static string TicketName(SupportCase c) => (c.Status is SupportCaseStatuses.Resolved or SupportCaseStatuses.Closed ? "resolved-" : "ticket-") + new string(c.CaseNumber.ToLowerInvariant().Where(x => char.IsAsciiLetterOrDigit(x) || x == '-').ToArray());
}
