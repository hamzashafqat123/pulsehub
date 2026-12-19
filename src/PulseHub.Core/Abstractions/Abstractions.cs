using PulseHub.Core.Contracts;
using PulseHub.Core.Domain;

namespace PulseHub.Core.Abstractions;

/// <summary>Persistence for events, deliveries (per-user inbox) and subscriptions.</summary>
public interface INotificationStore
{
    /// <summary>Stores the event and one delivery row per recipient in a single unit of work.</summary>
    Task<NotificationEvent> AddEventAsync(NotificationEvent notification, IReadOnlyCollection<string> recipientIds, CancellationToken ct = default);

    Task<NotificationEvent?> GetEventAsync(long id, CancellationToken ct = default);

    Task<IReadOnlyList<InboxEntry>> GetInboxAsync(string userId, long sinceEventId, bool unreadOnly, int limit, CancellationToken ct = default);

    /// <summary>Marks matching unread deliveries as read. Returns how many rows changed.</summary>
    Task<int> MarkReadAsync(string userId, IReadOnlyCollection<long> eventIds, long? upToEventId, DateTime readAt, CancellationToken ct = default);

    Task<UnreadSummary> GetUnreadAsync(string userId, CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetSubscribersAsync(string topic, CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetSubscriptionsAsync(string userId, CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, int>> GetSubscriberCountsAsync(CancellationToken ct = default);

    Task<bool> AddSubscriptionAsync(string userId, string topic, DateTime at, CancellationToken ct = default);

    Task<bool> RemoveSubscriptionAsync(string userId, string topic, CancellationToken ct = default);
}

/// <summary>
/// Pushes to connected clients. Implemented with SignalR in the API layer, so the core
/// never depends on transport details (and a Redis backplane is a pure config change).
/// </summary>
public interface IRealtimeNotifier
{
    Task PublishToTopicAsync(string topic, EventDto notification, CancellationToken ct = default);

    Task PublishToUsersAsync(IReadOnlyCollection<string> userIds, EventDto notification, CancellationToken ct = default);

    Task UnreadChangedAsync(string userId, UnreadSummary summary, CancellationToken ct = default);

    Task PresenceChangedAsync(PresenceSnapshot snapshot, CancellationToken ct = default);

    /// <summary>Adds every live connection of the user to the topic's group.</summary>
    Task JoinTopicAsync(string userId, string topic, CancellationToken ct = default);

    Task LeaveTopicAsync(string userId, string topic, CancellationToken ct = default);
}

/// <summary>Tracks live connections per user. A user can hold several (tabs, devices).</summary>
public interface IPresenceTracker
{
    /// <summary>Returns true when this is the user's first live connection.</summary>
    bool Connect(string userId, string connectionId);

    /// <summary>Returns true when this was the user's last live connection.</summary>
    bool Disconnect(string userId, string connectionId);

    IReadOnlyCollection<string> GetConnections(string userId);

    bool IsOnline(string userId);
}

public interface IUserDirectory
{
    IReadOnlyList<DemoUser> All { get; }

    DemoUser? Find(string userId);
}
