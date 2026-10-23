using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

public sealed partial class VirtualCompanyDbContext
{
    public DbSet<TestCompanySchedule> TestCompanySchedules => Set<TestCompanySchedule>();
    public DbSet<TestCompanyScheduleOccurrence> TestCompanyScheduleOccurrences => Set<TestCompanyScheduleOccurrence>();
}
