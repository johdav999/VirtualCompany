using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Application.Companies;

public interface ITestCompanyPolicyService
{
    Task<TestCompanyPolicyDto> GetAsync(Guid companyId, CancellationToken cancellationToken);
    Task<TestCompanyPolicyDto> UpdateAsync(Guid companyId, UpdateTestCompanyPolicyRequest request, CancellationToken cancellationToken);
}

public enum TestCompanyActionKind { InternalWorkflow, EmailDispatch, UnsupportedExternal, SimulatedPaymentDispatch }

public sealed record TestCompanyActionDecision(bool Allowed, string ReasonCode, string Explanation);

// Contains no credentials. The ephemeral credential is a separate argument and is never audited or persisted.
public sealed record TestCompanyEmailExecutionContext(Guid CompanyId, Guid ConnectionId, string Provider,
    IReadOnlyCollection<string> Recipients, bool CreateDraft = false, string? SenderAddress = null,
    string? TransportFingerprint = null);
