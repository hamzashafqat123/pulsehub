using System.Text.Json.Serialization;

namespace PulseHub.Core.Domain;

[JsonConverter(typeof(JsonStringEnumConverter<Severity>))]
public enum Severity
{
    Info,
    Warning,
    Critical,
}

/// <summary>An event published to a topic. Stored once; fanned out to recipients as <see cref="Delivery"/> rows.</summary>
public class NotificationEvent
{
    public long Id { get; set; }
    public required string Topic { get; set; }
    public required string Type { get; set; }
    public Severity Severity { get; set; }
    public required string PayloadJson { get; set; }
    public required string PublisherId { get; set; }

    /// <summary>True when the event was sent to explicit users instead of every topic subscriber.</summary>
    public bool IsTargeted { get; set; }

    public DateTime CreatedAt { get; set; }
    public List<Delivery> Deliveries { get; set; } = [];
}

/// <summary>Per-user inbox entry. Carries the read/unread state for one user and one event.</summary>
public class Delivery
{
    public required string UserId { get; set; }
    public long EventId { get; set; }
    public NotificationEvent? Event { get; set; }
    public DateTime? ReadAt { get; set; }
}

public class Subscription
{
    public required string UserId { get; set; }
    public required string Topic { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed record DemoUser(string Id, string DisplayName, IReadOnlyList<string> Roles)
{
    public bool IsInRole(string role) => Roles.Contains(role, StringComparer.OrdinalIgnoreCase);
}

public static class Roles
{
    public const string Publisher = "publisher";
    public const string Subscriber = "subscriber";
}
