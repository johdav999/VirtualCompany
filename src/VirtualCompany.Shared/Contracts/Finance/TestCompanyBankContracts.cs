namespace VirtualCompany.Shared.Contracts.Finance;

public sealed record ConfigureSimulatedBankRequest(Guid AccountId, long Generation, string Currency,
    string PaymentOutcome = "completed");
public sealed record SimulatedBankInput(string BusinessKey, decimal Amount, string Currency,
    DateTime BookedUtc, string Reference, string Counterparty);
public sealed record InsertSimulatedBankInputsRequest(Guid BindingId, long Generation, IReadOnlyList<SimulatedBankInput> Inputs);
public sealed record SimulatedBankBindingDto(Guid Id, Guid ConnectionId, Guid AccountId, long Generation,
    string Currency, string PaymentOutcome, bool Revoked, string Fingerprint,
    string Mode = "simulated", string Provider = "test-company-simulated", bool Available = true, string ReasonCode = "simulated_binding_verified");
public sealed record SimulatedBankTransactionDto(Guid Id, string BusinessKey, decimal Amount, string Currency,
    DateTime BookedUtc, string Reference, string Counterparty, Guid? ExecutionId, string Mode = "simulated");
public sealed record SimulatedBankSetupDto(IReadOnlyList<SimulatedBankBindingDto> Bindings,
    string Mode = "simulated", string Provider = "test-company-simulated", int MaximumInputs = 100,
    decimal MaximumAmount = 1000000, string ExternalSandboxStatus = "unavailable");
