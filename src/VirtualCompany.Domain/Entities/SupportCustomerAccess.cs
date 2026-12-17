namespace VirtualCompany.Domain.Entities;

public sealed class SupportCustomerAccess : ICompanyOwnedEntity
{
    private SupportCustomerAccess() { }
    public SupportCustomerAccess(Guid companyId, Guid caseId, string recipient, DateTime now)
    {
        CompanyId = companyId;
        CaseId = caseId;
        Recipient = recipient;
        Renew(now);
    }

    public Guid CaseId { get; private set; }
    public Guid CompanyId { get; private set; }
    public string Recipient { get; private set; } = null!;
    public Guid Version { get; private set; }
    public DateTime ExpiresUtc { get; private set; }
    public DateTime? RevokedUtc { get; private set; }
    public DateTime? DeliveredUtc { get; private set; }
    public int? Score { get; private set; }
    public DateTime? RatedUtc { get; private set; }
    public void Renew(DateTime now)
    {
        Version = Guid.NewGuid();
        RevokedUtc = null;
        ExpiresUtc = now.AddDays(30);
    }
    public void Revoke(DateTime now) { RevokedUtc = now; Version = Guid.NewGuid(); }
    public void MarkDelivered(DateTime now) => DeliveredUtc ??= now;
    public void Rate(int score, DateTime now)
    {
        if (score is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(score));
        if (Score.HasValue && Score != score) throw new InvalidOperationException("already_rated");
        Score = score;
        RatedUtc ??= now;
    }
}
