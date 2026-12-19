using Microsoft.EntityFrameworkCore;
using PulseHub.Core;
using PulseHub.Core.Contracts;

namespace PulseHub.Tests.Unit;

public sealed class NotificationServiceTests : IDisposable
{
    private readonly ServiceHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public async Task Untargeted_event_is_delivered_to_topic_subscribers_only_and_pushed_to_the_topic_group()
    {
        await _h.Service.SubscribeAsync("bob", "orders");
        await _h.Service.SubscribeAsync("carol", "alerts");

        var result = await _h.PublishAsync("orders");

        Assert.Equal(1, result.RecipientCount);
        Assert.False(result.Event.Targeted);
        Assert.Equal(["bob"], await _h.Db.Deliveries.Select(d => d.UserId).ToListAsync());
        var push = Assert.Single(_h.Notifier.TopicPushes);
        Assert.Equal("orders", push.Topic);
        Assert.Empty(_h.Notifier.UserPushes);
    }

    [Fact]
    public async Task Targeted_event_goes_only_to_named_users_even_if_they_are_not_subscribed()
    {
        await _h.Service.SubscribeAsync("bob", "orders");

        var result = await _h.PublishAsync("orders", targets: ["carol"]);

        Assert.True(result.Event.Targeted);
        Assert.Equal(1, result.RecipientCount);
        Assert.Equal(["carol"], await _h.Db.Deliveries.Select(d => d.UserId).ToListAsync());
        var push = Assert.Single(_h.Notifier.UserPushes);
        Assert.Equal(["carol"], push.Users);
        Assert.Empty(_h.Notifier.TopicPushes);
    }

    [Fact]
    public async Task Event_is_stored_even_when_the_realtime_push_fails()
    {
        await _h.Service.SubscribeAsync("bob", "orders");
        _h.Notifier.Fail = true;

        var result = await _h.PublishAsync("orders");

        var missed = await _h.Service.GetMissedAsync("bob", 0);
        Assert.Equal(result.Event.Id, Assert.Single(missed).Id);
    }

    [Fact]
    public async Task GetMissed_returns_only_the_users_events_after_the_given_id_oldest_first()
    {
        await _h.Service.SubscribeAsync("bob", "orders");
        var first = await _h.PublishAsync("orders", "one");
        await _h.PublishAsync("alerts", "not for bob");
        var second = await _h.PublishAsync("orders", "two");
        var third = await _h.PublishAsync("orders", "three");

        var missed = await _h.Service.GetMissedAsync("bob", first.Event.Id);

        Assert.Equal([second.Event.Id, third.Event.Id], missed.Select(e => e.Id));
        Assert.Equal("two", missed[0].Payload.GetProperty("message").GetString());
    }

    [Fact]
    public async Task GetMissed_rejects_negative_ids()
    {
        await Assert.ThrowsAsync<ValidationFailedException>(() => _h.Service.GetMissedAsync("bob", -1));
    }

    [Fact]
    public async Task Unread_counts_are_per_user_and_per_topic_and_drop_when_marked_read()
    {
        await _h.Service.SubscribeAsync("bob", "orders");
        await _h.Service.SubscribeAsync("bob", "alerts");
        await _h.Service.SubscribeAsync("carol", "alerts");
        var o1 = await _h.PublishAsync("orders");
        var o2 = await _h.PublishAsync("orders");
        await _h.PublishAsync("alerts");

        var before = await _h.Service.GetUnreadAsync("bob");
        Assert.Equal(3, before.Total);
        Assert.Equal(2, before.ByTopic["orders"]);
        Assert.Equal(1, before.ByTopic["alerts"]);

        var afterIds = await _h.Service.MarkReadAsync("bob", new MarkReadRequest([o1.Event.Id], null));
        Assert.Equal(2, afterIds.Total);

        var afterUpTo = await _h.Service.MarkReadAsync("bob", new MarkReadRequest(null, o2.Event.Id));
        Assert.Equal(1, afterUpTo.Total);
        Assert.False(afterUpTo.ByTopic.ContainsKey("orders"));

        // Carol's state is untouched by Bob's acks.
        Assert.Equal(1, (await _h.Service.GetUnreadAsync("carol")).Total);
        // Bob's other connections are told about the new count.
        Assert.Equal(2, _h.Notifier.UnreadPushes.Count(p => p.User == "bob"));
    }

    [Fact]
    public async Task Inbox_can_filter_to_unread_and_reports_read_state()
    {
        await _h.Service.SubscribeAsync("bob", "orders");
        var read = await _h.PublishAsync("orders");
        var unread = await _h.PublishAsync("orders");
        await _h.Service.MarkReadAsync("bob", new MarkReadRequest([read.Event.Id], null));

        var all = await _h.Service.GetInboxAsync("bob", 0, unreadOnly: false, limit: null);
        var onlyUnread = await _h.Service.GetInboxAsync("bob", 0, unreadOnly: true, limit: null);

        Assert.True(all.Single(e => e.Id == read.Event.Id).IsRead);
        Assert.Equal(unread.Event.Id, Assert.Single(onlyUnread).Id);
    }

    [Fact]
    public async Task Marking_read_twice_does_not_push_again()
    {
        await _h.Service.SubscribeAsync("bob", "orders");
        var e = await _h.PublishAsync("orders");

        await _h.Service.MarkReadAsync("bob", new MarkReadRequest([e.Event.Id], null));
        await _h.Service.MarkReadAsync("bob", new MarkReadRequest([e.Event.Id], null));

        Assert.Single(_h.Notifier.UnreadPushes);
    }

    [Fact]
    public async Task MarkRead_requires_ids_or_an_upper_bound()
    {
        await Assert.ThrowsAsync<ValidationFailedException>(() =>
            _h.Service.MarkReadAsync("bob", new MarkReadRequest([], null)));
    }

    [Fact]
    public async Task Subscribe_is_idempotent_normalises_case_and_rejects_unknown_topics()
    {
        await _h.Service.SubscribeAsync("bob", "Orders");
        var subs = await _h.Service.SubscribeAsync("bob", "orders");

        Assert.Equal(["orders"], subs);
        Assert.Single(_h.Notifier.Joins);
        await Assert.ThrowsAsync<ValidationFailedException>(() => _h.Service.SubscribeAsync("bob", "payroll"));
    }

    [Fact]
    public async Task Unsubscribed_users_stop_receiving_new_events()
    {
        await _h.Service.SubscribeAsync("bob", "orders");
        await _h.Service.UnsubscribeAsync("bob", "orders");

        var result = await _h.PublishAsync("orders");

        Assert.Equal(0, result.RecipientCount);
        Assert.Empty(await _h.Service.GetMissedAsync("bob", 0));
    }

    [Fact]
    public async Task Presence_lists_online_subscribers_once_regardless_of_connection_count()
    {
        await _h.Service.SubscribeAsync("bob", "alerts");
        await _h.Service.SubscribeAsync("carol", "alerts");
        _h.Presence.Connect("bob", "c1");
        _h.Presence.Connect("bob", "c2");
        _h.Presence.Connect("alice", "c3"); // online but not subscribed

        var snapshot = await _h.Service.GetPresenceAsync("alerts");

        Assert.Equal(["bob"], snapshot.OnlineUsers);
    }
}
