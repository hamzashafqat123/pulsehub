using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PulseHub.Core.Abstractions;
using PulseHub.Core.Contracts;
using PulseHub.Core.Domain;

namespace PulseHub.Core.Services;

/// <summary>
/// The application core: publish, route, persist, push, and the per-user inbox
/// (unread state and catch-up). Used by both the REST endpoints and the SignalR hub.
/// </summary>
public sealed class NotificationService(
    INotificationStore store,
    IRealtimeNotifier notifier,
    IPresenceTracker presence,
    PublishRequestValidator validator,
    IOptions<PulseHubOptions> options,
    TimeProvider clock,
    ILogger<NotificationService> logger)
{
    /// <summary>
    /// Validates, resolves recipients, stores the event plus one delivery per recipient,
    /// then pushes it. Storage happens first: if the push fails or a client is offline,
    /// the client still gets the event through <see cref="GetMissedAsync"/>.
    /// </summary>
    public async Task<PublishResult> PublishAsync(string publisherId, PublishEventRequest request, CancellationToken ct = default)
    {
        var valid = validator.Validate(request);
        var targeted = valid.TargetUserIds.Count > 0;

        // Routing: targeted events go only to the named users; otherwise to every topic subscriber.
        IReadOnlyList<string> recipients = targeted
            ? valid.TargetUserIds
            : await store.GetSubscribersAsync(valid.Topic, ct);

        var stored = await store.AddEventAsync(new NotificationEvent
        {
            Topic = valid.Topic,
            Type = valid.Type,
            Severity = valid.Severity,
            PayloadJson = valid.PayloadJson,
            PublisherId = publisherId,
            IsTargeted = targeted,
            CreatedAt = clock.GetUtcNow().UtcDateTime,
        }, recipients, ct);

        var dto = ToDto(stored, readAt: null);
        try
        {
            if (targeted)
            {
                await notifier.PublishToUsersAsync(recipients, dto, ct);
            }
            else
            {
                await notifier.PublishToTopicAsync(valid.Topic, dto, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The event is already stored; clients recover it with GetMissed on reconnect.
            logger.LogWarning(ex, "Realtime push failed for event {EventId}", stored.Id);
        }

        return new PublishResult(dto, recipients.Count);
    }

    public async Task<EventDto> GetEventAsync(long id, CancellationToken ct = default)
    {
        var e = await store.GetEventAsync(id, ct) ?? throw new NotFoundException($"Event {id} was not found.");
        return ToDto(e, readAt: null);
    }

    /// <summary>Everything delivered to the user after <paramref name="sinceEventId"/>, oldest first.</summary>
    public Task<IReadOnlyList<EventDto>> GetMissedAsync(string userId, long sinceEventId, CancellationToken ct = default) =>
        GetInboxAsync(userId, sinceEventId, unreadOnly: false, limit: null, ct);

    public async Task<IReadOnlyList<EventDto>> GetInboxAsync(string userId, long sinceEventId, bool unreadOnly, int? limit, CancellationToken ct = default)
    {
        if (sinceEventId < 0)
        {
            throw ValidationFailedException.For("sinceEventId", "Must be zero or greater.");
        }

        var max = options.Value.MaxBatch;
        var take = Math.Clamp(limit ?? max, 1, max);
        var rows = await store.GetInboxAsync(userId, sinceEventId, unreadOnly, take, ct);
        return rows.Select(r => ToDto(r.Event, r.ReadAt)).ToList();
    }

    public Task<UnreadSummary> GetUnreadAsync(string userId, CancellationToken ct = default) =>
        store.GetUnreadAsync(userId, ct);

    /// <summary>Marks events read and tells the user's other connections (tabs/devices) the new count.</summary>
    public async Task<UnreadSummary> MarkReadAsync(string userId, MarkReadRequest request, CancellationToken ct = default)
    {
        var ids = request.EventIds ?? [];
        if (ids.Length == 0 && request.UpToEventId is null)
        {
            throw ValidationFailedException.For("eventIds", "Provide eventIds, upToEventId, or both.");
        }

        if (ids.Length > options.Value.MaxBatch)
        {
            throw ValidationFailedException.For("eventIds", $"At most {options.Value.MaxBatch} ids per call.");
        }

        var changed = await store.MarkReadAsync(userId, ids, request.UpToEventId, clock.GetUtcNow().UtcDateTime, ct);
        var summary = await store.GetUnreadAsync(userId, ct);
        if (changed > 0)
        {
            await notifier.UnreadChangedAsync(userId, summary, ct);
        }

        return summary;
    }

    public Task<IReadOnlyList<string>> GetSubscriptionsAsync(string userId, CancellationToken ct = default) =>
        store.GetSubscriptionsAsync(userId, ct);

    public async Task<IReadOnlyList<string>> SubscribeAsync(string userId, string? topic, CancellationToken ct = default)
    {
        var name = validator.RequireTopic(topic);
        if (await store.AddSubscriptionAsync(userId, name, clock.GetUtcNow().UtcDateTime, ct))
        {
            await notifier.JoinTopicAsync(userId, name, ct);
            await BroadcastPresenceAsync([name], ct);
        }

        return await store.GetSubscriptionsAsync(userId, ct);
    }

    public async Task<IReadOnlyList<string>> UnsubscribeAsync(string userId, string? topic, CancellationToken ct = default)
    {
        var name = validator.RequireTopic(topic);
        if (await store.RemoveSubscriptionAsync(userId, name, ct))
        {
            await notifier.LeaveTopicAsync(userId, name, ct);
            await BroadcastPresenceAsync([name], ct);
        }

        return await store.GetSubscriptionsAsync(userId, ct);
    }

    /// <summary>Online users for a topic: subscribers of the topic with at least one live connection.</summary>
    public async Task<PresenceSnapshot> GetPresenceAsync(string? topic, CancellationToken ct = default)
    {
        var name = validator.RequireTopic(topic);
        var subscribers = await store.GetSubscribersAsync(name, ct);
        return new PresenceSnapshot(name, subscribers.Where(presence.IsOnline).Order(StringComparer.Ordinal).ToList());
    }

    public async Task<IReadOnlyList<TopicInfo>> GetTopicsAsync(CancellationToken ct = default)
    {
        var counts = await store.GetSubscriberCountsAsync(ct);
        var result = new List<TopicInfo>();
        foreach (var topic in options.Value.EffectiveTopics)
        {
            var snapshot = await GetPresenceAsync(topic, ct);
            result.Add(new TopicInfo(topic, counts.GetValueOrDefault(topic), snapshot.OnlineUsers));
        }

        return result;
    }

    public async Task BroadcastPresenceAsync(IEnumerable<string> topics, CancellationToken ct = default)
    {
        foreach (var topic in topics)
        {
            await notifier.PresenceChangedAsync(await GetPresenceAsync(topic, ct), ct);
        }
    }

    private static EventDto ToDto(NotificationEvent e, DateTime? readAt)
    {
        using var doc = JsonDocument.Parse(e.PayloadJson);
        return new EventDto(
            e.Id,
            e.Topic,
            e.Type,
            e.Severity,
            doc.RootElement.Clone(),
            e.PublisherId,
            e.IsTargeted,
            DateTime.SpecifyKind(e.CreatedAt, DateTimeKind.Utc),
            readAt is not null);
    }
}
