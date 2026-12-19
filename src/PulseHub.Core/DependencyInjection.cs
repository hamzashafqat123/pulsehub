using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PulseHub.Core.Services;

namespace PulseHub.Core;

public static class DependencyInjection
{
    public static IServiceCollection AddPulseHubCore(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<PublishRequestValidator>();
        services.AddScoped<NotificationService>();
        return services;
    }
}
