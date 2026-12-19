using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.SignalR;
using PulseHub.Core.Domain;

namespace PulseHub.Api.Auth;

public static class Policies
{
    public const string Publisher = "publisher";
    public const string Subscriber = "subscriber";
}

/// <summary>SignalR addresses users by the JWT "sub" claim.</summary>
public sealed class SubjectUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) => connection.User.FindFirst(ClaimNames.Subject)?.Value;
}

public static class AuthSetup
{
    public const string HubPath = "/hubs/notifications";

    public static IServiceCollection AddPulseHubAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<JwtSettings>(configuration.GetSection(JwtSettings.Section));
        services.AddSingleton<JwtTokenService>();
        services.AddSingleton<IUserIdProvider, SubjectUserIdProvider>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<JwtTokenService>((options, tokens) =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = tokens.ValidationParameters;
                options.Events = new JwtBearerEvents
                {
                    // Browsers cannot set headers on WebSocket requests, so the SignalR client
                    // sends the token as ?access_token=... Accept it only on the hub path.
                    OnMessageReceived = context =>
                    {
                        var token = context.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments(HubPath))
                        {
                            context.Token = token;
                        }

                        return Task.CompletedTask;
                    },
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Publisher, p => p.RequireAuthenticatedUser().RequireRole(Roles.Publisher))
            .AddPolicy(Policies.Subscriber, p => p.RequireAuthenticatedUser().RequireRole(Roles.Subscriber));

        return services;
    }
}
