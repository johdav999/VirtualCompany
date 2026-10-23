using VirtualCompany.Application.Companies;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Tenancy;

// Provider-specific credential/organisation verification stays in its owning adapter.
// Merely labelling a connection "sandbox" never grants execution permission.
public sealed class TestCompanyProviderBindingPolicy(ITestCompanyExecutionBoundary execution,
    IEnumerable<ITestCompanyProviderBindingVerifier> verifiers) : ITestCompanyProviderBindingPolicy
{
    public async Task<TestCompanyProviderBindingDecision> EvaluateAsync(TestCompanyProviderBindingRequest request, CancellationToken ct)
    {
        await execution.CheckAsync(request.CompanyId, request.Generation, ct);
        TestCompanyProviderBindingDecision Deny(string reason) => new(false, request.Mode, request.Provider, request.ConnectionId,
            request.OrganisationId, null, reason);
        if (request.Mode is not ("simulated" or "sandbox") || request.ConnectionId == Guid.Empty)
            return Deny("test_company_provider_mode_unsupported");
        var candidates = verifiers.Where(x => x.Provider == request.Provider).ToArray();
        if (candidates.Length != 1) return Deny("test_company_provider_unavailable");
        var verified = await candidates[0].VerifyAsync(request, ct);
        if (!verified.Allowed) return verified;
        if (verified.Provider != request.Provider || verified.Mode != request.Mode || verified.ConnectionId != request.ConnectionId ||
            verified.OrganisationId != request.OrganisationId || string.IsNullOrWhiteSpace(verified.BindingFingerprint) ||
            verified.BindingFingerprint != request.BindingFingerprint)
            return Deny("test_company_provider_binding_changed");
        // This decision establishes the binding only; owning execution still checks ordinary approval.
        return verified;
    }
}
