using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using PulseHub.Api.Auth;
using PulseHub.Api.RateLimiting;
using PulseHub.Core.Contracts;
using PulseHub.Core.Services;

namespace PulseHub.Api.Endpoints;

public static class ApiEndpoints
{
    /// <summary>Outer limit on the request body; the payload itself is checked against PulseHub:MaxPayloadBytes.</summary>
    private const long MaxRequestBodyBytes = 64 * 1024;

    private static string UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimNames.Subject)!;

    public static IEndpointRouteBuilder MapApiEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        // Publishing
        var events = api.MapGroup("/events").WithTags("Events").RequireAuthorization(Policies.Publisher);

        events.MapPost("", async (PublishEventRequest request, ClaimsPrincipal user, NotificationService service, CancellationToken ct) =>
            {
                var result = await service.PublishAsync(UserId(user), request, ct);
                return Results.Created($"/api/events/{result.Event.Id}", result);
            })
            .RequireRateLimiting(PublishRateLimiting.Policy)
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBodyBytes))
            .WithSummary("Publish an event to a topic (publisher role).")
            .WithDescription("Stored first, then pushed over SignalR to the topic group, or only to targetUserIds when given. Rate-limited per publisher.")
            .Produces<PublishResult>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        events.MapGet("/{id:long}", (long id, NotificationService service, CancellationToken ct) => service.GetEventAsync(id, ct))
            .WithSummary("Get a stored event by id (publisher role).")
            .Produces<EventDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Topics and presence (any signed-in user)
        api.MapGet("/topics", (NotificationService service, CancellationToken ct) => service.GetTopicsAsync(ct))
            .WithTags("Topics")
            .WithSummary("List topics with subscriber counts and who is online.");

        api.MapGet("/presence/{topic}", (string topic, NotificationService service, CancellationToken ct) => service.GetPresenceAsync(topic, ct))
            .WithTags("Topics")
            .WithSummary("Subscribers of a topic that currently have at least one live connection.");

        // The signed-in subscriber's own subscriptions and inbox
        var me = api.MapGroup("/me").WithTags("Me (subscriber)").RequireAuthorization(Policies.Subscriber);

        me.MapGet("/subscriptions", (ClaimsPrincipal user, NotificationService service, CancellationToken ct) =>
                service.GetSubscriptionsAsync(UserId(user), ct))
            .WithSummary("Topics I am subscribed to.");

        me.MapPut("/subscriptions/{topic}", (string topic, ClaimsPrincipal user, NotificationService service, CancellationToken ct) =>
                service.SubscribeAsync(UserId(user), topic, ct))
            .WithSummary("Subscribe to a topic. Idempotent. Live connections join the topic group at once.")
            .ProducesValidationProblem();

        me.MapDelete("/subscriptions/{topic}", (string topic, ClaimsPrincipal user, NotificationService service, CancellationToken ct) =>
                service.UnsubscribeAsync(UserId(user), topic, ct))
            .WithSummary("Unsubscribe from a topic. Idempotent.")
            .ProducesValidationProblem();

        me.MapGet("/events", (ClaimsPrincipal user, NotificationService service, CancellationToken ct,
                    long sinceId = 0, bool unreadOnly = false, int? limit = null) =>
                service.GetInboxAsync(UserId(user), sinceId, unreadOnly, limit, ct))
            .WithSummary("My inbox, oldest first, after sinceId. Same data as the hub's GetMissed.");

        me.MapGet("/unread", (ClaimsPrincipal user, NotificationService service, CancellationToken ct) =>
                service.GetUnreadAsync(UserId(user), ct))
            .WithSummary("Unread count, total and per topic.");

        me.MapPost("/events/read", (MarkReadRequest request, ClaimsPrincipal user, NotificationService service, CancellationToken ct) =>
                service.MarkReadAsync(UserId(user), request, ct))
            .WithSummary("Acknowledge events: by id, everything up to an id, or both.")
            .ProducesValidationProblem();

        return app;
    }
}
