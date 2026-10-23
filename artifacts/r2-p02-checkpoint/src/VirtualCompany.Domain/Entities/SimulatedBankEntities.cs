namespace VirtualCompany.Domain.Entities;

public sealed class SimulatedBankBinding : ICompanyOwnedEntity
{
    private SimulatedBankBinding() { }
    public SimulatedBankBinding(Guid id, Guid companyId, Guid accountId, long generation, string currency,
        string paymentOutcome, Guid actor, string fingerprint, DateTime now)
    {
        Id = id; CompanyId = companyId; AccountId = accountId; Generation = generation; Currency = currency;
        PaymentOutcome = paymentOutcome; ConfiguredByUserId = actor; Fingerprint = fingerprint; CreatedUtc = now;
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid AccountId { get; private set; }
    public long Generation { get; private set; }
    public string Currency { get; private set; } = null!;
    public string PaymentOutcome { get; private set; } = null!;
    public Guid ConfiguredByUserId { get; private set; }
    public string Fingerprint { get; private set; } = null!;
    public DateTime CreatedUtc { get; private set; }
    public DateTime? RevokedUtc { get; private set; }
    public Guid? ResetId { get; private set; }
    public void Revoke(DateTime now, Guid? resetId = null) { RevokedUtc ??= now; ResetId ??= resetId; }
}

public sealed class SimulatedBankTransaction : ICompanyOwnedEntity
{
    private SimulatedBankTransaction() { }
    public SimulatedBankTransaction(Guid id, Guid companyId, Guid bindingId, string businessKey, decimal amount,
        string currency, DateTime bookedUtc, string reference, string counterparty, string fingerprint, Guid? executionId = null)
    {
        Id = id; CompanyId = companyId; BindingId = bindingId; BusinessKey = businessKey; Amount = amount;
        Currency = currency; BookedUtc = bookedUtc; Reference = reference; Counterparty = counterparty;
        Fingerprint = fingerprint; ExecutionId = executionId;
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid BindingId { get; private set; }
    public string BusinessKey { get; private set; } = null!;
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = null!;
    public DateTime BookedUtc { get; private set; }
    public string Reference { get; private set; } = null!;
    public string Counterparty { get; private set; } = null!;
    public string Fingerprint { get; private set; } = null!;
    public Guid? ExecutionId { get; private set; }
}

public sealed class SimulatedBankPayment : ICompanyOwnedEntity
{
    private SimulatedBankPayment() { }
    public SimulatedBankPayment(Guid executionId, Guid companyId, Guid bindingId, string requestHash, string status, DateTime now)
    { Id = executionId; CompanyId = companyId; BindingId = bindingId; RequestHash = requestHash; Status = status; CreatedUtc = now; }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid BindingId { get; private set; }
    public string RequestHash { get; private set; } = null!;
    public string Status { get; private set; } = null!;
    public DateTime CreatedUtc { get; private set; }
    public void Complete() => Status = "ACSC";
}
