using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PulseHub.Core.Abstractions;
using PulseHub.Infrastructure.Data;
using PulseHub.Infrastructure.Presence;
using PulseHub.Infrastructure.Users;

namespace PulseHub.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers EF Core (SQLite by default, PostgreSQL when Database:Provider=Postgres),
    /// the store, the in-memory presence tracker and the demo user directory.
    /// Configuration is read lazily so test hosts can override it.
    /// </summary>
    public static IServiceCollection AddPulseHubInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DemoUsersOptions>(o => configuration.GetSection(DemoUsersOptions.Section).Bind(o.Users));

        services.AddDbContext<PulseHubDbContext>((sp, options) =>
        {
            var provider = configuration["Database:Provider"] ?? "Sqlite";
            var connection = configuration.GetConnectionString("PulseHub") ?? "Data Source=pulsehub.db";
            if (provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase))
            {
                options.UseNpgsql(connection);
            }
            else
            {
                options.UseSqlite(connection);
            }
        });

        services.AddScoped<INotificationStore, EfNotificationStore>();
        services.AddSingleton<IPresenceTracker, InMemoryPresenceTracker>();
        services.AddSingleton<IUserDirectory, ConfigUserDirectory>();
        services.AddScoped<DatabaseSeeder>();
        return services;
    }
}
