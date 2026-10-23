namespace VirtualCompany.Domain.Entities;

public sealed class TestCompanyProfile : ICompanyOwnedEntity
{
    private TestCompanyProfile() { }

    public TestCompanyProfile(Guid companyId, Guid operationId, Guid createdByUserId,
        string idempotencyKey, string requestFingerprint, string onboardingResultJson)
    {
        if (companyId == Guid.Empty || operationId == Guid.Empty || createdByUserId == Guid.Empty)
            throw new ArgumentException("Company, operation, and creator identities are required.");
        CompanyId = companyId;
        OperationId = operationId;
        CreatedByUserId = createdByUserId;
        IdempotencyKey = Required(idempotencyKey, 128);
        RequestFingerprint = Required(requestFingerprint, 64);
        OnboardingResultJson = Required(onboardingResultJson, 16000);
        ProfileVersion = 1;
        CreatedUtc = DateTime.UtcNow;
    }

    public Guid CompanyId { get; private set; }
    public Guid OperationId { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public string IdempotencyKey { get; private set; } = null!;
    public string RequestFingerprint { get; private set; } = null!;
    public string OnboardingResultJson { get; private set; } = null!;
    public int ProfileVersion { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public long ExecutionGeneration { get; private set; }
    public string ExecutionLifecycle { get; private set; } = "active";
    public DateTime? FencedUtc { get; private set; }
    public Guid? ActiveResetId { get; private set; }
    public void BeginReset(Guid resetId, long generation, DateTime now)
    {
        if (ActiveResetId is not null || ExecutionLifecycle != "active" || generation != ExecutionGeneration)
            throw new InvalidOperationException("Recover the existing reset or execution fence.");
        Fence(generation, now); ActiveResetId = resetId;
    }
    public void AdvanceReset(Guid resetId, long source)
    {
        if (ActiveResetId != resetId || ExecutionLifecycle != "fenced" || ExecutionGeneration != source)
            throw new InvalidOperationException("This reset does not own the source fence.");
        ExecutionGeneration = checked(source + 1); ExecutionLifecycle = "restoring";
    }
    public void CompleteReset(Guid resetId, long target)
    {
        if (ActiveResetId != resetId || ExecutionLifecycle != "restoring" || ExecutionGeneration != target)
            throw new InvalidOperationException("This reset does not own restoration.");
        ActiveResetId = null; ExecutionLifecycle = "active"; FencedUtc = null;
    }
    public void Fence(long generation, DateTime now)
    {
        if (generation != ExecutionGeneration) throw new InvalidOperationException("The execution generation changed.");
        ExecutionLifecycle = "fenced";
        FencedUtc ??= now;
    }

    private static string Required(string value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength ? value :
        throw new ArgumentException($"A value of at most {maxLength} characters is required.");
}
