using VirtualCompany.Application.Auth;

namespace VirtualCompany.Infrastructure.Auth;

// Only server-side continuations with a verified persisted origin may bind this scope.
public sealed class PersistedCompanyActorScope(ICompanyExecutionScopeFactory? tenantScopes = null)
{
    private readonly AsyncLocal<Actor?> _current = new();

    public Guid? GetUserId(Guid? companyId) => _current.Value is { } actor && actor.CompanyId == companyId
        ? actor.UserId : null;

    public IDisposable Begin(Guid companyId, Guid userId)
    {
        var tenant = tenantScopes?.BeginScope(companyId);
        var previous = _current.Value;
        _current.Value = new(companyId, userId);
        return new Restore(() =>
        {
            _current.Value = previous;
            tenant?.Dispose();
        });
    }

    private sealed record Actor(Guid CompanyId, Guid UserId);
    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
