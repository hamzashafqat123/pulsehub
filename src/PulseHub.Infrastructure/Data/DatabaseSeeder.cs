using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PulseHub.Core.Contracts;
using PulseHub.Core.Domain;
using PulseHub.Core.Services;

namespace PulseHub.Infrastructure.Data;

/// <summary>
/// Creates the schema and loads demo data: subscriptions for the demo users and a short
/// history of events (some already read) so the demo page has something to show at once.
/// </summary>
public sealed class DatabaseSeeder(PulseHubDbContext db, NotificationService notifications, ILogger<DatabaseSeeder> logger)
{
    /// <summary>Creates the schema if it does not exist. The schema is small and owned by this app,
    /// so EnsureCreated is used instead of migrations to keep the project tool-free.</summary>
    public Task EnsureSchemaAsync(CancellationToken ct = default) => db.Database.EnsureCreatedAsync(ct);

    public async Task SeedAsync(bool reset, CancellationToken ct = default)
    {
        if (reset)
        {
            await db.Database.EnsureDeletedAsync(ct);
        }

        await db.Database.EnsureCreatedAsync(ct);
        if (await db.Events.AnyAsync(ct) || await db.Subscriptions.AnyAsync(ct))
        {
            logger.LogInformation("Database already has data; seed skipped.");
            return;
        }

        foreach (var (user, topic) in new[]
        {
            ("bob", "orders"), ("bob", "alerts"),
            ("carol", "deployments"), ("carol", "alerts"),
            ("dana", "orders"), ("dana", "deployments"),
        })
        {
            await notifications.SubscribeAsync(user, topic, ct);
        }

        var history = new (string Topic, string Type, Severity Severity, object Payload, string[]? Targets)[]
        {
            ("orders", "order.created", Severity.Info, new { message = "Order #10412 placed by Northwind Traders", orderId = 10412, amount = 249.00 }, null),
            ("deployments", "deploy.started", Severity.Info, new { message = "checkout-api v2.14.0 rolling out to eu-west", service = "checkout-api", version = "2.14.0" }, null),
            ("alerts", "latency.high", Severity.Warning, new { message = "p95 latency 870 ms on /api/cart (threshold 500 ms)", service = "cart" }, null),
            ("deployments", "deploy.succeeded", Severity.Info, new { message = "checkout-api v2.14.0 healthy on 6/6 pods", service = "checkout-api", version = "2.14.0" }, null),
            ("orders", "order.paid", Severity.Info, new { message = "Order #10412 paid with card", orderId = 10412, amount = 249.00 }, null),
            ("orders", "order.refund_requested", Severity.Warning, new { message = "Refund requested for order #10377", orderId = 10377 }, new[] { "bob" }),
            ("alerts", "disk.full", Severity.Critical, new { message = "db-primary disk at 94%", host = "db-primary" }, null),
        };

        foreach (var (topic, type, severity, payload, targets) in history)
        {
            await notifications.PublishAsync("alice", new PublishEventRequest(
                topic, type, severity, JsonSerializer.SerializeToElement(payload), targets), ct);
        }

        // Some history already read, so unread counts are realistic rather than "everything".
        await notifications.MarkReadAsync("bob", new MarkReadRequest(null, 2), ct);
        await notifications.MarkReadAsync("carol", new MarkReadRequest(null, 3), ct);

        logger.LogInformation("Seeded {Count} demo events.", history.Length);
    }
}
