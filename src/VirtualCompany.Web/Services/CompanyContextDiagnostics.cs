namespace VirtualCompany.Web.Services;

public sealed class CompanyContextDiagnostics(ILogger<CompanyContextDiagnostics> logger)
{
    public Guid ScopeId { get; } = Guid.NewGuid();
    public ILogger Logger => logger;
    public bool Enabled => logger.IsEnabled(LogLevel.Debug);

    public IDisposable? BeginScope() =>
        Enabled ? logger.BeginScope("Company context {ScopeId}", ScopeId) : null;
}
