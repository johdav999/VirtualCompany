namespace VirtualCompany.Domain.Entities;

public sealed class SupportMailAttachment : ICompanyOwnedEntity
{
    private SupportMailAttachment() { }
    public SupportMailAttachment(Guid companyId, Guid messageId, string providerId, string name, long? size)
    {
        Id = Guid.NewGuid();
        CompanyId = companyId;
        MessageId = messageId;
        ProviderId = SupportEntityText.NormalizeRequired(providerId, nameof(providerId), 512);
        FileName = SupportEntityText.NormalizeRequired(name, nameof(name), 512);
        Size = size is >= 0 ? size : null;
    }

    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid MessageId { get; private set; }
    public string ProviderId { get; private set; } = null!;
    public string FileName { get; private set; } = null!;
    public long? Size { get; private set; }
    public string? ContentSha256 { get; private set; }
    public void ConfirmContent(string digest, long length)
    {
        ContentSha256 = digest;
        Size = length;
    }
}

public sealed class SupportIntakeFailure : ICompanyOwnedEntity
{
    private SupportIntakeFailure() { }
    public SupportIntakeFailure(Guid companyId, Guid itemId, string stage, Guid? connectionId = null, string? providerMessageId = null, string? subject = null)
    {
        Id = Guid.NewGuid();
        CompanyId = companyId;
        ItemId = itemId;
        Stage = stage;
        ConnectionId = connectionId;
        ProviderMessageId = providerMessageId;
        Subject = subject is { Length: > 240 } ? subject[..240] : subject;
    }

    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid ItemId { get; private set; }
    public string Stage { get; private set; } = null!;
    public Guid? ConnectionId { get; private set; }
    public string? ProviderMessageId { get; private set; }
    public string? Subject { get; private set; }
    public int Attempts { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public DateTime? RetryUtc { get; private set; }

    public void Record(DateTime now)
    {
        Attempts++;
        UpdatedUtc = now;
        RetryUtc = Attempts < 5 ? now.AddMinutes(Math.Pow(2, Attempts)) : null;
    }

    public void Retry(DateTime now)
    {
        Attempts = 0;
        UpdatedUtc = now;
        RetryUtc = now;
    }
}
