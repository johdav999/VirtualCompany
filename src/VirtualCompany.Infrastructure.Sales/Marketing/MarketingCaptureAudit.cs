using System.Globalization;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Sales;

public sealed class MarketingCaptureAudit(IAuditEventWriter audit, VirtualCompanyDbContext db,
    ILogger<MarketingCaptureAudit> logger) : IMarketingCaptureAudit
{
    public Task RequestedAsync(MarketingCaptureAttempt attempt, CancellationToken ct) =>
        WriteAsync(attempt, "requested", null, ct);

    public async Task FinishAsync(MarketingCaptureAttempt attempt, CaptureDispatchResult result)
    {
        var outcome = result.Outcome switch
        {
            CaptureDispatchOutcome.NotDispatched => "not_dispatched",
            CaptureDispatchOutcome.Accepted => "accepted",
            CaptureDispatchOutcome.Rejected => "rejected",
            _ => "outcome_unknown"
        };
        // The workstation may already have acted when the caller disconnects.
        // Persist the receipt independently of the caller's cancelled token.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await WriteAsync(attempt, outcome, result.HttpStatus, timeout.Token); }
        catch (Exception error)
        {
            logger.LogWarning("Capture audit attempt {AttemptId} could not persist its final receipt ({ExceptionType}).",
                attempt.AttemptId, error.GetType().Name);
        }
    }

    private async Task WriteAsync(MarketingCaptureAttempt attempt, string outcome, int? status, CancellationToken ct)
    {
        var metadata = new Dictionary<string, string?>
        {
            ["agentId"] = attempt.AgentId.ToString("D"),
            ["operation"] = attempt.Operation,
            ["idempotencyKey"] = attempt.Key.ToString("D")
        };
        if (attempt.TargetId is Guid target) metadata["targetId"] = target.ToString("D");
        if (status.HasValue) metadata["httpStatus"] = status.Value.ToString(CultureInfo.InvariantCulture);
        await audit.WriteAsync(new(attempt.CompanyId, "user", attempt.ActorId, "marketing_capture",
            "marketing_capture_operation", (attempt.TargetId ?? attempt.Key).ToString("D"), outcome,
            Metadata: metadata, CorrelationId: attempt.AttemptId.ToString("N")), ct);
        await db.SaveChangesAsync(ct);
    }
}
