using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

internal sealed class SupportDiscordChannelIntake(VirtualCompanyDbContext db, IDiscordSupportApi api,
    ICompanyExecutionScopeFactory scopes, SupportDiscordQuestionClassifier classifier, SupportDiscordTicketIntake tickets,
    IAuditEventWriter audit, TimeProvider clock, ILogger<SupportDiscordChannelIntake> logger)
{
    private const int MessagesPerCompany = 10;

    public async Task ProcessAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var connections = await db.SupportDiscordConnections.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Enabled && x.FailureSummary == null && x.AutomaticIntakeCursor != null &&
                (x.AutomaticIntakeRetryUtc == null || x.AutomaticIntakeRetryUtc <= now))
            .OrderBy(x => x.LastSyncUtc).ThenBy(x => x.Id).Take(50).ToListAsync(ct);

        foreach (var connection in connections)
        {
            db.ChangeTracker.Clear();
            using var companyScope = scopes.BeginScope(connection.CompanyId);
            await ProcessChannelAsync(connection, ct);
        }
    }

    private async Task ProcessChannelAsync(SupportDiscordConnection connection, CancellationToken ct)
    {
        // Classifier calls are serialized per connection, outside the company lock used by
        // settings changes, slash commands, private ticket processing and approved replies.
        try
        {
            await using var intakeGate = await SupportDiscordCompanyLock.AcquireAsync(db, connection.Id, ct, 0);
            if (!await IsCurrentAsync(connection, ct)) return;
            await SupportDiscordConnectionService.RequireActiveAsync(db, connection, ct);
            var cursor = ulong.Parse(connection.AutomaticIntakeCursor!, CultureInfo.InvariantCulture);
            var messages = await api.ReadMessagesAsync(connection.SupportChannelId!, connection.AutomaticIntakeCursor, ct);
            foreach (var message in messages.Where(x => ulong.Parse(x.Id, CultureInfo.InvariantCulture) > cursor).Take(MessagesPerCompany))
            {
                if (!await IsCurrentAsync(connection, ct)) return;
                await SupportDiscordConnectionService.RequireActiveAsync(db, connection, ct);
                var decision = await ClassifyAsync(connection, message, ct);
                if (!await CommitAsync(connection, message, decision, ct)) return;
                connection.CheckpointAutomaticIntake(message.Id);
            }
            if (messages.Count == 0 && connection.AutomaticIntakeRetryUtc is not null)
                await UpdateRetryAsync(connection, null, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (SupportDiscordException ex) when (ex.Code == "discord_busy") { }
        catch (Exception ex)
        {
            await UpdateRetryAsync(connection, clock.GetUtcNow().UtcDateTime.AddMinutes(1), ct);
            logger.LogWarning("Automatic Discord intake will retry for company {CompanyId}; category {Category}.",
                connection.CompanyId, ex is SupportDiscordException fault ? fault.Code : ex.GetType().Name);
        }
    }

    private async Task<SupportDiscordQuestionDecision?> ClassifyAsync(SupportDiscordConnection connection,
        DiscordConversationMessage message, CancellationToken ct)
    {
        if (message.Bot || string.IsNullOrWhiteSpace(message.IntakeText)) return null;
        if (await tickets.CountRecentAsync(connection.CompanyId, message.UserId, ct) >= 5) return null;
        try
        {
            var roles = await api.ReadMemberRolesAsync(connection.GuildId, message.UserId, ct);
            if (connection.StaffRoleId is { } staffRole && roles.Contains(staffRole))
                return null;
        }
        catch (SupportDiscordException ex) when (ex.Code == "discord_member_missing") { return null; }

        return await classifier.ClassifyAsync(connection, message.Id, message.IntakeText, ct);
    }

    private async Task<bool> CommitAsync(SupportDiscordConnection connection, DiscordConversationMessage message,
        SupportDiscordQuestionDecision? decision, CancellationToken ct)
    {
        await using var gate = await SupportDiscordCompanyLock.AcquireAsync(db, connection.CompanyId, ct);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(
            token => CommitAttemptAsync(connection, message, decision, token), ct);
    }

    private async Task<bool> CommitAttemptAsync(SupportDiscordConnection connection, DiscordConversationMessage message,
        SupportDiscordQuestionDecision? decision, CancellationToken ct)
    {
        // A retry must reload the checkpoint and discard entities from a failed attempt.
        db.ChangeTracker.Clear();
        var current = await Current(connection).SingleOrDefaultAsync(ct);
        if (current is null) return false;
        await SupportDiscordConnectionService.RequireActiveAsync(db, current, ct);

        if (decision is not { OpenTicket: true } ||
            await db.SupportDiscordTickets.AnyAsync(x => x.CompanyId == current.CompanyId && x.InteractionId == message.Id, ct) ||
            await tickets.CountRecentAsync(current.CompanyId, message.UserId, ct) >= 5)
        {
            current.CheckpointAutomaticIntake(message.Id);
            await db.SaveChangesAsync(ct);
            return true;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var body = message.Body.Trim();
        var text = string.Join(' ', message.IntakeText!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var subject = Shorten(text, 200);
        var created = await tickets.CreateAsync(current, message.Id, message.UserId, subject, Shorten(body, 4000),
            message.OccurredUtc, current.SupportChannelId, ct);
        var language = await db.Companies.Where(x => x.Id == current.CompanyId).Select(x => x.Language).SingleAsync(ct);
        var rationale = language?.StartsWith("es", StringComparison.OrdinalIgnoreCase) == true
            ? "Se ha detectado una solicitud de asistencia en el canal de Discord configurado."
            : language?.StartsWith("fr", StringComparison.OrdinalIgnoreCase) == true
            ? "Une demande d’assistance a été identifiée dans le salon Discord configuré."
            : language?.StartsWith("sv", StringComparison.OrdinalIgnoreCase) == true
            ? "En supportförfrågan identifierades i den valda Discord-kanalen."
            : "A support request was identified in the configured Discord channel.";
        await audit.WriteAsync(new(current.CompanyId, AuditActorTypes.Agent, decision.AgentId, "support.discord.automatic_ticket",
            "support_case", created.Id.ToString("D"), AuditEventOutcomes.Succeeded, rationale,
            ["support", "discord"], Metadata: new Dictionary<string, string?>
            {
                ["reasoningRunId"] = decision.RunId.ToString("D"),
                ["confidence"] = decision.Confidence.ToString(CultureInfo.InvariantCulture),
                ["sourceMessageId"] = message.Id
            }), ct);
        current.CheckpointAutomaticIntake(message.Id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    private static string Shorten(string text, int limit) =>
        text.Length <= limit ? text : text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];

    private Task<bool> IsCurrentAsync(SupportDiscordConnection connection, CancellationToken ct) =>
        Current(connection).AsNoTracking().AnyAsync(ct);

    private IQueryable<SupportDiscordConnection> Current(SupportDiscordConnection connection) =>
        db.SupportDiscordConnections.Where(x => x.CompanyId == connection.CompanyId && x.Id == connection.Id &&
            x.Enabled && x.FailureSummary == null && x.Version == connection.Version &&
            x.AutomaticIntakeCursor == connection.AutomaticIntakeCursor);

    private async Task UpdateRetryAsync(SupportDiscordConnection connection, DateTime? retryUtc, CancellationToken ct)
    {
        await using var gate = await SupportDiscordCompanyLock.AcquireAsync(db, connection.CompanyId, ct);
        db.ChangeTracker.Clear();
        var current = await Current(connection).SingleOrDefaultAsync(ct);
        if (current is null) return;
        if (retryUtc is { } retry) current.RetryAutomaticIntakeAt(retry);
        else current.ResumeAutomaticIntake();
        await db.SaveChangesAsync(ct);
    }
}
