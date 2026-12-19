using System.Text.Json;
using PulseHub.Core.Domain;

namespace PulseHub.Core.Contracts;

/// <summary>Body of <c>POST /api/events</c>.</summary>
/// <param name="Topic">One of the configured topics, e.g. <c>orders</c>.</param>
/// <param name="Type">Event type in dotted lower case, e.g. <c>order.paid</c>.</param>
/// <param name="Severity">Info (default), Warning or Critical.</param>
/// <param name="Payload">Any JSON object. Size-limited (see PulseHub:MaxPayloadBytes).</param>
/// <param name="TargetUserIds">Optional. When set, only these users receive the event.</param>
public sealed record PublishEventRequest(
    string? Topic,
    string? Type,
    Severity? Severity,
    JsonElement? Payload,
    string[]? TargetUserIds);

public sealed record EventDto(
    long Id,
    string Topic,
    string Type,
    Severity Severity,
    JsonElement Payload,
    string PublisherId,
    bool Targeted,
    DateTime CreatedAt,
    bool IsRead);

public sealed record PublishResult(EventDto Event, int RecipientCount);

public sealed record UnreadSummary(int Total, IReadOnlyDictionary<string, int> ByTopic);

public sealed record PresenceSnapshot(string Topic, IReadOnlyList<string> OnlineUsers);

public sealed record TopicInfo(string Name, int SubscriberCount, IReadOnlyList<string> OnlineUsers);

/// <summary>Mark specific events read, everything up to an id, or both.</summary>
public sealed record MarkReadRequest(long[]? EventIds, long? UpToEventId);

/// <summary>An inbox row as returned by the store.</summary>
public sealed record InboxEntry(NotificationEvent Event, DateTime? ReadAt);
