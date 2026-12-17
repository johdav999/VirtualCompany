namespace VirtualCompany.Application.Marketing;

public sealed record MarketingCaptureAttempt(Guid CompanyId, Guid ActorId, Guid AgentId,
    string Operation, Guid Key, Guid? TargetId, Guid AttemptId);

public enum CaptureDispatchOutcome { NotDispatched, Accepted, Rejected, OutcomeUnknown }

public sealed record CaptureDispatchResult(CaptureDispatchOutcome Outcome, int? HttpStatus);

public interface IMarketingCaptureAudit
{
    Task RequestedAsync(MarketingCaptureAttempt attempt, CancellationToken ct);
    Task FinishAsync(MarketingCaptureAttempt attempt, CaptureDispatchResult result);
}
