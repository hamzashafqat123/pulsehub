using Microsoft.AspNetCore.SignalR;
using Microsoft.OpenApi.Models;
using PulseHub.Api.Auth;
using PulseHub.Api.Endpoints;
using PulseHub.Api.Errors;
using PulseHub.Api.Hubs;
using PulseHub.Api.RateLimiting;
using PulseHub.Core;
using PulseHub.Core.Abstractions;
using PulseHub.Infrastructure;
using PulseHub.Infrastructure.Data;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.Configure<PulseHubOptions>(config.GetSection(PulseHubOptions.Section));
builder.Services.AddPulseHubCore();
builder.Services.AddPulseHubInfrastructure(config);
builder.Services.AddPulseHubAuth(config);
builder.Services.AddPublishRateLimiting(config);
builder.Services.AddSingleton<IRealtimeNotifier, SignalRNotifier>();

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<DomainExceptionHandler>();

var signalR = builder.Services.AddSignalR(o =>
{
    o.MaximumReceiveMessageSize = 32 * 1024;
    o.EnableDetailedErrors = builder.Environment.IsDevelopment();
    o.AddFilter<DomainExceptionHubFilter>();
});

// Scale-out: with several app instances, set Redis:ConnectionString and SignalR group/user
// messages flow through Redis pub/sub. Not needed (or used) for a single local instance.
var redis = config["Redis:ConnectionString"];
if (!string.IsNullOrWhiteSpace(redis))
{
    signalR.AddStackExchangeRedis(redis, o => o.Configuration.ChannelPrefix = RedisChannel.Literal("pulsehub"));
}

builder.Services.AddHealthChecks().AddDbContextCheck<PulseHubDbContext>("database");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "PulseHub API",
        Version = "v1",
        Description = "Publish events over REST; subscribers receive them over SignalR at /hubs/notifications. "
            + "Get a demo token from POST /auth/token, then click Authorize.",
    });
    var scheme = new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" },
    };
    o.AddSecurityDefinition("Bearer", scheme);
    o.AddSecurityRequirement(new OpenApiSecurityRequirement { [scheme] = [] });
});

var app = builder.Build();

// `dotnet run --project src/PulseHub.Api -- seed` resets the database with demo data and exits.
using (var scope = app.Services.CreateScope())
{
    var seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
    if (args.Contains("seed", StringComparer.OrdinalIgnoreCase))
    {
        await seeder.SeedAsync(reset: true);
        Console.WriteLine("Database reset and seeded with demo data.");
        return;
    }

    if (config.GetValue<bool>("Seed:OnStartup"))
    {
        await seeder.SeedAsync(reset: false);
    }
    else
    {
        await seeder.EnsureSchemaAsync();
    }
}

app.UseExceptionHandler();
app.UseStatusCodePages();

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.UseSwagger();
app.UseSwaggerUI(o => o.DocumentTitle = "PulseHub API");

app.MapHealthChecks("/health");
app.MapAuthEndpoints();
app.MapApiEndpoints();
app.MapHub<NotificationHub>(AuthSetup.HubPath);

app.Run();

public partial class Program;
