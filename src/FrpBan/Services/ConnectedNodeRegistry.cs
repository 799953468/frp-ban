using System.Collections.Concurrent;

namespace FrpBan.Services;

/// <summary>Live telemetry snapshot of one authenticated frp-ban client connection.</summary>
public sealed record ConnectedNodeSnapshot(
    string SessionId,
    string NodeName,
    string RemoteAddress,
    DateTimeOffset ConnectedAt,
    DateTimeOffset LastSeenAt,
    long BansSubmitted);

/// <summary>Tracks currently connected frp-ban client nodes for observability and multi-node attribution.</summary>
public sealed class ConnectedNodeRegistry(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, NodeSession> _sessions = new(StringComparer.Ordinal);

    /// <summary>Registers a newly authenticated TLS client session and returns its unique session identifier.</summary>
    public string Register(string nodeName, string remoteAddress)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var now = _time.GetUtcNow();
        _sessions[id] = new NodeSession(id, nodeName, remoteAddress, now);
        return id;
    }

    /// <summary>Updates the session's last-seen timestamp on health checks or requests.</summary>
    public void RecordActivity(string sessionId)
    {
        if (_sessions.TryGetValue(sessionId, out var session))
        {
            session.Touch(_time.GetUtcNow());
        }
    }

    /// <summary>Increments the submitted-ban counter and updates the session's last-seen timestamp.</summary>
    public void RecordBanSubmitted(string sessionId)
    {
        if (_sessions.TryGetValue(sessionId, out var session))
        {
            session.RecordBan(_time.GetUtcNow());
        }
    }

    /// <summary>Removes a disconnected session from the live registry.</summary>
    public void Unregister(string sessionId)
    {
        _sessions.TryRemove(sessionId, out _);
    }

    /// <summary>Returns an immutable snapshot of all active client connections, newest first.</summary>
    public ConnectedNodeSnapshot[] GetConnectedNodes()
    {
        return _sessions.Values
            .Select(session => session.Snapshot())
            .OrderByDescending(snapshot => snapshot.ConnectedAt)
            .ThenBy(snapshot => snapshot.NodeName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private sealed class NodeSession
    {
        private readonly string _sessionId;
        private readonly string _nodeName;
        private readonly string _remoteAddress;
        private readonly DateTimeOffset _connectedAt;
        private readonly object _gate = new();
        private DateTimeOffset _lastSeenAt;
        private long _bansSubmitted;

        public NodeSession(string sessionId, string nodeName, string remoteAddress, DateTimeOffset connectedAt)
        {
            _sessionId = sessionId;
            _nodeName = nodeName;
            _remoteAddress = remoteAddress;
            _connectedAt = connectedAt;
            _lastSeenAt = connectedAt;
        }

        public void Touch(DateTimeOffset now)
        {
            lock (_gate)
            {
                _lastSeenAt = now;
            }
        }

        public void RecordBan(DateTimeOffset now)
        {
            lock (_gate)
            {
                _lastSeenAt = now;
                _bansSubmitted++;
            }
        }

        public ConnectedNodeSnapshot Snapshot()
        {
            lock (_gate)
            {
                return new ConnectedNodeSnapshot(_sessionId, _nodeName, _remoteAddress, _connectedAt, _lastSeenAt, _bansSubmitted);
            }
        }
    }
}
