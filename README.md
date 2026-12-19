# PulseHub

A real-time notification service: publish events over a REST API and deliver them instantly to subscribed users over WebSockets (SignalR).

[![CI](https://github.com/hamzashafqat123/pulsehub/actions/workflows/ci.yml/badge.svg)](https://github.com/hamzashafqat123/pulsehub/actions/workflows/ci.yml) [![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

![PulseHub demo page](docs/screenshot.png)

## What it does

- Publishers send an event (`topic`, `type`, `severity`, JSON `payload`) to `POST /api/events`. It is stored, then pushed over SignalR to everyone subscribed to the topic, or only to named users when `targetUserIds` is set.
- Subscribers connect to the hub at `/hubs/notifications` with a JWT, subscribe to topics (`orders`, `deployments`, `alerts`) and receive events live.
- Every user has an inbox with read/unread state. After a reconnect, a client calls `GetMissed(lastSeenEventId)` and gets everything it missed, in order. Events are acknowledged with the hub method `Ack` or `POST /api/me/events/read`.
- Presence: the service knows who is online per topic, counting a user once however many tabs or devices they have open.
- Limits: payload size cap, per-publisher rate limit, input validation, and RFC 7807 problem+json errors throughout.

## Why it's interesting

- **Store first, then push.** An event and one delivery row per recipient are written in one transaction before anything is sent. If the push fails or the user is offline, the event is not lost: `GetMissed` reads the same rows. The integration tests disconnect a real client, publish, reconnect and check the catch-up.
- **Fan-out on write.** Recipients are resolved when the event is published, so unread counts and catch-up are simple indexed queries on `(user_id, event_id)` rather than joins across subscriptions and history.
- **Transport kept at the edge.** The core (`NotificationService`) only knows `IRealtimeNotifier` and `IPresenceTracker`. SignalR lives in the API layer, so a Redis backplane (`Redis:ConnectionString`) is a config change, not a code change.
- **One auth model for REST and WebSockets.** The same JWT works as a `Bearer` header on REST and as `?access_token=` on the hub (browsers cannot set headers on WebSocket requests). The query-string token is accepted only on the hub path. Roles `publisher` and `subscriber` are enforced on endpoints and on individual hub methods.
- **Tests use real connections.** Integration tests run the app on `WebApplicationFactory` and connect `Microsoft.AspNetCore.SignalR.Client` over WebSockets to the test server, with the token in the query string like the browser does.

## Architecture

```mermaid
flowchart LR
    P[Publisher<br/>REST client] -- "POST /api/events<br/>Bearer JWT" --> API
    subgraph API[PulseHub.Api]
        EP[Minimal API endpoints<br/>validation, rate limiter,<br/>problem+json]
        HUB[NotificationHub<br/>/hubs/notifications]
        SN[SignalRNotifier]
    end
    subgraph CORE[PulseHub.Core]
        NS[NotificationService<br/>route, store, push,<br/>unread, catch-up, presence]
    end
    subgraph INFRA[PulseHub.Infrastructure]
        ST[EfNotificationStore]
        PT[InMemoryPresenceTracker]
    end
    EP --> NS
    HUB --> NS
    NS --> ST
    NS --> PT
    NS -- IRealtimeNotifier --> SN
    SN -- "topic group / user" --> S1[Subscriber<br/>browser or app]
    S1 -- "WebSocket ?access_token=JWT<br/>GetMissed, Ack, Subscribe" --> HUB
    ST --> DB[(SQLite locally<br/>PostgreSQL in Docker)]
    SN -. optional .-> R[(Redis backplane)]
```

- **Core** holds the domain model, the validation rules and `NotificationService`. It has no ASP.NET or EF dependency, only interfaces for storage, push and presence.
- **Infrastructure** implements storage with EF Core (SQLite by default, PostgreSQL by config), an in-memory presence tracker, the demo user directory and the seeder.
- **Api** wires it together: JWT auth, the rate limiter, problem+json error mapping, the SignalR hub and the `SignalRNotifier` that turns core calls into group or user messages.
- Data model: `events` (one row per event), `deliveries` (user, event, read_at) as each user's inbox, and `subscriptions` (user, topic).
- Routing rule: no targets means every subscriber of the topic, sent to the SignalR group `topic:<name>`. With `targetUserIds`, only those users receive it, even if they are not subscribed. The topic still labels the event.

## Tech stack

.NET 8, ASP.NET Core minimal APIs, SignalR, EF Core 8 (SQLite, Npgsql for PostgreSQL), JWT bearer auth, built-in `System.Threading.RateLimiting`, Swashbuckle (OpenAPI), health checks, xUnit, `WebApplicationFactory`, SignalR .NET client. Demo page: plain HTML/CSS/JS with the SignalR JS client from a CDN.

## API overview

| Method | Path | Purpose |
|---|---|---|
| POST | `/auth/token` | **Demo only.** Get a JWT for a demo user (no password). Off unless `Auth:EnableDemoTokens=true`. |
| GET | `/auth/demo-users` | **Demo only.** List demo users and roles. |
| POST | `/api/events` | Publish an event (publisher role). Rate-limited per publisher. Returns 201 with the event and recipient count. |
| GET | `/api/events/{id}` | Get a stored event (publisher role). |
| GET | `/api/topics` | Topics with subscriber counts and who is online. |
| GET | `/api/presence/{topic}` | Online subscribers of a topic. |
| GET | `/api/me/subscriptions` | My topics (subscriber role). |
| PUT | `/api/me/subscriptions/{topic}` | Subscribe. Idempotent; live connections join the topic group at once. |
| DELETE | `/api/me/subscriptions/{topic}` | Unsubscribe. |
| GET | `/api/me/events?sinceId=&unreadOnly=&limit=` | My inbox, oldest first. Same data as `GetMissed`. |
| GET | `/api/me/unread` | Unread count, total and per topic. |
| POST | `/api/me/events/read` | Acknowledge by `eventIds`, by `upToEventId`, or both. |
| GET | `/health` | Health check (includes the database). |
| GET | `/swagger` | OpenAPI UI. |
| WS | `/hubs/notifications?access_token=JWT` | SignalR hub. |

Hub methods (client to server): `Subscribe(topic)`, `Unsubscribe(topic)`, `GetSubscriptions()`, `GetMissed(sinceEventId)`, `GetUnread()`, `Ack(eventIds[])`, `MarkAllRead()`, `GetPresence(topic)`.
Server to client: `Event(event)`, `Unread(summary)` (sent to a user's other connections after an ack), `Presence(snapshot)`.

Demo users (from `appsettings.json`): `alice` (publisher), `bob` and `carol` (subscriber), `dana` (both).

Example:

```powershell
$token = (Invoke-RestMethod -Method Post http://localhost:8203/auth/token -ContentType application/json -Body '{"username":"alice"}').accessToken
Invoke-RestMethod -Method Post http://localhost:8203/api/events -Headers @{ Authorization = "Bearer $token" } -ContentType application/json `
  -Body '{"topic":"alerts","type":"disk.full","severity":"Critical","payload":{"message":"db-primary disk at 94%"}}'
```

## Run locally

Requires the .NET 8 SDK. No database server needed: SQLite is used by default.

```powershell
cd pulsehub
dotnet run --project src/PulseHub.Api
```

- Demo page: http://localhost:8203/
- API docs: http://localhost:8203/swagger
- Health: http://localhost:8203/health

In Development the app creates `src/PulseHub.Api/pulsehub.db`, seeds demo data on first start, enables demo tokens, and generates a temporary JWT signing key (set `Jwt__SigningKey` to keep tokens valid across restarts).

On the demo page, Alice publishes on the left; Bob and Carol, with different subscriptions, receive events on the right. Turn on **Auto-generate** for a steady stream. Press **Disconnect** on a subscriber, publish a few events, then **Reconnect** to see `GetMissed` catch up. Click an event to acknowledge it.

Reset the database to the demo data:

```powershell
dotnet run --project src/PulseHub.Api -- seed
```

## Run tests

```powershell
dotnet test
```

45 tests: unit tests for routing, targeting, unread and catch-up logic, validation and presence (against a real SQLite in-memory database), and integration tests for auth and roles, problem+json errors, payload limit, rate limiting, the REST inbox, and SignalR hub behaviour over WebSockets (live delivery, topic routing, targeting, reconnect plus `GetMissed`, multi-connection unread sync and presence). Lint: `dotnet format PulseHub.sln --verify-no-changes`.

## Run with Docker

```powershell
Copy-Item .env.example .env   # then edit the two values
docker compose up --build
```

This runs the API on http://localhost:8203 against PostgreSQL 16. To scale out, run several API replicas, add a Redis service and set `Redis__ConnectionString`; SignalR then sends group and user messages through Redis.

## Project structure

```
pulsehub/
  src/
    PulseHub.Core/            domain, contracts, validation, NotificationService, interfaces
    PulseHub.Infrastructure/  EF Core DbContext + store, presence tracker, demo users, seeder
    PulseHub.Api/             Program.cs, auth, endpoints, hub, rate limiting, error mapping
      wwwroot/                demo page (index.html, app.js, styles.css)
  tests/
    PulseHub.Tests/
      Unit/                   service, validator and presence tests
      Integration/            HTTP and SignalR tests on WebApplicationFactory
  Dockerfile, docker-compose.yml, .env.example, .github/workflows/ci.yml
```

## What I'd add next

- Redis-backed presence tracker so presence is correct across several instances (the SignalR backplane alone shares messages, not connection state).
- EF Core migrations instead of `EnsureCreated` once the schema starts to change.
- Retention: archive or delete read deliveries after N days, and a cap on unread per user.
- Per-topic publish permissions (which publishers may write to which topics) and real identity provider integration in place of demo tokens.
- Delivery metrics (push latency, catch-up volume) with OpenTelemetry.

## Notes and limits

- `POST /auth/token` is for the demo only. It issues tokens without a password and is disabled unless `Auth:EnableDemoTokens` is true.
- A user who subscribes to a topic sees events published after that point, not older ones (fan-out on write).
- Presence is in memory, so it is per instance; see "What I'd add next".

---

Hamza Shafqat · https://hamza-shafqat.pages.dev
