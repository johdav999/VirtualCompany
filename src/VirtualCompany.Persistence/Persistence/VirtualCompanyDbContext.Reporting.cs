using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Infrastructure.Persistence;
public sealed partial class VirtualCompanyDbContext
{
    public DbSet<ReportRun> ReportRuns => Set<ReportRun>();
    public DbSet<ReportArtifact> ReportArtifacts => Set<ReportArtifact>();
    public DbSet<ReportSchedule> ReportSchedules => Set<ReportSchedule>();
}
