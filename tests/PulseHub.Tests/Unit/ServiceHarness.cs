using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PulseHub.Core;
using PulseHub.Core.Abstractions;
using PulseHub.Core.Contracts;
using PulseHub.Core.Domain;
using PulseHub.Core.Services;
using PulseHub.Infrastructure.Data;
using PulseHub.Infrastructure.Presence;
using PulseHub.Infrastructure.Users;

namespace PulseHub.Tests.Unit;

/// <summary>Records pushes instead of sending them.</summary>
public sealed class RecordingNotifier : IRealtimeNotifier
{
    public List<(string Topic, EventDto Event)> TopicPushes { get; } = [];
    public List<(IReadOnlyCollection<string> Users, EventDto Event)> UserPushes { get; } = [];
    public List<(string User, UnreadSummary Summary)> UnreadPushes { get; } = [];
    public List<PresenceSnapshot> PresencePushes { get; } = [];
    public List<(string User, string Topic)> Joins { get; } = [];
    public bool Fail { get; set; }

    public Task PublishToTopicAsync(string topic, EventDto notification, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("transport down");
        }

        TopicPushes.Add((topic, notification));
        return Task.CompletedTask;
    }

    public Task PublishToUsersAsync(IReadOnlyCollection<string> userIds, EventDto notification, CancellationToken ct = default)
    {
        UserPushes.Add((userIds, notification));
        return Task.CompletedTask;
    }

    public Task UnreadChangedAsync(string userId, UnreadSummary summary, CancellationToken ct = default)
    {
        UnreadPushes.Add((userId, summary));
        return Task.CompletedTask;
    }

    public Task PresenceChangedAsync(PresenceSnapshot snapshot, CancellationToken ct = default)
    {
        PresencePushes.Add(snapshot);
        return Task.CompletedTask;
    }

    public Task JoinTopicAsync(string userId, string topic, CancellationToken ct = default)
    {
        Joins.Add((userId, topic));
        return Task.CompletedTask;
    }

    public Task LeaveTopicAsync(string userId, string topic, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>NotificationService wired to a real EF store on an in-memory SQLite database.</summary>
public sealed class ServiceHarness : IDisposable
{
    private readonly SqliteConnection _connection;

    public ServiceHarness(int maxPayloadBytes = 1024)
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        Db = new PulseHubDbContext(new DbContextOptionsBuilder<PulseHubDbContext>().UseSqlite(_connection).Options);
        Db.Database.EnsureCreated();

        Users = new ConfigUserDirectory(Options.Create(new DemoUsersOptions
        {
            Users =
            [
                new() { Id = "alice", DisplayName = "Alice", Roles = [Roles.Publisher] },
                new() { Id = "bob", DisplayName = "Bob", Roles = [Roles.Subscriber] },
                new() { Id = "carol", DisplayName = "Carol", Roles = [Roles.Subscriber] },
            ],
        }));
        var options = Options.Create(new PulseHubOptions { MaxPayloadBytes = maxPayloadBytes });
        Validator = new PublishRequestValidator(options, Users);
        Service = new NotificationService(new EfNotificationStore(Db), Notifier, Presence, Validator, options, TimeProvider.System, NullLogger<NotificationService>.Instance);
    }

    public PulseHubDbContext Db { get; }
    public IUserDirectory Users { get; }
    public RecordingNotifier Notifier { get; } = new();
    public InMemoryPresenceTracker Presence { get; } = new();
    public PublishRequestValidator Validator { get; }
    public NotificationService Service { get; }

    public Task<PublishResult> PublishAsync(string topic, string message = "hi", string[]? targets = null) =>
        Service.PublishAsync("alice", new PublishEventRequest(topic, "test.event", Severity.Info,
            JsonSerializer.SerializeToElement(new { message }), targets));

    public void Dispose()
    {
        Db.Dispose();
        _connection.Dispose();
    }
}
