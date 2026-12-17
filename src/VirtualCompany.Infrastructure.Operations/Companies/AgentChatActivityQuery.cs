using System.Globalization;
using System.Resources;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Chat;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class AgentChatActivityQuery(VirtualCompanyDbContext db, CompanyWorkVisibility visibility)
    : IAgentChatActivityQuery
{
    private const int SourceLimit = 40;
    private const int FeedLimit = 60;
    private static readonly ResourceManager Text = new(typeof(AgentChatActivityQuery));

    public async Task<IReadOnlyList<AgentChatActivityDto>> GetAsync(Guid companyId, CancellationToken cancellationToken)
    {
        var scope = await visibility.ResolveAsync(companyId, cancellationToken);
        var agents = scope.Agents(db.Agents.AsNoTracking().Where(agent => agent.CompanyId == companyId));
        var tasks = scope.Tasks(db.WorkTasks.AsNoTracking().Where(task => task.CompanyId == companyId));

        // The feed reports work records. Reasoning runs (including mailbox triage and cadence
        // recommendations) are audit evidence and do not establish that work was performed.
        var agentTasks = await tasks
            .Where(task =>
                task.Type != MailboxInboxScanCorrelation.TaskType &&
                task.Status != WorkTaskStatus.New &&
                agents.Any(agent => agent.Id == (task.AssignedAgentId ?? task.OriginatingAgentId ??
                    (task.CreatedByActorType == WorkTaskSourceTypes.Agent ? task.CreatedByActorId : null))))
            .OrderByDescending(task => task.UpdatedUtc).ThenBy(task => task.Id)
            .Take(SourceLimit)
            .Select(task => new
            {
                task.Id, task.Title, task.Status, task.UpdatedUtc, task.CompletedUtc,
                AgentId = (task.AssignedAgentId ?? task.OriginatingAgentId ?? task.CreatedByActorId)!.Value
            })
            .ToListAsync(cancellationToken);

        var handoffs = await db.AgentHandoffs.AsNoTracking()
            .Where(handoff => handoff.CompanyId == companyId &&
                agents.Any(agent => agent.Id == handoff.RequestingAgentId) &&
                agents.Any(agent => agent.Id == handoff.ReceivingAgentId) &&
                (handoff.RelatedTaskId == null || tasks.Any(task => task.Id == handoff.RelatedTaskId)))
            .OrderByDescending(handoff => handoff.UpdatedUtc).ThenBy(handoff => handoff.Id)
            .Take(SourceLimit)
            .Select(handoff => new
            {
                handoff.Id, handoff.RequestingAgentId, handoff.ReceivingAgentId,
                handoff.Status, handoff.UpdatedUtc, handoff.RelatedTaskId,
                Receiver = agents.Where(agent => agent.Id == handoff.ReceivingAgentId)
                    .Select(agent => agent.DisplayName).First()
            })
            .ToListAsync(cancellationToken);

        var updates = new List<AgentChatActivityDto>();
        foreach (var task in agentTasks)
        {
            var status = TodayAgentStateMapper.FromTask(task.Status);
            var body = task.Status == WorkTaskStatus.Completed
                ? Format("CompletedTask", task.Title)
                : WorkStatusBody(task.Title, status);
            updates.Add(new($"task:{task.Id:N}", task.AgentId, task.Title, status,
                AsUtc(task.CompletedUtc ?? task.UpdatedUtc), TaskUrl(companyId, task.Id), body));
        }

        foreach (var handoff in handoffs)
        {
            var title = Format("Handoff", handoff.Receiver);
            var status = HandoffState(handoff.Status);
            var url = handoff.RelatedTaskId is Guid taskId
                ? TaskUrl(companyId, taskId)
                : AgentUrl(companyId, handoff.ReceivingAgentId);
            updates.Add(new($"handoff:{handoff.Id:N}", handoff.RequestingAgentId, title, status,
                AsUtc(handoff.UpdatedUtc), url, WorkStatusBody(title, status)));
        }

        if (scope.Allows("finance"))
        {
            var financeRuns = await db.FinanceAutonomyRuns.AsNoTracking()
                .Where(run => run.CompanyId == companyId && run.SensitiveContentRedactedUtc == null &&
                    (run.Trigger == FinanceAutonomyTriggers.Schedule || run.Trigger == FinanceAutonomyTriggers.BusinessEvent) &&
                    agents.Any(agent => agent.Id == run.AgentId) &&
                    // Task-linked work already has a card. Independent runs need an actual effect
                    // before a terminal success can appear as completed work.
                    run.OriginatingTaskId == null && !run.Steps.Any(step => step.WorkTaskId != null) &&
                    (run.Status != FinanceAutonomyRunStatus.Completed || run.HasCompletedEffects))
                .OrderByDescending(run => run.UpdatedUtc).ThenBy(run => run.Id)
                .Take(SourceLimit)
                .Select(run => new
                {
                    run.Id, run.AgentId, run.CapabilityId, run.Status, run.UpdatedUtc,
                    run.TerminalUtc
                })
                .ToListAsync(cancellationToken);
            foreach (var run in financeRuns)
            {
                var title = FinanceTitle(run.CapabilityId);
                var status = FinanceState(run.Status);
                var body = run.Status == FinanceAutonomyRunStatus.Completed
                    ? Format("CompletedFinance", title)
                    : WorkStatusBody(title, status);
                updates.Add(new($"finance-run:{run.Id:N}", run.AgentId, title,
                    status, AsUtc(run.TerminalUtc ?? run.UpdatedUtc), $"/finance/workbench?companyId={companyId:D}", body));
            }
        }

        return updates.OrderByDescending(activity => activity.OccurredAt)
            .ThenBy(activity => activity.Id, StringComparer.Ordinal)
            .Take(FeedLimit)
            .Reverse()
            .ToList();
    }

    private static string WorkStatusBody(string title, string status) => Format(status switch
    {
        TodayAgentStates.Working => "Working",
        TodayAgentStates.Monitoring => "Monitoring",
        TodayAgentStates.Recommended => "Recommended",
        TodayAgentStates.NeedsUser => "NeedsUser",
        TodayAgentStates.Blocked => "Blocked",
        TodayAgentStates.Completed => "Completed",
        _ => "Updated"
    }, title);

    private static string Format(string key, string value) =>
        string.Format(CultureInfo.CurrentUICulture, Text.GetString(key)!, value);

    private static string HandoffState(string status) => status switch
    {
        "accepted" or "in_progress" => TodayAgentStates.Working,
        "awaiting_approval" or "awaiting_information" or "escalated" => TodayAgentStates.NeedsUser,
        "completed" => TodayAgentStates.Completed,
        "rejected" or "cancelled" or "failed" => TodayAgentStates.Blocked,
        _ => TodayAgentStates.Recommended
    };

    private static string FinanceTitle(string capability) => Text.GetString(capability switch
    {
        FinanceAgentCoverageCapabilityIds.DailyCash => "CashReview",
        FinanceAgentCoverageCapabilityIds.PayablesOperations => "PayablesReview",
        FinanceAgentCoverageCapabilityIds.InvoiceReview => "InvoiceReview",
        _ => "ScheduledFinanceReview"
    })!;

    private static string FinanceState(FinanceAutonomyRunStatus status) => status switch
    {
        FinanceAutonomyRunStatus.Validating or FinanceAutonomyRunStatus.Running or FinanceAutonomyRunStatus.Reconciling =>
            TodayAgentStates.Working,
        FinanceAutonomyRunStatus.AwaitingApproval => TodayAgentStates.NeedsUser,
        FinanceAutonomyRunStatus.Completed => TodayAgentStates.Completed,
        FinanceAutonomyRunStatus.Blocked or FinanceAutonomyRunStatus.Paused or FinanceAutonomyRunStatus.PartiallyCompleted or
            FinanceAutonomyRunStatus.Cancelled or FinanceAutonomyRunStatus.Failed or FinanceAutonomyRunStatus.DeadLettered or
            FinanceAutonomyRunStatus.Superseded => TodayAgentStates.Blocked,
        _ => TodayAgentStates.Monitoring
    };

    private static DateTime AsUtc(DateTime timestamp) => DateTime.SpecifyKind(timestamp, DateTimeKind.Utc);

    private static string TaskUrl(Guid companyId, Guid taskId) => $"/agents/work/task/{taskId:D}?companyId={companyId:D}";
    private static string AgentUrl(Guid companyId, Guid agentId) => $"/agents/{agentId:D}?companyId={companyId:D}";
}
