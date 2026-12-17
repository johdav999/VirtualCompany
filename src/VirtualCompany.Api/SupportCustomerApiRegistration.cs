using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace VirtualCompany.Api;

public static class SupportCustomerApiRegistration
{
    public const string AccessPolicy = "support-customer-access";

    public static IServiceCollection AddSupportCustomerApi(this IServiceCollection services) =>
        services.AddRateLimiter(options => options.AddPolicy(AccessPolicy, context =>
            RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 240,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true
                })));
}
