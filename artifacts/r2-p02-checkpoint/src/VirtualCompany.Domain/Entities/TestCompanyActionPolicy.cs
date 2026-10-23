namespace VirtualCompany.Domain.Entities;

public sealed class TestCompanyActionPolicy : ICompanyOwnedEntity
{
    private TestCompanyActionPolicy() { }
    public TestCompanyActionPolicy(Guid companyId)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company identity is required.");
        CompanyId = companyId;
    }
    public Guid CompanyId { get; private set; }
    public long Revision { get; private set; }
    public bool EmailSendingAllowed { get; private set; }
    public bool EmailDraftsAllowed { get; private set; }
    public Guid ConfiguredByUserId { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public ICollection<TestCompanyApprovedRecipient> Recipients { get; } = new List<TestCompanyApprovedRecipient>();
    public ICollection<TestCompanyApprovedConnection> Connections { get; } = new List<TestCompanyApprovedConnection>();

    public void Configure(Guid userId, bool send, bool draft)
    {
        if (userId == Guid.Empty) throw new ArgumentException("Policy owner is required.");
        EmailSendingAllowed = send;
        EmailDraftsAllowed = draft;
        ConfiguredByUserId = userId;
        Revision = checked(Revision + 1);
        UpdatedUtc = DateTime.UtcNow;
    }
}

public sealed class TestCompanyApprovedRecipient : ICompanyOwnedEntity
{
    private TestCompanyApprovedRecipient() { }
    public TestCompanyApprovedRecipient(Guid companyId, string address) { CompanyId = companyId; Address = address; }
    public Guid CompanyId { get; private set; }
    public string Address { get; private set; } = null!;
}

public sealed class TestCompanyApprovedConnection : ICompanyOwnedEntity
{
    private TestCompanyApprovedConnection() { }
    public TestCompanyApprovedConnection(Guid companyId, Guid connectionId, string provider, string senderAddress, string bindingFingerprint)
    {
        CompanyId = companyId; ConnectionId = connectionId; Provider = provider;
        SenderAddress = senderAddress; BindingFingerprint = bindingFingerprint;
    }
    public Guid CompanyId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public string Provider { get; private set; } = null!;
    public string SenderAddress { get; private set; } = null!;
    public string BindingFingerprint { get; private set; } = null!;
    public void Rebind(string provider, string senderAddress, string fingerprint)
    { Provider = provider; SenderAddress = senderAddress; BindingFingerprint = fingerprint; }
}
