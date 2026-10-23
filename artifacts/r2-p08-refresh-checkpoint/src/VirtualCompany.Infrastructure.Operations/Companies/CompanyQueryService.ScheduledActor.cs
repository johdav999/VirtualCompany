using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class CompanyQueryService
{
    private async Task<CurrentUserDto?> GetScheduledActorAsync(TestCompanyExecutionEnvelope scheduled, CancellationToken ct)
    {
        var current = TestCompanyExecutionContext.Current;
        if (current?.CompanyId != scheduled.CompanyId || current.Generation != scheduled.Generation || current.ActorUserId != scheduled.ActorUserId ||
            TestCompanyExecutionContext.Lease is not { } lease || _companyContextAccessor.CompanyId != scheduled.CompanyId)
            throw new UnauthorizedAccessException();
        if (!await _dbContext.TestCompanyExecutionAttempts.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == scheduled.CompanyId &&
            x.Id == lease.Id && x.OwnerToken == lease.Owner && x.State == "started", ct)) throw new UnauthorizedAccessException();
        // Expiry/generation are additionally checked by P01 at entry and at the actual business commit/provider call.
        await TestCompanyScheduleService.RequireOwnerAsync(_dbContext, scheduled.CompanyId, scheduled.ActorUserId, ct);
        return await _dbContext.Users.AsNoTracking().Where(x => x.Id == scheduled.ActorUserId)
            .Select(x => new CurrentUserDto(x.Id, x.Email, x.DisplayName, x.AuthProvider, x.AuthSubject, null, null)).SingleOrDefaultAsync(ct);
    }
}
