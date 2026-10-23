namespace VirtualCompany.Domain.Entities;

// Provider messages and cursor history survive. This connection can never read again,
// even if reconnect changes its status or obtains a fresh token.
public sealed class TestCompanyMailboxResetBarrier : ICompanyOwnedEntity
{
    private TestCompanyMailboxResetBarrier() { }
    public TestCompanyMailboxResetBarrier(Guid company, Guid connection, Guid reset, long generation, DateTime cutoff)
    { CompanyId = company; MailboxConnectionId = connection; ResetId = reset; Generation = generation; CutoffUtc = cutoff; }
    public Guid CompanyId { get; private set; }
    public Guid MailboxConnectionId { get; private set; }
    public Guid ResetId { get; private set; }
    public long Generation { get; private set; }
    public DateTime CutoffUtc { get; private set; }
}
