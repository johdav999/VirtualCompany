using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auth;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed class ReportingWorkerOptions
{
    public bool Enabled { get; set; } = true;
    public int PollIntervalSeconds { get; set; } = 10;
    public int BatchSize { get; set; } = 20;
}

public sealed class ReportingBackgroundService(IServiceScopeFactory scopes, IOptionsMonitor<ReportingWorkerOptions> options,
    TimeProvider clock, ILogger<ReportingBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (options.CurrentValue.Enabled)
            {
                try { await PollAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception error) { logger.LogError("Reporting worker poll failed with {FailureType}. It will retry.", error.GetType().Name); }
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(options.CurrentValue.PollIntervalSeconds, 2, 3600)), clock, stoppingToken);
        }
    }

    public async Task PollAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var batch = Math.Clamp(options.CurrentValue.BatchSize, 1, 100);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        // System polling deliberately selects bounded work across tenants. Execution restores both tenant and actor.
        var schedules = await db.ReportSchedules.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Enabled && x.NextRunUtc <= now).OrderBy(x => x.NextRunUtc).Take(batch)
            .Select(x => new { x.CompanyId, x.OwnerUserId, x.Id }).ToListAsync(ct);
        foreach (var row in schedules)
            await InScopeAsync(row.CompanyId, row.OwnerUserId, service => service.QueueScheduleAsync(row.CompanyId, row.Id, ct), ct);
        var runs = await db.ReportRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(x => (x.Status == "queued" || x.Status == "running") && (x.NextAttemptUtc == null || x.NextAttemptUtc <= now) &&
                (x.LeaseExpiresUtc == null || x.LeaseExpiresUtc <= now)).OrderBy(x => x.CreatedUtc).Take(batch)
            .Select(x => new { x.CompanyId, x.ActorUserId, x.Id }).ToListAsync(ct);
        foreach (var row in runs)
            await InScopeAsync(row.CompanyId, row.ActorUserId, service => service.ExecuteAsync(row.CompanyId, row.Id, ct), ct);
        var completions = await db.ReportRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Status == "completed" && x.CompletionDispatchedUtc == null && x.FailureCode != "report_completion_exhausted" &&
                (x.NextAttemptUtc == null || x.NextAttemptUtc <= now) && (x.LeaseExpiresUtc == null || x.LeaseExpiresUtc <= now))
            .OrderBy(x => x.CompletedUtc).Take(batch).Select(x => new { x.CompanyId, x.ActorUserId, x.Id }).ToListAsync(ct);
        foreach (var row in completions)
            await InScopeAsync(row.CompanyId, row.ActorUserId, service => service.DispatchCompletedAsync(row.CompanyId, row.Id, ct), ct);
    }

    private async Task InScopeAsync(Guid company, Guid actor, Func<ReportingService, Task> execute, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var http = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var previous = http.HttpContext;
        http.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(CurrentUserClaimTypes.UserId, actor.ToString())], "ReportingWorker")), RequestServices = scope.ServiceProvider };
        try
        {
            using var companyScope = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company);
            await execute(scope.ServiceProvider.GetRequiredService<ReportingService>());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        { logger.LogError("Reporting work for company {CompanyId} failed with {FailureType}. Other work will continue.", company, error.GetType().Name); }
        finally { http.HttpContext = previous; }
    }
}
