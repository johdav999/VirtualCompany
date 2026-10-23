namespace VirtualCompany.Domain.Entities;

public sealed class TestCompanyRun : ICompanyOwnedEntity
{
    private TestCompanyRun() { }
    public TestCompanyRun(Guid id, Guid companyId, string kind, string templateVersion, string key,
        string fingerprint, string parametersJson, Guid actorUserId, bool isBaseline, string currency)
    {
        if (id == Guid.Empty || companyId == Guid.Empty || actorUserId == Guid.Empty)
            throw new ArgumentException("Run, company and initiating actor identities are required.");
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(templateVersion) || string.IsNullOrWhiteSpace(key) ||
            fingerprint.Length != 64 || string.IsNullOrWhiteSpace(parametersJson) || currency.Length != 3)
            throw new ArgumentException("Run kind, version, key, fingerprint, parameters and currency are required.");
        Id = id; CompanyId = companyId; Kind = kind; TemplateVersion = templateVersion;
        IdempotencyKey = key; RequestFingerprint = fingerprint; ParametersJson = parametersJson;
        Currency = currency; ActorUserId = actorUserId; IsBaseline = isBaseline; CorrelationId = id.ToString("D");
        CreatedUtc = DateTime.UtcNow; Status = "queued";
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public long ExecutionGeneration { get; private set; }
    public void BindGeneration(long generation)
    {
        if (generation < 0 || Status != "queued") throw new InvalidOperationException("Only a new queued run can bind its generation.");
        ExecutionGeneration = generation;
    }
    public string Kind { get; private set; } = null!;
    public string TemplateVersion { get; private set; } = null!;
    public string? DefinitionHash { get; private set; }
    public void PinDefinition(string hash)
    {
        if (hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c)) || DefinitionHash is not null && DefinitionHash != hash)
            throw new InvalidOperationException("An immutable definition hash is required.");
        DefinitionHash = hash;
    }
    public string IdempotencyKey { get; private set; } = null!;
    public string RequestFingerprint { get; private set; } = null!;
    public string ParametersJson { get; private set; } = null!;
    public string Currency { get; private set; } = null!;
    public Guid ActorUserId { get; private set; }
    public bool IsBaseline { get; private set; }
    public string CorrelationId { get; private set; } = null!;
    public string Status { get; private set; } = null!;
    public DateTime CreatedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }
    public ICollection<TestCompanyRunStep> Steps { get; } = new List<TestCompanyRunStep>();
    public void SetStatus(string status)
    {
        if (status is not ("queued" or "running" or "completed" or "retry_scheduled" or "failed" or "waiting" or "ambiguous"))
            throw new ArgumentOutOfRangeException(nameof(status));
        Status = status; if (status == "completed") CompletedUtc = DateTime.UtcNow;
    }
}
