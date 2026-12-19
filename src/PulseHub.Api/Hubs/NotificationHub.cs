using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using PulseHub.Core;
using PulseHub.Core.Abstractions;
using PulseHub.Core.Contracts;
using PulseHub.Core.Domain;
using PulseHub.Core.Services;

namespace PulseHub.Api.Hubs;

/// <summary>Messages the server sends to clients.</summary>
public interface INotificationClient
{
    Task Event(EventDto notification);

    Task Unread(UnreadSummary summary);

    Task Presence(PresenceSnapshot snapshot);
}

/// <summary>
/// Clients connect with ?access_token=JWT. On connect the connection joins one group per
/// subscribed topic. After a reconnect the client calls GetMissed(lastSeenId) to catch up.
/// </summary>
[Authorize]
public sealed class NotificationHub(NotificationService service, IPresenceTracker presence) : Hub<INotificationClient>
{
    public static string GroupFor(string topic) => $"topic:{topic}";

    private string UserId => Context.UserIdentifier ?? throw new HubException("Token has no subject.");

    public override async Task OnConnectedAsync()
    {
        var firstConnection = presence.Connect(UserId, Context.ConnectionId);
        var topics = await service.GetSubscriptionsAsync(UserId);
        foreach (var topic in topics)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(topic));
        }

        if (firstConnection)
        {
            await service.BroadcastPresenceAsync(topics);
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (presence.Disconnect(UserId, Context.ConnectionId))
        {
            await service.BroadcastPresenceAsync(await service.GetSubscriptionsAsync(UserId));
        }

        await base.OnDisconnectedAsync(exception);
    }

    [Authorize(Roles = Roles.Subscriber)]
    public Task<IReadOnlyList<string>> Subscribe(string topic) => service.SubscribeAsync(UserId, topic);

    [Authorize(Roles = Roles.Subscriber)]
    public Task<IReadOnlyList<string>> Unsubscribe(string topic) => service.UnsubscribeAsync(UserId, topic);

    public Task<IReadOnlyList<string>> GetSubscriptions() => service.GetSubscriptionsAsync(UserId);

    /// <summary>Catch-up after a reconnect: events delivered after <paramref name="sinceEventId"/>, oldest first.</summary>
    public Task<IReadOnlyList<EventDto>> GetMissed(long sinceEventId) => service.GetMissedAsync(UserId, sinceEventId);

    public Task<UnreadSummary> GetUnread() => service.GetUnreadAsync(UserId);

    /// <summary>Mark events as read. Returns the new unread summary (also pushed to the user's other connections).</summary>
    public Task<UnreadSummary> Ack(long[] eventIds) => service.MarkReadAsync(UserId, new MarkReadRequest(eventIds, null));

    public Task<UnreadSummary> MarkAllRead() => service.MarkReadAsync(UserId, new MarkReadRequest(null, long.MaxValue));

    public Task<PresenceSnapshot> GetPresence(string topic) => service.GetPresenceAsync(topic);
}

/// <summary>Turns domain exceptions into HubException so clients see a useful message.</summary>
public sealed class DomainExceptionHubFilter : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext context, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        try
        {
            return await next(context);
        }
        catch (ValidationFailedException ex)
        {
            throw new HubException(string.Join(" ", ex.Errors.SelectMany(e => e.Value)));
        }
        catch (NotFoundException ex)
        {
            throw new HubException(ex.Message);
        }
    }
}

public sealed class SignalRNotifier(IHubContext<NotificationHub, INotificationClient> hub, IPresenceTracker presence) : IRealtimeNotifier
{
    public Task PublishToTopicAsync(string topic, EventDto notification, CancellationToken ct = default) =>
        hub.Clients.Group(NotificationHub.GroupFor(topic)).Event(notification);

    public Task PublishToUsersAsync(IReadOnlyCollection<string> userIds, EventDto notification, CancellationToken ct = default) =>
        hub.Clients.Users(userIds).Event(notification);

    public Task UnreadChangedAsync(string userId, UnreadSummary summary, CancellationToken ct = default) =>
        hub.Clients.User(userId).Unread(summary);

    public Task PresenceChangedAsync(PresenceSnapshot snapshot, CancellationToken ct = default) =>
        hub.Clients.Group(NotificationHub.GroupFor(snapshot.Topic)).Presence(snapshot);

    public async Task JoinTopicAsync(string userId, string topic, CancellationToken ct = default)
    {
        foreach (var connection in presence.GetConnections(userId))
        {
            await hub.Groups.AddToGroupAsync(connection, NotificationHub.GroupFor(topic), ct);
        }
    }

    public async Task LeaveTopicAsync(string userId, string topic, CancellationToken ct = default)
    {
        foreach (var connection in presence.GetConnections(userId))
        {
            await hub.Groups.RemoveFromGroupAsync(connection, NotificationHub.GroupFor(topic), ct);
        }
    }
}
