namespace VirtualCompany.Application.Companies;

public static class TestCompanyExecutionProtection
{
    public static async Task<T> ExecuteAsync<T>(ITestCompanyExternalActionGuard? guard, Guid companyId, string key,
        Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        var current = TestCompanyExecutionContext.Current;
        try { return guard?.ExecutionBoundary is { } boundary
            ? await boundary.ExecuteAsync(new(companyId, current?.CompanyId == companyId ? current.Generation : 0,
                Guid.Empty, key), "send", action, ct)
            : await action(ct); }
        catch (TestCompanyException ex) { throw new VirtualCompany.Application.Mailbox.MailboxProviderExecutionException(ex.Code, ex.Message, false); }
    }
    public static async Task EnsureUnsupportedAllowedAsync(ITestCompanyExternalActionGuard? guard, Guid companyId, CancellationToken ct)
    {
        if (guard is null) return; // Standalone adapter compatibility; the production host registers the scoped guard.
        var decision = await guard.EvaluateDispatchAsync(companyId, TestCompanyActionKind.UnsupportedExternal, ct);
        if (!decision.Allowed) throw new TestCompanyException(decision.ReasonCode, decision.Explanation);
    }

    public static async Task EnsureEmailAllowedAsync(ITestCompanyExternalActionGuard? guard,
        TestCompanyEmailExecutionContext context, string? credential, CancellationToken ct)
    {
        if (guard is null) return;
        var decision = await guard.EvaluateEmailAsync(context, credential, ct);
        if (!decision.Allowed) throw new TestCompanyException(decision.ReasonCode, decision.Explanation);
    }
}
