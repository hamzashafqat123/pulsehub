using System.Text.Json;
using PulseHub.Core;
using PulseHub.Core.Contracts;
using PulseHub.Core.Domain;
using PulseHub.Infrastructure.Presence;

namespace PulseHub.Tests.Unit;

public sealed class PublishRequestValidatorTests : IDisposable
{
    private readonly ServiceHarness _h = new(maxPayloadBytes: 100);

    public void Dispose() => _h.Dispose();

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void Valid_request_is_normalised_and_defaults_to_info()
    {
        var result = _h.Validator.Validate(new PublishEventRequest(" Orders ", "Order.Paid", null, Json(new { id = 1 }), ["bob", "bob", " "]));

        Assert.Equal("orders", result.Topic);
        Assert.Equal("order.paid", result.Type);
        Assert.Equal(Severity.Info, result.Severity);
        Assert.Equal(["bob"], result.TargetUserIds);
    }

    [Fact]
    public void Missing_fields_are_all_reported_together()
    {
        var ex = Assert.Throws<ValidationFailedException>(() =>
            _h.Validator.Validate(new PublishEventRequest(null, null, null, null, null)));

        Assert.Equal(["payload", "topic", "type"], ex.Errors.Keys.Order());
    }

    [Theory]
    [InlineData("payroll", "order.paid", "topic")]
    [InlineData("orders", "Has Spaces", "type")]
    [InlineData("orders", ".leading-dot", "type")]
    public void Bad_topic_or_type_is_rejected(string topic, string type, string field)
    {
        var ex = Assert.Throws<ValidationFailedException>(() =>
            _h.Validator.Validate(new PublishEventRequest(topic, type, null, Json(new { }), null)));

        Assert.Equal([field], ex.Errors.Keys);
    }

    [Fact]
    public void Payload_must_be_an_object()
    {
        var ex = Assert.Throws<ValidationFailedException>(() =>
            _h.Validator.Validate(new PublishEventRequest("orders", "x", null, Json(new[] { 1, 2 }), null)));

        Assert.Contains("payload", ex.Errors.Keys);
    }

    [Fact]
    public void Unknown_target_users_are_rejected()
    {
        var ex = Assert.Throws<ValidationFailedException>(() =>
            _h.Validator.Validate(new PublishEventRequest("orders", "x", null, Json(new { }), ["bob", "mallory"])));

        Assert.Contains("mallory", ex.Errors["targetUserIds"][0]);
    }

    [Fact]
    public void Oversized_payload_throws_payload_too_large()
    {
        var ex = Assert.Throws<PayloadTooLargeException>(() =>
            _h.Validator.Validate(new PublishEventRequest("orders", "x", null, Json(new { text = new string('a', 200) }), null)));

        Assert.Equal(100, ex.MaxBytes);
        Assert.True(ex.ActualBytes > 100);
    }
}

public sealed class InMemoryPresenceTrackerTests
{
    [Fact]
    public void Reports_first_and_last_connection_for_users_with_several_connections()
    {
        var tracker = new InMemoryPresenceTracker();

        Assert.True(tracker.Connect("bob", "tab-1"));
        Assert.False(tracker.Connect("bob", "tab-2"));
        Assert.Equal(2, tracker.GetConnections("bob").Count);

        Assert.False(tracker.Disconnect("bob", "tab-1"));
        Assert.True(tracker.IsOnline("bob"));
        Assert.True(tracker.Disconnect("bob", "tab-2"));
        Assert.False(tracker.IsOnline("bob"));
    }

    [Fact]
    public void Disconnecting_an_unknown_connection_is_harmless()
    {
        var tracker = new InMemoryPresenceTracker();
        tracker.Connect("bob", "tab-1");

        Assert.False(tracker.Disconnect("bob", "nope"));
        Assert.False(tracker.Disconnect("carol", "tab-1"));
        Assert.True(tracker.IsOnline("bob"));
    }
}
