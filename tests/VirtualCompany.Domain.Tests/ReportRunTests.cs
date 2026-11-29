using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Domain.Tests;

public sealed class ReportRunTests
{
    [Fact]
    public void Completion_requires_the_current_lease_and_preserves_retained_evidence()
    {
        var run = Create(); var lease = Guid.NewGuid();
        Assert.True(run.TryClaim(Now, lease));
        Assert.False(run.TryClaim(Now.AddMinutes(1), Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => run.Complete(Guid.NewGuid(), "{}", "hash", false, Now));
        run.Complete(lease, "{\"value\":10}", "checksum", false, Now);
        Assert.Equal("completed", run.Status);
        Assert.False(run.TryClaim(Now.AddDays(1), Guid.NewGuid()));
        Assert.Equal("{\"value\":10}", run.ResultJson);
    }

    [Fact]
    public void Repeated_process_death_exhausts_claims_and_exposes_failure()
    {
        var run = Create();
        Assert.True(run.TryClaim(Now, Guid.NewGuid()));
        Assert.True(run.TryClaim(Now.AddMinutes(11), Guid.NewGuid()));
        Assert.True(run.TryClaim(Now.AddMinutes(22), Guid.NewGuid()));
        Assert.False(run.TryClaim(Now.AddMinutes(33), Guid.NewGuid()));
        Assert.True(run.TryFailExhausted(Now.AddMinutes(33)));
        Assert.Equal("failed", run.Status);
        Assert.Equal("report_attempts_exhausted", run.FailureCode);
        Assert.Null(run.LeaseToken);
    }

    [Fact]
    public void Transient_failure_observes_backoff_and_has_a_bounded_attempt_count()
    {
        var run = Create(); var lease = Guid.NewGuid();
        run.TryClaim(Now, lease);
        run.Fail(lease, "source_busy", "Source is busy", true, Now);
        Assert.False(run.TryClaim(Now.AddSeconds(30), Guid.NewGuid()));
        lease = Guid.NewGuid(); Assert.True(run.TryClaim(Now.AddMinutes(1), lease));
        run.Fail(lease, "source_busy", "Source is busy", true, Now.AddMinutes(1));
        lease = Guid.NewGuid(); Assert.True(run.TryClaim(Now.AddMinutes(3), lease));
        run.Fail(lease, "source_busy", "Source is busy", true, Now.AddMinutes(3));
        Assert.Equal("failed", run.Status);
        Assert.Null(run.NextAttemptUtc);
    }

    [Fact]
    public void Interrupted_monitor_dispatch_is_bounded_without_losing_completed_evidence()
    {
        var run = Create(); var lease = Guid.NewGuid();
        Assert.True(run.TryClaim(Now, lease));
        run.Complete(lease, "{\"value\":10}", "checksum", false, Now);
        Assert.True(run.TryClaimCompletion(Now, Guid.NewGuid()));
        Assert.True(run.TryClaimCompletion(Now.AddMinutes(11), Guid.NewGuid()));
        Assert.True(run.TryClaimCompletion(Now.AddMinutes(22), Guid.NewGuid()));
        Assert.False(run.TryFailCompletionExhausted(Now.AddMinutes(23)));
        Assert.False(run.TryClaimCompletion(Now.AddMinutes(33), Guid.NewGuid()));
        Assert.True(run.TryFailCompletionExhausted(Now.AddMinutes(33)));
        Assert.False(run.TryFailCompletionExhausted(Now.AddMinutes(34)));
        Assert.Equal("completed", run.Status);
        Assert.Equal("report_completion_exhausted", run.FailureCode);
        Assert.Equal("{\"value\":10}", run.ResultJson);
        Assert.Equal("checksum", run.Checksum);
    }

    private static readonly DateTime Now = new(2026, 11, 12, 12, 0, 0, DateTimeKind.Utc);
    private static ReportRun Create() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "finance.profit_loss",
        "finance", "Profit and loss", "request", "hash", "[]", "manual", Now);
}
