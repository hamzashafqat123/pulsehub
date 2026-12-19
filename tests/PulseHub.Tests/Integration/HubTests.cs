using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using PulseHub.Core.Contracts;
using PulseHub.Tests.Support;

namespace PulseHub.Tests.Integration;

/// <summary>Real SignalR clients over WebSockets against the in-memory test server.</summary>
public sealed class HubTests
{
    [Fact]
    public async Task Connection_without_a_valid_token_is_refused()
    {
        await using var app = new PulseHubFactory();

        await Assert.ThrowsAnyAsync<Exception>(() => app.ConnectAsync("bob", token: "not-a-jwt"));
    }

    [Fact]
    public async Task Subscriber_receives_a_published_event_in_real_time()
    {
        await using var app = new PulseHubFactory();
        await app.SubscribeAsync("bob", "orders");
        await using var bob = await app.ConnectAsync("bob");

        var published = await app.PublishAsync("orders", "Order #1 paid");
        var received = await bob.NextEventAsync();

        Assert.Equal(published.Event.Id, received.Id);
        Assert.Equal("orders", received.Topic);
        Assert.Equal("Order #1 paid", received.Payload.GetProperty("message").GetString());
        Assert.False(received.IsRead);
    }

    [Fact]
    public async Task Events_are_routed_by_topic()
    {
        await using var app = new PulseHubFactory();
        await app.SubscribeAsync("bob", "orders");
        await app.SubscribeAsync("carol", "alerts");
        await using var bob = await app.ConnectAsync("bob");
        await using var carol = await app.ConnectAsync("carol");

        var order = await app.PublishAsync("orders", "for bob");
        var alert = await app.PublishAsync("alerts", "for carol");

        Assert.Equal(order.Event.Id, (await bob.NextEventAsync()).Id);
        // Messages arrive in order per connection, so if Carol had been sent the order event it would come first.
        Assert.Equal(alert.Event.Id, (await carol.NextEventAsync()).Id);
    }

    [Fact]
    public async Task Targeted_events_reach_only_the_named_user()
    {
        await using var app = new PulseHubFactory();
        await app.SubscribeAsync("bob", "orders");
        await using var bob = await app.ConnectAsync("bob");
        await using var carol = await app.ConnectAsync("carol"); // not subscribed to anything

        var targeted = await app.PublishAsync("orders", "only carol", targets: ["carol"]);
        var broadcast = await app.PublishAsync("orders", "everyone on orders");

        var carolGot = await carol.NextEventAsync();
        Assert.Equal(targeted.Event.Id, carolGot.Id);
        Assert.True(carolGot.Targeted);
        Assert.Equal(broadcast.Event.Id, (await bob.NextEventAsync()).Id); // Bob never saw the targeted one
    }

    [Fact]
    public async Task Reconnecting_client_catches_up_with_GetMissed_and_acknowledges()
    {
        await using var app = new PulseHubFactory();
        await app.SubscribeAsync("bob", "orders");

        long lastSeen;
        await using (var bob = await app.ConnectAsync("bob"))
        {
            await app.PublishAsync("orders", "seen live");
            lastSeen = (await bob.NextEventAsync()).Id;
        }

        // Bob is offline while these are published.
        var missed1 = await app.PublishAsync("orders", "missed 1");
        var missed2 = await app.PublishAsync("orders", "missed 2");

        await using var again = await app.ConnectAsync("bob");
        var missed = await again.Connection.InvokeAsync<List<EventDto>>("GetMissed", lastSeen);

        Assert.Equal([missed1.Event.Id, missed2.Event.Id], missed.Select(e => e.Id));
        Assert.All(missed, e => Assert.False(e.IsRead));

        var unread = await again.Connection.InvokeAsync<UnreadSummary>("GetUnread");
        Assert.Equal(3, unread.Total);

        var afterAck = await again.Connection.InvokeAsync<UnreadSummary>("Ack", new[] { lastSeen, missed1.Event.Id });
        Assert.Equal(1, afterAck.Total);

        var afterAll = await again.Connection.InvokeAsync<UnreadSummary>("MarkAllRead");
        Assert.Equal(0, afterAll.Total);
    }

    [Fact]
    public async Task Ack_on_one_connection_updates_the_unread_count_on_the_users_other_connections()
    {
        await using var app = new PulseHubFactory();
        await app.SubscribeAsync("bob", "orders");
        await using var laptop = await app.ConnectAsync("bob");
        await using var phone = await app.ConnectAsync("bob");

        var e = await app.PublishAsync("orders", "hello");
        await laptop.NextEventAsync();
        await phone.NextEventAsync();

        await laptop.Connection.InvokeAsync<UnreadSummary>("Ack", new[] { e.Event.Id });

        Assert.Equal(0, (await phone.NextUnreadAsync()).Total);
    }

    [Fact]
    public async Task Subscribing_through_the_hub_takes_effect_immediately()
    {
        await using var app = new PulseHubFactory();
        await using var carol = await app.ConnectAsync("carol");

        var subs = await carol.Connection.InvokeAsync<List<string>>("Subscribe", "deployments");
        var published = await app.PublishAsync("deployments", "v2 rolling out");

        Assert.Equal(["deployments"], subs);
        Assert.Equal(published.Event.Id, (await carol.NextEventAsync()).Id);
    }

    [Fact]
    public async Task Publisher_only_users_cannot_subscribe_through_the_hub()
    {
        await using var app = new PulseHubFactory();
        await using var alice = await app.ConnectAsync("alice");

        await Assert.ThrowsAsync<HubException>(() => alice.Connection.InvokeAsync<List<string>>("Subscribe", "orders"));
    }

    [Fact]
    public async Task Hub_reports_validation_errors_as_hub_exceptions()
    {
        await using var app = new PulseHubFactory();
        await using var bob = await app.ConnectAsync("bob");

        var ex = await Assert.ThrowsAsync<HubException>(() => bob.Connection.InvokeAsync<List<string>>("Subscribe", "payroll"));

        Assert.Contains("Unknown topic", ex.Message);
    }

    [Fact]
    public async Task Presence_tracks_users_with_multiple_connections()
    {
        await using var app = new PulseHubFactory();
        await app.SubscribeAsync("bob", "alerts");
        await app.SubscribeAsync("carol", "alerts");
        using var http = await app.ClientForAsync("alice");

        async Task<IReadOnlyList<string>> OnlineAsync() =>
            (await http.GetFromJsonAsync<PresenceSnapshot>("/api/presence/alerts"))!.OnlineUsers;

        var tab1 = await app.ConnectAsync("bob");
        var tab2 = await app.ConnectAsync("bob");
        Assert.Equal(["bob"], await OnlineAsync());

        await tab1.DisposeAsync();
        await WaitUntilAsync(() => Task.FromResult(true)); // give the server a moment to process the close
        Assert.Equal(["bob"], await OnlineAsync()); // still online through tab 2

        await tab2.DisposeAsync();
        await WaitUntilAsync(async () => (await OnlineAsync()).Count == 0);
        Assert.Empty(await OnlineAsync());
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        await Task.Delay(100);
        while (DateTime.UtcNow < deadline && !await condition())
        {
            await Task.Delay(50);
        }
    }
}
