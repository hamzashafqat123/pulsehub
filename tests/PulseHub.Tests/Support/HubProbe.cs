using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR.Client;
using PulseHub.Core.Contracts;

namespace PulseHub.Tests.Support;

/// <summary>Wraps a hub connection and records what the server pushes, in arrival order.</summary>
public sealed class HubProbe : IAsyncDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    private readonly Channel<EventDto> _events = Channel.CreateUnbounded<EventDto>();
    private readonly Channel<UnreadSummary> _unread = Channel.CreateUnbounded<UnreadSummary>();

    public HubProbe(HubConnection connection)
    {
        Connection = connection;
        connection.On<EventDto>("Event", e => _events.Writer.TryWrite(e));
        connection.On<UnreadSummary>("Unread", s => _unread.Writer.TryWrite(s));
        connection.On<PresenceSnapshot>("Presence", _ => { });
    }

    public HubConnection Connection { get; }

    public async Task<EventDto> NextEventAsync(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? DefaultTimeout);
        return await _events.Reader.ReadAsync(cts.Token);
    }

    public async Task<UnreadSummary> NextUnreadAsync(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? DefaultTimeout);
        return await _unread.Reader.ReadAsync(cts.Token);
    }

    public async ValueTask DisposeAsync() => await Connection.DisposeAsync();
}
