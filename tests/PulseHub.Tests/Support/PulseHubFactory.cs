using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;
using PulseHub.Api.Auth;
using PulseHub.Core.Contracts;
using PulseHub.Core.Domain;

namespace PulseHub.Tests.Support;

/// <summary>
/// A real app instance on the in-memory TestServer with its own SQLite file,
/// a fixed signing key and demo tokens on. Each test creates its own for isolation.
/// </summary>
public sealed class PulseHubFactory(int publishPermitLimit = 1000, bool demoTokens = true) : WebApplicationFactory<Program>
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"pulsehub-test-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:PulseHub", $"Data Source={_dbPath}");
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.UseSetting("Jwt:SigningKey", "test-only-signing-key-0123456789abcdef");
        builder.UseSetting("Seed:OnStartup", "false");
        builder.UseSetting("Auth:EnableDemoTokens", demoTokens ? "true" : "false");
        builder.UseSetting("RateLimiting:PublishPermitLimit", publishPermitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:PublishWindowSeconds", "60");
        builder.UseSetting("PulseHub:MaxPayloadBytes", "1024");
    }

    public async Task<string> TokenAsync(string user)
    {
        using var client = CreateClient();
        var response = await client.PostAsJsonAsync("/auth/token", new { username = user });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<TokenResponse>();
        return body!.AccessToken;
    }

    public async Task<HttpClient> ClientForAsync(string user)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(user));
        return client;
    }

    public async Task SubscribeAsync(string user, params string[] topics)
    {
        using var client = await ClientForAsync(user);
        foreach (var topic in topics)
        {
            (await client.PutAsync($"/api/me/subscriptions/{topic}", null)).EnsureSuccessStatusCode();
        }
    }

    public async Task<PublishResult> PublishAsync(string topic, string message, string[]? targets = null, string publisher = "alice", Severity severity = Severity.Info)
    {
        using var client = await ClientForAsync(publisher);
        var response = await client.PostAsJsonAsync("/api/events", Publish(topic, message, targets, severity));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PublishResult>())!;
    }

    public static PublishEventRequest Publish(string topic, string message, string[]? targets = null, Severity severity = Severity.Info) =>
        new(topic, "test.event", severity, JsonSerializer.SerializeToElement(new { message }), targets);

    /// <summary>
    /// Opens a real SignalR connection over WebSockets to the test server. The token goes in the
    /// access_token query string, exactly like the browser client, so that auth path is tested.
    /// </summary>
    public async Task<HubProbe> ConnectAsync(string user, string? token = null)
    {
        token ??= await TokenAsync(user);
        var server = Server;
        var url = new Uri(server.BaseAddress, $"{AuthSetup.HubPath}?access_token={Uri.EscapeDataString(token)}");
        var connection = new HubConnectionBuilder()
            .WithUrl(url, o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.WebSocketFactory = async (context, ct) =>
                    await server.CreateWebSocketClient().ConnectAsync(context.Uri, ct);
            })
            .Build();

        var probe = new HubProbe(connection);
        await connection.StartAsync();

        // StartAsync returns after the handshake, which can be before the server's OnConnectedAsync
        // has joined the topic groups. Invocations run only after OnConnectedAsync, so one round trip
        // guarantees the connection is fully registered. (Real clients cover this gap with GetMissed.)
        await connection.InvokeAsync<List<string>>("GetSubscriptions");
        return probe;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        DeleteDatabase();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        DeleteDatabase();
    }

    private void DeleteDatabase()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(_dbPath);
        }
        catch (IOException)
        {
            // Best effort: a temp file left behind does no harm.
        }
    }
}
