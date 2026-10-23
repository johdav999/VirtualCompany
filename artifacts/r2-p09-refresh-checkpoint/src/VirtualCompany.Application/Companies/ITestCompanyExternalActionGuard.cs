namespace VirtualCompany.Application.Companies;

public interface ITestCompanyExternalActionGuard
{
    ITestCompanyExecutionBoundary? ExecutionBoundary => null;
    Task<bool> IsBlockedAsync(Guid companyId, CancellationToken cancellationToken);
    Task<TestCompanyActionDecision> EvaluateDispatchAsync(Guid companyId, TestCompanyActionKind kind, CancellationToken cancellationToken);
    Task<TestCompanyActionDecision> EvaluateEmailAsync(TestCompanyEmailExecutionContext context, string? credential, CancellationToken cancellationToken);
}
