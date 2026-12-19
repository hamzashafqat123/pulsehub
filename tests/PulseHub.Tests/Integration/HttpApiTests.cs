using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using PulseHub.Core.Contracts;
using PulseHub.Tests.Support;

namespace PulseHub.Tests.Integration;

public sealed class HttpApiTests
{
    private const string ProblemJson = "application/problem+json";

    [Fact]
    public async Task Requests_without_a_token_get_401_problem_details()
    {
        await using var app = new PulseHubFactory();
        using var client = app.CreateClient();

        var response = await client.PostAsJsonAsync("/api/events", PulseHubFactory.Publish("orders", "x"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_forged_token_is_rejected()
    {
        await using var app = new PulseHubFactory();
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJhbGljZSJ9.bad");

        var response = await client.GetAsync("/api/topics");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Subscribers_cannot_publish_and_publishers_cannot_read_an_inbox()
    {
        await using var app = new PulseHubFactory();
        using var bob = await app.ClientForAsync("bob");
        using var alice = await app.ClientForAsync("alice");

        var publishAsSubscriber = await bob.PostAsJsonAsync("/api/events", PulseHubFactory.Publish("orders", "x"));
        var inboxAsPublisher = await alice.GetAsync("/api/me/unread");

        Assert.Equal(HttpStatusCode.Forbidden, publishAsSubscriber.StatusCode);
        Assert.Equal(ProblemJson, publishAsSubscriber.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.Forbidden, inboxAsPublisher.StatusCode);
    }

    [Fact]
    public async Task Publisher_can_publish_and_gets_201_with_recipient_count()
    {
        await using var app = new PulseHubFactory();
        await app.SubscribeAsync("bob", "orders");
        await app.SubscribeAsync("carol", "orders");
        using var alice = await app.ClientForAsync("alice");

        var response = await alice.PostAsJsonAsync("/api/events", PulseHubFactory.Publish("orders", "new order"));
        var body = await response.Content.ReadFromJsonAsync<PublishResult>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"/api/events/{body!.Event.Id}", response.Headers.Location?.ToString());
        Assert.Equal(2, body.RecipientCount);
        Assert.Equal("alice", body.Event.PublisherId);

        var fetched = await alice.GetFromJsonAsync<EventDto>(response.Headers.Location);
        Assert.Equal("new order", fetched!.Payload.GetProperty("message").GetString());
    }

    [Fact]
    public async Task User_with_both_roles_can_publish_and_subscribe()
    {
        await using var app = new PulseHubFactory();
        await app.SubscribeAsync("dana", "deployments");

        var result = await app.PublishAsync("deployments", "self-notify", publisher: "dana");

        Assert.Equal(1, result.RecipientCount);
    }

    [Fact]
    public async Task Invalid_event_returns_400_validation_problem_with_field_errors()
    {
        await using var app = new PulseHubFactory();
        using var alice = await app.ClientForAsync("alice");

        var response = await alice.PostAsJsonAsync("/api/events", new { topic = "payroll", type = "Not Valid", payload = new { } });
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        var errors = problem.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty("topic", out _));
        Assert.True(errors.TryGetProperty("type", out _));
    }

    [Fact]
    public async Task Oversized_payload_returns_413()
    {
        await using var app = new PulseHubFactory(); // MaxPayloadBytes = 1024 in tests
        using var alice = await app.ClientForAsync("alice");

        var response = await alice.PostAsJsonAsync("/api/events", PulseHubFactory.Publish("orders", new string('x', 2000)));
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(1024, problem.RootElement.GetProperty("maxBytes").GetInt32());
    }

    [Fact]
    public async Task Publishing_is_rate_limited_per_publisher()
    {
        await using var app = new PulseHubFactory(publishPermitLimit: 3);
        using var alice = await app.ClientForAsync("alice");
        using var dana = await app.ClientForAsync("dana");

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            statuses.Add((await alice.PostAsJsonAsync("/api/events", PulseHubFactory.Publish("orders", $"#{i}"))).StatusCode);
        }

        var limited = await alice.PostAsJsonAsync("/api/events", PulseHubFactory.Publish("orders", "again"));
        var otherPublisher = await dana.PostAsJsonAsync("/api/events", PulseHubFactory.Publish("orders", "dana"));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests], statuses);
        Assert.Equal(ProblemJson, limited.Content.Headers.ContentType?.MediaType);
        Assert.True(limited.Headers.RetryAfter is not null);
        Assert.Equal(HttpStatusCode.Created, otherPublisher.StatusCode);
    }

    [Fact]
    public async Task Rest_inbox_lists_unread_and_acknowledge_clears_it()
    {
        await using var app = new PulseHubFactory();
        await app.SubscribeAsync("bob", "orders", "alerts");
        var first = await app.PublishAsync("orders", "one");
        await app.PublishAsync("alerts", "two");
        using var bob = await app.ClientForAsync("bob");

        var inbox = await bob.GetFromJsonAsync<List<EventDto>>("/api/me/events?unreadOnly=true");
        var unread = await bob.GetFromJsonAsync<UnreadSummary>("/api/me/unread");
        Assert.Equal(2, inbox!.Count);
        Assert.Equal(2, unread!.Total);

        var afterOne = await (await bob.PostAsJsonAsync("/api/me/events/read", new MarkReadRequest([first.Event.Id], null)))
            .Content.ReadFromJsonAsync<UnreadSummary>();
        Assert.Equal(1, afterOne!.Total);
        Assert.Equal(1, afterOne.ByTopic["alerts"]);

        var afterAll = await (await bob.PostAsJsonAsync("/api/me/events/read", new MarkReadRequest(null, long.MaxValue)))
            .Content.ReadFromJsonAsync<UnreadSummary>();
        Assert.Equal(0, afterAll!.Total);
    }

    [Fact]
    public async Task Subscriptions_can_be_added_and_removed_over_rest()
    {
        await using var app = new PulseHubFactory();
        using var carol = await app.ClientForAsync("carol");

        await carol.PutAsync("/api/me/subscriptions/alerts", null);
        var afterAdd = await (await carol.PutAsync("/api/me/subscriptions/orders", null)).Content.ReadFromJsonAsync<string[]>() ?? [];
        var afterRemove = await (await carol.DeleteAsync("/api/me/subscriptions/orders")).Content.ReadFromJsonAsync<string[]>() ?? [];
        var unknown = await carol.PutAsync("/api/me/subscriptions/payroll", null);

        Assert.Equal(["alerts", "orders"], afterAdd);
        Assert.Equal(["alerts"], afterRemove);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Demo_token_endpoint_rejects_unknown_users()
    {
        await using var app = new PulseHubFactory();
        using var client = app.CreateClient();

        var response = await client.PostAsJsonAsync("/auth/token", new { username = "mallory" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Demo_token_endpoint_is_off_unless_enabled()
    {
        await using var app = new PulseHubFactory(demoTokens: false);
        using var client = app.CreateClient();

        var response = await client.PostAsJsonAsync("/auth/token", new { username = "alice" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Health_swagger_and_demo_page_are_served()
    {
        await using var app = new PulseHubFactory();
        using var client = app.CreateClient();

        var health = await client.GetAsync("/health");
        var swagger = await client.GetStringAsync("/swagger/v1/swagger.json");
        var page = await client.GetStringAsync("/");

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Contains("/api/events", swagger);
        Assert.Contains("PulseHub", page);
    }
}
