namespace VirtualCompany.Domain.Entities;

public sealed class ReportRun : ICompanyOwnedEntity
{
    private ReportRun() { }

    public ReportRun(Guid id, Guid companyId, Guid actorUserId, string reportKey, string module,
        string title, string idempotencyKey, string requestHash, string requestJson,
        string trigger, DateTime createdUtc, Guid? scheduleId = null, string? scheduleDefinitionJson = null)
    {
        if (id == Guid.Empty || companyId == Guid.Empty || actorUserId == Guid.Empty)
            throw new ArgumentException("Report and actor identities are required.");
        Id = id; CompanyId = companyId; ActorUserId = actorUserId; ReportKey = reportKey;
        Module = module; Title = title; IdempotencyKey = idempotencyKey; RequestHash = requestHash;
        RequestJson = requestJson; Trigger = trigger; CreatedUtc = createdUtc; ScheduleId = scheduleId;
        ScheduleDefinitionJson = scheduleDefinitionJson;
    }

    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string ReportKey { get; private set; } = null!;
    public string Module { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public string IdempotencyKey { get; private set; } = null!;
    public string RequestHash { get; private set; } = null!;
    public string RequestJson { get; private set; } = null!;
    public string Trigger { get; private set; } = null!;
    public string Status { get; private set; } = "queued";
    public DateTime CreatedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }
    public DateTime? NextAttemptUtc { get; private set; }
    public DateTime? LeaseExpiresUtc { get; private set; }
    public Guid? LeaseToken { get; private set; }
    public int Attempts { get; private set; }
    public Guid Version { get; private set; } = Guid.NewGuid();
    public Guid? ScheduleId { get; private set; }
    public string? ScheduleDefinitionJson { get; private set; }
    public DateTime? CompletionDispatchedUtc { get; private set; }
    public int CompletionAttempts { get; private set; }
    public string? ResultJson { get; private set; }
    public string? Checksum { get; private set; }
    public string? FailureCode { get; private set; }
    public string? FailureMessage { get; private set; }

    public bool TryClaim(DateTime now, Guid token)
    {
        if (Status is not ("queued" or "running") || Attempts >= 3 || NextAttemptUtc > now || LeaseExpiresUtc > now) return false;
        Status = "running"; Attempts++; LeaseToken = token; LeaseExpiresUtc = now.AddMinutes(10);
        NextAttemptUtc = null; Version = Guid.NewGuid();
        return true;
    }

    public bool TryFailExhausted(DateTime now)
    {
        if (Status is not ("queued" or "running") || Attempts < 3 || LeaseExpiresUtc > now) return false;
        Status = "failed"; CompletedUtc = now; NextAttemptUtc = null;
        FailureCode = "report_attempts_exhausted";
        FailureMessage = "Report execution stopped after three interrupted attempts. Review worker health and generate a new report.";
        Release();
        return true;
    }

    public void Complete(Guid token, string resultJson, string checksum, bool blocked, DateTime now)
    {
        RequireLease(token);
        ResultJson = resultJson; Checksum = checksum; Status = blocked ? "blocked" : "completed";
        CompletedUtc = now; FailureCode = null; FailureMessage = null; Release();
    }

    public void Fail(Guid token, string code, string message, bool retryable, DateTime now)
    {
        RequireLease(token);
        FailureCode = code; FailureMessage = message;
        Status = retryable && Attempts < 3 ? "queued" : "failed";
        NextAttemptUtc = Status == "queued" ? now.AddMinutes(Attempts) : null;
        CompletedUtc = Status == "failed" ? now : null;
        Release();
    }

    public bool TryClaimCompletion(DateTime now, Guid token)
    {
        if (Status != "completed" || CompletionDispatchedUtc != null || CompletionAttempts >= 3 ||
            NextAttemptUtc > now || LeaseExpiresUtc > now) return false;
        CompletionAttempts++; LeaseToken = token; LeaseExpiresUtc = now.AddMinutes(10); Version = Guid.NewGuid();
        return true;
    }

    public bool TryFailCompletionExhausted(DateTime now)
    {
        if (Status != "completed" || CompletionDispatchedUtc != null || CompletionAttempts < 3 ||
            LeaseExpiresUtc > now || FailureCode == "report_completion_exhausted") return false;
        FailureCode = "report_completion_exhausted";
        FailureMessage = "Report generation completed, but monitoring stopped after three unsuccessful or interrupted attempts. Review the retained report and monitor configuration.";
        NextAttemptUtc = null; Release();
        return true;
    }

    public void FinishCompletion(Guid token, bool success, DateTime now)
    {
        if (Status != "completed" || LeaseToken != token) throw new InvalidOperationException("The report completion claim changed.");
        CompletionDispatchedUtc = success ? now : null;
        FailureCode = success ? null : "report_completion_failed";
        FailureMessage = success ? null : "Report generation completed, but its configured monitoring action failed. Review the schedule and retained evidence.";
        NextAttemptUtc = !success && CompletionAttempts < 3 ? now.AddMinutes(CompletionAttempts) : null;
        Release();
    }

    private void RequireLease(Guid token)
    {
        if (Status != "running" || LeaseToken != token) throw new InvalidOperationException("The report claim changed.");
    }

    private void Release() { LeaseToken = null; LeaseExpiresUtc = null; Version = Guid.NewGuid(); }
}
