using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Finance;

namespace VirtualCompany.Infrastructure.Finance;

public static class XeroInvoiceExportRegistration
{
    public static IServiceCollection AddXeroInvoiceExports(this IServiceCollection services)
    {
        services.AddScoped<IXeroInvoiceExportService, XeroInvoiceExportService>();
        services.AddHttpClient("Xero.InvoiceExport", client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        return services;
    }
}
