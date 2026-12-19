using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PulseHub.Api.Auth;

namespace PulseHub.Api.RateLimiting;

public sealed class RateLimitSettings
{
    public const string Section = "RateLimiting";

    /// <summary>Events one publisher may send per window.</summary>
    public int PublishPermitLimit { get; set; } = 120;

    public int PublishWindowSeconds { get; set; } = 60;
}

public static class PublishRateLimiting
{
    public const string Policy = "per-publisher";

    /// <summary>Fixed-window limit partitioned by the publisher's user id (JWT sub), using the built-in rate limiter.</summary>
    public static IServiceCollection AddPublishRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RateLimitSettings>(configuration.GetSection(RateLimitSettings.Section));
        services.AddRateLimiter(options =>
        {
            options.AddPolicy(Policy, context =>
            {
                var settings = context.RequestServices.GetRequiredService<IOptions<RateLimitSettings>>().Value;
                var key = context.User.FindFirst(ClaimNames.Subject)?.Value
                    ?? context.Connection.RemoteIpAddress?.ToString()
                    ?? "anonymous";
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.PublishPermitLimit,
                    Window = TimeSpan.FromSeconds(settings.PublishWindowSeconds),
                    QueueLimit = 0,
                });
            });

            options.OnRejected = async (context, ct) =>
            {
                var http = context.HttpContext;
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                var problems = http.RequestServices.GetRequiredService<IProblemDetailsService>();
                await problems.WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = http,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Too many events.",
                        Detail = "This publisher exceeded its event rate limit. Retry after the window resets.",
                    },
                });
            };
        });

        return services;
    }
}
