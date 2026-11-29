using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Support;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportDiscordBackgroundService(IServiceScopeFactory scopes, IOptionsMonitor<SupportDiscordOptions> options,
    ILogger<SupportDiscordBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (options.CurrentValue.Configured)
            {
                try { using var scope = scopes.CreateScope(); await scope.ServiceProvider.GetRequiredService<ISupportDiscordProcessor>().ProcessAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception ex) { logger.LogWarning("Discord support work could not complete; category {Category}.", ex.GetType().Name); }
            }
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }
}

internal sealed class SupportDiscordIntakeBackgroundService(IServiceScopeFactory scopes,
    IOptionsMonitor<SupportDiscordOptions> options, ILogger<SupportDiscordIntakeBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (options.CurrentValue.Configured)
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<SupportDiscordChannelIntake>().ProcessAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception ex) { logger.LogWarning("Automatic Discord intake could not complete; category {Category}.", ex.GetType().Name); }
            }
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }
}
