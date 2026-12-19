using PulseHub.Core.Abstractions;

namespace PulseHub.Infrastructure.Presence;

/// <summary>
/// Single-node presence: user id to live connection ids. With several app nodes behind a
/// Redis backplane this would move to a Redis set per user; the interface stays the same.
/// </summary>
public sealed class InMemoryPresenceTracker : IPresenceTracker
{
    private readonly Dictionary<string, HashSet<string>> _connections = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public bool Connect(string userId, string connectionId)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(userId, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                _connections[userId] = set;
            }

            set.Add(connectionId);
            return set.Count == 1;
        }
    }

    public bool Disconnect(string userId, string connectionId)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(userId, out var set) || !set.Remove(connectionId))
            {
                return false;
            }

            if (set.Count > 0)
            {
                return false;
            }

            _connections.Remove(userId);
            return true;
        }
    }

    public IReadOnlyCollection<string> GetConnections(string userId)
    {
        lock (_gate)
        {
            return _connections.TryGetValue(userId, out var set) ? set.ToArray() : [];
        }
    }

    public bool IsOnline(string userId)
    {
        lock (_gate)
        {
            return _connections.ContainsKey(userId);
        }
    }
}
