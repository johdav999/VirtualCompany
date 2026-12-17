using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Chat;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Observability;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared;
using VirtualCompany.Shared.Contracts.Chat;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed class CompanySharedAgentChatService(
    VirtualCompanyDbContext db,
    ICompanyMembershipContextResolver memberships,
    ICompanyOutboxEnqueuer outbox,
    ICorrelationContextAccessor correlation,
    SharedAgentChatAnswerStream answers) : ISharedAgentChatService
{
    internal const string Channel = "shared_agent_chat";
    private const string PrivateToolChannel = "shared_agent_chat_private";
    internal const string SenderNameKey = "sender_name";
    internal const string RecipientKey = "recipient_agent_id";
    internal const string UnavailableReply = "reply_unavailable";
    internal const string InactiveAgent = "agent_inactive";
    internal const int MaximumBodyLength = 4000;
    private const int PageSize = 50;

    public async Task<SharedAgentChatPageDto> GetAsync(
        Guid companyId, DateTimeOffset? before, Guid? beforeId, CancellationToken cancellationToken)
    {
        var membership = await RequireMembershipAsync(companyId, cancellationToken);
        if (beforeId.HasValue && !before.HasValue)
            throw Invalid(nameof(beforeId), "A message date is required with the message ID.",
                "Ett meddelandedatum krävs tillsammans med meddelandets ID.");

        var agents = await LoadAgentsAsync(db, companyId, cancellationToken);
        var canViewFinance = FinanceAccess.CanView(membership.MembershipRole.ToStorageValue());
        var shared = ChannelMessages(db, companyId);
        if (!canViewFinance)
            shared = shared.Where(message => message.MessageType != SharedAgentChatCashPosition.ResultMessageType);
        var query = shared.Concat(PrivateToolMessages(db, companyId, membership.UserId));
        if (before is { } cursor)
        {
            var boundary = cursor.UtcDateTime;
            query = beforeId is { } id
                ? query.Where(message => message.CreatedUtc < boundary ||
                    (message.CreatedUtc == boundary && message.Id.CompareTo(id) < 0))
                : query.Where(message => message.CreatedUtc < boundary);
        }

        var rows = await query.OrderByDescending(message => message.CreatedUtc)
            .ThenByDescending(message => message.Id)
            .Take(PageSize + 1).ToListAsync(cancellationToken);
        var attemptIds = rows.Where(message => message.MessageType == SharedAgentChatTools.MessageType)
            .Select(ToolAttemptId).OfType<Guid>().Distinct().ToArray();
        var attempts = attemptIds.Length == 0 ? [] : await db.ToolExecutionAttempts.AsNoTracking()
            .Where(item => item.CompanyId == companyId && attemptIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var draftIds = attempts.Values.Where(SharedAgentChatMailboxReply.IsCompletedSend)
            .Select(attempt => AgentMailboxApprovalMaterial.ReadDraftId(attempt.RequestPayload))
            .OfType<Guid>().Distinct().ToArray();
        var deliveries = draftIds.Length == 0 ? [] : await db.AgentEmailDrafts.AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.UserId == membership.UserId && draftIds.Contains(item.Id))
            .Select(item => new DeliveryStatus(item.Id, item.Version, item.ApprovalRequestId, item.Status))
            .ToDictionaryAsync(item => item.DraftId, cancellationToken);

        return new SharedAgentChatPageDto(
            agents.Select(agent => new SharedAgentChatAgentDto(
                agent.Id, agent.DisplayName, agent.RoleName, agent.Department, agent.AvatarUrl, agent.CanReceiveAssignments)).ToArray(),
            rows.Take(PageSize).Reverse().Select(message =>
                ToMessage(message, ToolAttemptId(message) is { } id ? attempts.GetValueOrDefault(id) : null,
                    canViewFinance, membership.UserId, deliveries)).ToArray(),
            rows.Count > PageSize,
            membership.UserId);
    }

    public async Task<SharedAgentChatSubmission> SendAsync(
        Guid companyId, SendSharedAgentChatMessageCommand command, CancellationToken cancellationToken)
    {
        var membership = await RequireMembershipAsync(companyId, cancellationToken);
        var body = command.Body?.Trim();
        if (string.IsNullOrEmpty(body) || body.Length > MaximumBodyLength)
            throw Invalid(nameof(command.Body), "Enter a message between 1 and 4,000 characters.",
                "Skriv ett meddelande med mellan 1 och 4 000 tecken.");
        if (command.ClientRequestId == Guid.Empty)
            throw Invalid(nameof(command.ClientRequestId), "A request ID is required.", "Ett begärande-ID krävs.");

        var messageId = ChatId("message", companyId, membership.UserId, command.ClientRequestId);
        var replyId = ChatId("turn-reply", companyId, messageId);
        if (await AlreadySentAsync(companyId, messageId, body, command.AgentId, cancellationToken))
            return new(replyId);

        var agents = await LoadAgentsAsync(db, companyId, cancellationToken);
        var coordinator = agents.FirstOrDefault(agent => agent.CanReceiveAssignments &&
            (command.AgentId is null || agent.Id == command.AgentId));
        if (coordinator is null)
            throw Invalid(nameof(command.AgentId), "There is no available agent for this message.",
                "Det finns ingen tillgänglig agent för det här meddelandet.");

        var conversationId = ConversationId(companyId);
        await EnsureConversationAsync(db, companyId, conversationId, membership.UserId, Channel, cancellationToken);
        var senderName = await db.Users.AsNoTracking().Where(user => user.Id == membership.UserId)
            .Select(user => user.DisplayName).SingleAsync(cancellationToken);
        var message = new Message(messageId, companyId, conversationId, ChatSenderTypes.User, membership.UserId,
            ChatMessageTypes.Text, body, new Dictionary<string, JsonNode?>
            {
                [SenderNameKey] = JsonValue.Create(senderName),
                [RecipientKey] = JsonValue.Create(command.AgentId?.ToString("D"))
            });
        db.Messages.Add(message);

        outbox.Enqueue(companyId, SharedAgentChatReplyRequested.Topic,
            new SharedAgentChatReplyRequested(companyId, messageId, coordinator.Id, CultureInfo.CurrentUICulture.Name),
            correlation.CorrelationId, idempotencyKey: replyId.ToString("N"), causationId: messageId.ToString("N"));

        try
        {
            // Commit the submitted message and its one reply job together.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            if (!await AlreadySentAsync(companyId, messageId, body, command.AgentId, cancellationToken))
                throw;
        }

        return new(replyId);
    }

    public async Task<IAsyncEnumerable<SharedAgentChatAnswerUpdate>> OpenAnswerStreamAsync(
        Guid companyId, Guid clientRequestId, CancellationToken cancellationToken)
    {
        var membership = await RequireMembershipAsync(companyId, cancellationToken);
        var messageId = ChatId("message", companyId, membership.UserId, clientRequestId);
        if (!await ChannelMessages(db, companyId).AnyAsync(message =>
            message.Id == messageId && message.SenderType == ChatSenderTypes.User &&
            message.SenderId == membership.UserId, cancellationToken))
            throw new KeyNotFoundException("The chat request does not exist.");

        return ReadAnswerStreamAsync(companyId, messageId, membership.UserId, cancellationToken);
    }

    private async IAsyncEnumerable<SharedAgentChatAnswerUpdate> ReadAnswerStreamAsync(
        Guid companyId, Guid messageId, Guid userId, [EnumeratorCancellation] CancellationToken ct)
    {
        var replyId = ChatId("turn-reply", companyId, messageId);
        if (await ChannelMessages(db, companyId).Concat(PrivateToolMessages(db, companyId, userId))
            .AnyAsync(message => message.Id == replyId, ct))
        {
            yield return new(replyId, null, "", IsComplete: true);
            yield break;
        }

        SharedAgentChatAnswerUpdate? last = null;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(125));
        do
        {
            var preview = await answers.GetAsync(companyId, messageId, userId, ct);
            if (preview is null || preview.Update == last)
                continue;

            var current = await db.CompanyMemberships.AsNoTracking().SingleOrDefaultAsync(row =>
                row.CompanyId == companyId && row.UserId == userId && row.Status == CompanyMembershipStatus.Active, ct);
            if (current is null)
                yield break;
            if (preview.RequiresFinance && !FinanceAccess.CanView(current.Role.ToStorageValue()))
            {
                yield return new(replyId, null, "", IsComplete: true);
                yield break;
            }

            last = preview.Update;
            yield return last;
            if (last.IsComplete)
                yield break;
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    private static async Task EnsureConversationAsync(VirtualCompanyDbContext db, Guid companyId, Guid conversationId,
        Guid userId, string channel, CancellationToken cancellationToken)
    {
        if (await db.Conversations.AnyAsync(row => row.CompanyId == companyId && row.Id == conversationId &&
            row.ChannelType == channel, cancellationToken))
            return;

        var conversation = new Conversation(conversationId, companyId, channel, null, userId, null);
        db.Conversations.Add(conversation);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.Entry(conversation).State = EntityState.Detached;
            if (!await db.Conversations.AnyAsync(row => row.CompanyId == companyId && row.Id == conversationId &&
                row.ChannelType == channel, cancellationToken))
                throw;
        }
    }

    private async Task<bool> AlreadySentAsync(Guid companyId, Guid id, string body, Guid? agentId, CancellationToken cancellationToken)
    {
        var message = await ChannelMessages(db, companyId).SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (message is null)
            return false;
        if (!string.Equals(message.Body, body, StringComparison.Ordinal) || Recipient(message) != agentId)
            throw Invalid(nameof(SendSharedAgentChatMessageCommand.ClientRequestId), "This request ID belongs to another message.",
                "Det här begärande-ID:t tillhör ett annat meddelande.");
        return true;
    }

    private async Task<ResolvedCompanyMembershipContext> RequireMembershipAsync(Guid companyId, CancellationToken cancellationToken)
    {
        var membership = await memberships.ResolveAsync(companyId, cancellationToken);
        return membership is { Status: CompanyMembershipStatus.Active } && membership.CompanyId == companyId
            ? membership
            : throw new UnauthorizedAccessException("An active company membership is required.");
    }

    internal static Task<List<Agent>> LoadAgentsAsync(VirtualCompanyDbContext db, Guid companyId, CancellationToken cancellationToken) =>
        db.Agents.AsNoTracking().Where(agent => agent.CompanyId == companyId)
            .OrderBy(agent => agent.DisplayName).ThenBy(agent => agent.Id).ToListAsync(cancellationToken);

    internal static IQueryable<Message> ChannelMessages(VirtualCompanyDbContext db, Guid companyId)
    {
        var id = ConversationId(companyId);
        return db.Messages.AsNoTracking().Where(message => message.CompanyId == companyId &&
            message.ConversationId == id && message.Conversation.CompanyId == companyId && message.Conversation.ChannelType == Channel);
    }

    internal static Guid ConversationId(Guid companyId) => ChatId("conversation", companyId);

    private static Guid PrivateConversationId(Guid companyId, Guid userId) => ChatId("private-tool-conversation", companyId, userId);

    internal static IQueryable<Message> PrivateToolMessages(VirtualCompanyDbContext db, Guid companyId, Guid userId)
    {
        var conversationId = PrivateConversationId(companyId, userId);
        return db.Messages.AsNoTracking().Where(message => message.CompanyId == companyId &&
            message.ConversationId == conversationId && message.Conversation.CompanyId == companyId &&
            message.Conversation.ChannelType == PrivateToolChannel && message.Conversation.CreatedByUserId == userId &&
            message.MessageType == SharedAgentChatTools.MessageType);
    }

    internal static async Task<Guid> EnsurePrivateToolConversationAsync(VirtualCompanyDbContext db, Guid companyId, Guid userId, CancellationToken ct)
    {
        var id = PrivateConversationId(companyId, userId);
        await EnsureConversationAsync(db, companyId, id, userId, PrivateToolChannel, ct);
        return id;
    }

    internal static Guid ChatId(string purpose, params Guid[] ids)
    {
        var input = string.Join('/', ids.Select(id => id.ToString("N")));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{Channel}/{purpose}/{input}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    internal static string? SenderName(Message message) => ReadString(message, SenderNameKey);

    internal static Guid? Recipient(Message message) =>
        Guid.TryParse(ReadString(message, RecipientKey), out var id) ? id : null;

    internal static Guid? ToolAttemptId(Message message) =>
        Guid.TryParse(ReadString(message, SharedAgentChatTools.ExecutionIdKey), out var id) ? id : null;

    private static SharedAgentChatMessageDto ToMessage(Message message, ToolExecutionAttempt? attempt, bool canViewFinance, Guid userId,
        IReadOnlyDictionary<Guid, DeliveryStatus> deliveries)
    {
        var senderName = SenderName(message);
        var allowed = canViewFinance || !string.Equals(attempt?.Scope, "finance", StringComparison.OrdinalIgnoreCase);
        var body = message.MessageType switch
        {
            UnavailableReply when senderName is null => Text("A reply couldn't be generated. Try asking again.",
                "Det gick inte att skapa ett svar. Försök fråga igen."),
            UnavailableReply => Text($"A reply from {senderName} couldn't be generated. Try asking again.",
                $"Det gick inte att skapa ett svar från {senderName}. Försök fråga igen."),
            InactiveAgent => senderName is null ? Text("The addressed agent is unavailable.", "Den valda agenten är inte tillgänglig.")
                : Text($"{senderName} is unavailable.", $"{senderName} är inte tillgänglig."),
            SharedAgentChatCashPosition.ResultMessageType => SharedAgentChatCashPosition.Render(message, CultureInfo.CurrentUICulture),
            SharedAgentChatTools.MessageType => allowed
                ? RenderToolReply(message, attempt, deliveries)
                : Text("Viewing this result requires Finance access.", "Du behöver behörighet till ekonomi för att se resultatet."),
            _ => message.Body
        };
        var financeResult = canViewFinance && message.MessageType == SharedAgentChatTools.MessageType &&
            ReadString(message, SharedAgentChatTurn.OperationKey) != SharedAgentChatTurn.ComposeOperation ? attempt : null;
        var invoiceFollowUp = financeResult is not null && message.ConversationId == PrivateConversationId(message.CompanyId, userId)
            ? SharedAgentChatInvoiceProjection.ReadFollowUp(financeResult) : null;
        var postingApprovalBillId =
            financeResult is { ToolName: SupplierBillAccountingAgentToolIds.PostApproved, Status: ToolExecutionStatus.AwaitingApproval } &&
            Guid.TryParse(financeResult.RequestPayload.GetValueOrDefault("billId")?.ToString(), out var billId) && billId != Guid.Empty
                ? (Guid?)billId : null;

        return new SharedAgentChatMessageDto(message.Id, message.SenderType, message.SenderId,
            message.SenderType == ChatSenderTypes.System ? null : senderName,
            body, DateTime.SpecifyKind(message.CreatedUtc, DateTimeKind.Utc), Recipient(message),
            allowed && attempt?.Status == ToolExecutionStatus.AwaitingApproval ? attempt.ApprovalRequestId : null,
            SharedAgentChatInvoiceProjection.ReadOverdueInvoices(financeResult), invoiceFollowUp, postingApprovalBillId);
    }

    private static string RenderToolReply(Message message, ToolExecutionAttempt? attempt, IReadOnlyDictionary<Guid, DeliveryStatus> deliveries)
    {
        var answer = ReadString(message, SharedAgentChatTools.AnswerKey);
        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        if (attempt is not null && SharedAgentChatTools.RenderCustomerInvoiceWorkflow(attempt, swedish) is { } invoiceWorkflow)
            return invoiceWorkflow;
        if (attempt is not null && SharedAgentChatTools.RenderFinanceWorkflow(attempt, swedish) is { } financeWorkflow)
            return financeWorkflow;
        if (attempt is not null && SharedAgentChatTools.IsAdditionalFinanceWorkflow(attempt.ToolName) &&
            SharedAgentChatTools.RenderAdditionalFinanceWorkflow(attempt, answer, swedish) is { } areaWorkflow)
            return areaWorkflow;
        if (attempt?.ToolName == SupplierBillAccountingAgentToolIds.PrepareAccounting)
            return SharedAgentChatTools.RenderSupplierBillPreparation(attempt, swedish);
        if (attempt?.Status == ToolExecutionStatus.AwaitingApproval && attempt.ResultPayload.ContainsKey(ActionApprovalTargetHandler.FinanceWorkflowQueuedKey))
            return ActionApprovalTargetHandler.ApprovedQueuedFinanceWorkflowMessage(swedish);
        if (attempt?.ToolName == SupplierBillAccountingAgentToolIds.SubmitAccounting)
            return SharedAgentChatTools.RenderSupplierBillAccountingSubmission(attempt, swedish);
        if (attempt?.ToolName == SupplierBillAccountingAgentToolIds.RequestPaymentProposal)
            return SharedAgentChatTools.RenderSupplierBillPaymentProposal(attempt, swedish);
        if (attempt?.ToolName == SupplierBillAccountingAgentToolIds.PostApproved)
            return SharedAgentChatTools.RenderSupplierBillPosting(attempt,
                CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv");
        if (attempt?.ToolName == SupplierBillAccountingAgentToolIds.ReadPostingState && answer is not null)
            return answer;
        string? deliveryStatus = null;
        if (attempt is not null && SharedAgentChatMailboxReply.IsCompletedSend(attempt) &&
            AgentMailboxApprovalMaterial.ReadDraftId(attempt.RequestPayload) is Guid draftId &&
            deliveries.TryGetValue(draftId, out var delivery) &&
            delivery.Version == AgentMailboxApprovalMaterial.ReadExpectedVersion(attempt.RequestPayload) &&
            delivery.ApprovalId.HasValue && delivery.ApprovalId == attempt.ApprovalRequestId)
            deliveryStatus = delivery.Status;

        if (SharedAgentChatMailboxReply.Render(attempt, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv", deliveryStatus) is { } emailReply)
        {
            if (attempt is { ToolName: AgentMailboxEmailTools.CreateDraft, Status: ToolExecutionStatus.Executed } && answer is not null)
                return $"{emailReply}\n\n{answer}";
            if (attempt is { ToolName: AgentMailboxEmailTools.SendDraft, Status: ToolExecutionStatus.Failed or ToolExecutionStatus.Denied } &&
                ReadString(message, SharedAgentChatTools.DraftAttemptKey) is not null && answer is not null)
                return $"{emailReply}\n\n{answer}";
            return emailReply;
        }

        if (attempt is { ToolName: AgentMailboxEmailTools.SendDraft, Status: ToolExecutionStatus.AwaitingApproval })
        {
            var status = Text("Email is awaiting send approval.", "E-postmeddelandet väntar på godkännande för utskick.");
            return answer is null ? status : $"{status}\n\n{answer}";
        }
        if (ReadString(message, SharedAgentChatTurn.OperationKey) == SharedAgentChatTurn.ComposeOperation && answer is not null)
            return answer;

        return attempt?.Status switch
        {
            ToolExecutionStatus.Executed => answer ??
                Text("The tool completed successfully.", "Verktyget kördes klart."),
            ToolExecutionStatus.AwaitingApproval => Text("This action is awaiting approval.", "Åtgärden väntar på godkännande."),
            ToolExecutionStatus.Rejected => Text("The request was rejected in approval review.", "Begäran avslogs vid godkännandegranskningen."),
            ToolExecutionStatus.Denied => Text("The request was blocked by permissions or policy.", "Begäran blockerades av behörighet eller policy."),
            ToolExecutionStatus.Failed => Text("The tool could not complete the request.", "Verktyget kunde inte slutföra begäran."),
            null => answer ??
                Text("No tool result is available.", "Det finns inget verktygsresultat."),
            _ => Text("The tool’s final outcome has not been recorded.", "Verktygets slutliga resultat har ännu inte registrerats.")
        };
    }

    internal static string? ReadString(Message message, string key) =>
        message.StructuredPayload.TryGetValue(key, out var value) && value is JsonValue json &&
        json.TryGetValue<string>(out var text) ? text : null;

    private sealed record DeliveryStatus(Guid DraftId, int Version, Guid? ApprovalId, string Status);

    private static string Text(string english, string swedish) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? swedish : english;

    private static DirectChatValidationException Invalid(string property, string english, string swedish) =>
        new(new Dictionary<string, string[]> { [property] = [Text(english, swedish)] });
}
