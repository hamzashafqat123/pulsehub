using PulseHub.Core;
using PulseHub.Core.Abstractions;

namespace PulseHub.Api.Auth;

public sealed record TokenRequest(string? Username);

public sealed record DemoUserDto(string Id, string DisplayName, IReadOnlyList<string> Roles);

public sealed record TokenResponse(string AccessToken, string TokenType, int ExpiresIn, DemoUserDto User);

/// <summary>
/// DEMO ONLY. Issues a token for any configured demo user, with no password.
/// It exists so reviewers can try the API and the demo page without an identity provider.
/// Turned on by Auth:EnableDemoTokens (true in Development and in docker-compose, false otherwise).
/// In production, tokens would come from a real identity provider and this endpoint would not exist.
/// </summary>
public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth").WithTags("Auth (demo only)").AllowAnonymous();

        group.MapPost("/token", (TokenRequest request, IConfiguration config, IUserDirectory users, JwtTokenService tokens) =>
            {
                if (!config.GetValue<bool>("Auth:EnableDemoTokens"))
                {
                    return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Demo tokens are disabled.");
                }

                var user = users.Find(request.Username?.Trim() ?? "")
                    ?? throw ValidationFailedException.For("username",
                        $"Unknown demo user. Try one of: {string.Join(", ", users.All.Select(u => u.Id))}.");

                return Results.Ok(new TokenResponse(
                    tokens.Issue(user),
                    "Bearer",
                    (int)tokens.Lifetime.TotalSeconds,
                    new DemoUserDto(user.Id, user.DisplayName, user.Roles)));
            })
            .WithSummary("DEMO ONLY: get a JWT for a demo user (no password).")
            .WithDescription("Enabled only when Auth:EnableDemoTokens is true. Demo users: alice (publisher), bob and carol (subscriber), dana (both).")
            .Produces<TokenResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/demo-users", (IConfiguration config, IUserDirectory users) =>
                config.GetValue<bool>("Auth:EnableDemoTokens")
                    ? Results.Ok(users.All.Select(u => new DemoUserDto(u.Id, u.DisplayName, u.Roles)))
                    : Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Demo tokens are disabled."))
            .WithSummary("DEMO ONLY: list the demo users and their roles.")
            .Produces<DemoUserDto[]>();

        return app;
    }
}
