using Microsoft.EntityFrameworkCore;
using PulseHub.Core.Abstractions;
using PulseHub.Core.Contracts;
using PulseHub.Core.Domain;

namespace PulseHub.Infrastructure.Data;

public sealed class EfNotificationStore(PulseHubDbContext db) : INotificationStore
{
    public async Task<NotificationEvent> AddEventAsync(NotificationEvent notification, IReadOnlyCollection<string> recipientIds, CancellationToken ct = default)
    {
        // Fan-out on write: one delivery row per recipient, saved with the event in one transaction.
        notification.Deliveries = recipientIds
            .Distinct(StringComparer.Ordinal)
            .Select(u => new Delivery { UserId = u })
            .ToList();
        db.Events.Add(notification);
        await db.SaveChangesAsync(ct);
        return notification;
    }

    public Task<NotificationEvent?> GetEventAsync(long id, CancellationToken ct = default) =>
        db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task<IReadOnlyList<InboxEntry>> GetInboxAsync(string userId, long sinceEventId, bool unreadOnly, int limit, CancellationToken ct = default)
    {
        var query = db.Deliveries.AsNoTracking()
            .Where(d => d.UserId == userId && d.EventId > sinceEventId);
        if (unreadOnly)
        {
            query = query.Where(d => d.ReadAt == null);
        }

        var rows = await query
            .OrderBy(d => d.EventId)
            .Take(limit)
            .Select(d => new { d.Event, d.ReadAt })
            .ToListAsync(ct);
        return rows.Select(r => new InboxEntry(r.Event!, r.ReadAt)).ToList();
    }

    public Task<int> MarkReadAsync(string userId, IReadOnlyCollection<long> eventIds, long? upToEventId, DateTime readAt, CancellationToken ct = default)
    {
        var ids = eventIds.ToArray();
        var upTo = upToEventId ?? 0;
        return db.Deliveries
            .Where(d => d.UserId == userId && d.ReadAt == null && (ids.Contains(d.EventId) || d.EventId <= upTo))
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.ReadAt, readAt), ct);
    }

    public async Task<UnreadSummary> GetUnreadAsync(string userId, CancellationToken ct = default)
    {
        var byTopic = await db.Deliveries.AsNoTracking()
            .Where(d => d.UserId == userId && d.ReadAt == null)
            .GroupBy(d => d.Event!.Topic)
            .Select(g => new { Topic = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Topic, x => x.Count, ct);
        return new UnreadSummary(byTopic.Values.Sum(), byTopic);
    }

    public async Task<IReadOnlyList<string>> GetSubscribersAsync(string topic, CancellationToken ct = default) =>
        await db.Subscriptions.AsNoTracking().Where(s => s.Topic == topic).Select(s => s.UserId).ToListAsync(ct);

    public async Task<IReadOnlyList<string>> GetSubscriptionsAsync(string userId, CancellationToken ct = default) =>
        await db.Subscriptions.AsNoTracking().Where(s => s.UserId == userId).OrderBy(s => s.Topic).Select(s => s.Topic).ToListAsync(ct);

    public async Task<IReadOnlyDictionary<string, int>> GetSubscriberCountsAsync(CancellationToken ct = default) =>
        await db.Subscriptions.AsNoTracking()
            .GroupBy(s => s.Topic)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

    public async Task<bool> AddSubscriptionAsync(string userId, string topic, DateTime at, CancellationToken ct = default)
    {
        if (await db.Subscriptions.AnyAsync(s => s.UserId == userId && s.Topic == topic, ct))
        {
            return false;
        }

        db.Subscriptions.Add(new Subscription { UserId = userId, Topic = topic, CreatedAt = at });
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // Lost a race with a concurrent subscribe for the same pair: already subscribed.
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<bool> RemoveSubscriptionAsync(string userId, string topic, CancellationToken ct = default) =>
        await db.Subscriptions.Where(s => s.UserId == userId && s.Topic == topic).ExecuteDeleteAsync(ct) > 0;
}
