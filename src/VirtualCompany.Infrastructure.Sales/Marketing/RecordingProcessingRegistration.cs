using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VirtualCompany.Application.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

public static class RecordingProcessingRegistration
{
    public static IServiceCollection AddMarketingRecordingProcessing(this IServiceCollection services)
    {
        services.TryAddSingleton<RecordingProcessingStore>();
        services.TryAddSingleton<IRecordingProcessingService>(provider => provider.GetRequiredService<RecordingProcessingStore>());
        services.AddHostedService<RecordingProcessingWorker>();
        return services;
    }
}
