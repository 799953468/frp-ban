using System.Globalization;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Serilog.Core;
using Serilog.Events;

namespace FrpBan.Client.Services;

/// <summary>One log record captured from client application logging or a monitored log source.</summary>
public sealed record ClientLogEntry(
    long Id,
    DateTimeOffset Timestamp,
    string Stream,
    string Level,
    string Source,
    string Message,
    string? RuleName = null,
    string[]? MatchedIps = null,
    bool BanTriggered = false,
    string? Detail = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? RuleNames = null);

/// <summary>Snapshot query result from <see cref="LiveLogBuffer"/>.</summary>
public sealed record LiveLogQueryResult(
    ClientLogEntry[] Items,
    long LastId,
    int ClientBufferCount,
    int SourceBufferCount);

/// <summary>Active streaming subscription over <see cref="LiveLogBuffer"/>.</summary>
public sealed class LiveLogSubscription : IDisposable
{
    private readonly Action _unsubscribe;
    private int _disposed;

    internal LiveLogSubscription(
        ClientLogEntry[] initialEntries,
        ChannelReader<ClientLogEntry> reader,
        Action unsubscribe)
    {
        InitialEntries = initialEntries;
        Reader = reader;
        _unsubscribe = unsubscribe;
    }

    /// <summary>Buffered entries captured atomically when the subscription was created.</summary>
    public ClientLogEntry[] InitialEntries { get; }

    /// <summary>Live entries published after <see cref="InitialEntries"/>.</summary>
    public ChannelReader<ClientLogEntry> Reader { get; }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _unsubscribe();
        }
    }
}

/// <summary>
/// Bounded ring buffers and non-blocking pub/sub broadcaster for real-time log viewing.
/// Client application logs and monitored source lines have separate buffers so noisy log sources
/// cannot evict client operational events.
/// </summary>
public sealed class LiveLogBuffer
{
    /// <summary>Maximum stored message length per log entry to bound memory usage.</summary>
    public const int MaxMessageLength = 2048;

    /// <summary>Maximum stored detail length per log entry.</summary>
    public const int MaxDetailLength = 512;

    /// <summary>Default capacity for the client operational log ring buffer.</summary>
    public const int DefaultClientCapacity = 2000;

    /// <summary>Default capacity for the monitored source log ring buffer.</summary>
    public const int DefaultSourceCapacity = 3000;

    /// <summary>Maximum simultaneous live stream subscribers.</summary>
    public const int DefaultMaxSubscribers = 16;

    private readonly object _gate = new();
    private readonly RingBuffer<ClientLogEntry> _clientLogs;
    private readonly RingBuffer<ClientLogEntry> _sourceLogs;
    private readonly List<Subscriber> _subscribers = [];
    private readonly int _maxSubscribers;
    private readonly TimeProvider _time;
    private long _nextId;

    /// <summary>Creates separate bounded buffers for client and monitored source logs.</summary>
    public LiveLogBuffer(
        int clientCapacity = DefaultClientCapacity,
        int sourceCapacity = DefaultSourceCapacity,
        int maxSubscribers = DefaultMaxSubscribers,
        TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(clientCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSubscribers, 1);
        _clientLogs = new RingBuffer<ClientLogEntry>(clientCapacity);
        _sourceLogs = new RingBuffer<ClientLogEntry>(sourceCapacity);
        _maxSubscribers = maxSubscribers;
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Records one application log entry from Serilog.</summary>
    public ClientLogEntry RecordClientLog(
        string level,
        string source,
        string message,
        string? detail = null,
        DateTimeOffset? timestamp = null)
    {
        var entry = new ClientLogEntry(
            Id: Interlocked.Increment(ref _nextId),
            Timestamp: timestamp ?? _time.GetUtcNow(),
            Stream: "client",
            Level: level,
            Source: Truncate(source, 128) ?? "Client",
            Message: Truncate(message, MaxMessageLength) ?? string.Empty,
            Detail: Truncate(detail, MaxDetailLength));
        Publish(entry, _clientLogs);
        return entry;
    }

    /// <summary>Records one line observed by a file or journal log monitor.</summary>
    public ClientLogEntry RecordSourceLine(
        string ruleName,
        string source,
        string line,
        string[]? matchedIps = null,
        bool banTriggered = false,
        string? detail = null,
        string[]? sharedRuleNames = null)
    {
        var level = banTriggered ? "Ban" : matchedIps is { Length: > 0 } ? "Match" : "Line";
        var entry = new ClientLogEntry(
            Id: Interlocked.Increment(ref _nextId),
            Timestamp: _time.GetUtcNow(),
            Stream: "source",
            Level: level,
            Source: Truncate(source, 256) ?? string.Empty,
            Message: Truncate(line, MaxMessageLength) ?? string.Empty,
            RuleName: ruleName,
            MatchedIps: matchedIps is { Length: > 0 } ? matchedIps : null,
            BanTriggered: banTriggered,
            Detail: Truncate(detail, MaxDetailLength),
            RuleNames: sharedRuleNames is { Length: > 1 } ? sharedRuleNames : null);
        Publish(entry, _sourceLogs);
        return entry;
    }

    /// <summary>Queries recent buffered entries matching the given filters in chronological order.</summary>
    public LiveLogQueryResult Query(
        string stream = "all",
        string? level = null,
        string? rule = null,
        string? search = null,
        bool matchedOnly = false,
        long? afterId = null,
        int limit = 200)
    {
        limit = Math.Clamp(limit, 1, 1000);
        lock (_gate)
        {
            var merged = CollectLocked(stream, afterId);
            var filtered = new List<ClientLogEntry>(Math.Min(merged.Count, limit));
            for (var i = 0; i < merged.Count; i++)
            {
                var entry = merged[i];
                if (MatchesFilter(entry, level, rule, search, matchedOnly))
                {
                    filtered.Add(entry);
                }
            }

            ClientLogEntry[] items;
            if (filtered.Count > limit)
            {
                items = new ClientLogEntry[limit];
                filtered.CopyTo(filtered.Count - limit, items, 0, limit);
            }
            else
            {
                items = filtered.ToArray();
            }

            var lastId = items.Length > 0 ? items[^1].Id : Volatile.Read(ref _nextId);
            return new LiveLogQueryResult(items, lastId, _clientLogs.Count, _sourceLogs.Count);
        }
    }

    /// <summary>
    /// Atomically captures missed/initial entries and subscribes to future entries.
    /// Returns false when the concurrent subscriber cap is reached.
    /// </summary>
    public bool TrySubscribe(string stream, long? afterId, int initialLimit, out LiveLogSubscription? subscription)
    {
        initialLimit = Math.Clamp(initialLimit, 0, 1000);
        lock (_gate)
        {
            if (_subscribers.Count >= _maxSubscribers)
            {
                subscription = null;
                return false;
            }

            var initial = CollectLocked(stream, afterId);
            ClientLogEntry[] snapshot;
            if (initialLimit == 0)
            {
                snapshot = [];
            }
            else if (initial.Count > initialLimit)
            {
                snapshot = new ClientLogEntry[initialLimit];
                initial.CopyTo(initial.Count - initialLimit, snapshot, 0, initialLimit);
            }
            else
            {
                snapshot = initial.ToArray();
            }

            var channel = Channel.CreateBounded<ClientLogEntry>(new BoundedChannelOptions(256)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.DropOldest,
            });
            var subscriber = new Subscriber(stream, channel);
            _subscribers.Add(subscriber);
            subscription = new LiveLogSubscription(snapshot, channel.Reader, () => Unsubscribe(subscriber));
            return true;
        }
    }

    private void Publish(ClientLogEntry entry, RingBuffer<ClientLogEntry> target)
    {
        lock (_gate)
        {
            target.Add(entry);
            for (var i = 0; i < _subscribers.Count; i++)
            {
                var subscriber = _subscribers[i];
                if (subscriber.Accepts(entry.Stream))
                {
                    subscriber.Channel.Writer.TryWrite(entry);
                }
            }
        }
    }

    private void Unsubscribe(Subscriber subscriber)
    {
        lock (_gate)
        {
            _subscribers.Remove(subscriber);
        }

        subscriber.Channel.Writer.TryComplete();
    }

    private List<ClientLogEntry> CollectLocked(string stream, long? afterId)
    {
        var includeClient = stream is "all" or "client";
        var includeSource = stream is "all" or "source";
        var result = new List<ClientLogEntry>(
            (includeClient ? _clientLogs.Count : 0) + (includeSource ? _sourceLogs.Count : 0));

        if (includeClient && includeSource)
        {
            // Merge two already-ordered ring buffers in O(N).
            var ci = 0;
            var si = 0;
            while (ci < _clientLogs.Count && si < _sourceLogs.Count)
            {
                var c = _clientLogs[ci];
                var s = _sourceLogs[si];
                if (c.Id <= s.Id)
                {
                    if (afterId is null || c.Id > afterId.Value) result.Add(c);
                    ci++;
                }
                else
                {
                    if (afterId is null || s.Id > afterId.Value) result.Add(s);
                    si++;
                }
            }

            while (ci < _clientLogs.Count)
            {
                var c = _clientLogs[ci++];
                if (afterId is null || c.Id > afterId.Value) result.Add(c);
            }

            while (si < _sourceLogs.Count)
            {
                var s = _sourceLogs[si++];
                if (afterId is null || s.Id > afterId.Value) result.Add(s);
            }
        }
        else
        {
            var source = includeClient ? _clientLogs : _sourceLogs;
            for (var i = 0; i < source.Count; i++)
            {
                var item = source[i];
                if (afterId is null || item.Id > afterId.Value)
                {
                    result.Add(item);
                }
            }
        }

        return result;
    }

    private static bool MatchesFilter(
        ClientLogEntry entry,
        string? level,
        string? rule,
        string? search,
        bool matchedOnly)
    {
        if (matchedOnly && entry.MatchedIps is not { Length: > 0 } && !entry.BanTriggered)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(rule) &&
            !string.Equals(entry.RuleName, rule, StringComparison.Ordinal) &&
            !(entry.RuleNames?.Contains(rule, StringComparer.Ordinal) ?? false))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(level) && !string.Equals(level, "all", StringComparison.OrdinalIgnoreCase))
        {
            var ok = level.ToLowerInvariant() switch
            {
                "warnings" => entry.Level is "Warning" or "Error" or "Fatal",
                "error" => entry.Level is "Error" or "Fatal",
                "warning" => entry.Level is "Warning",
                "info" => entry.Level is "Information",
                "debug" => entry.Level is "Debug" or "Verbose",
                "matches" => entry.Level is "Match" or "Ban",
                "ban" => entry.Level is "Ban",
                _ => string.Equals(entry.Level, level, StringComparison.OrdinalIgnoreCase),
            };
            if (!ok)
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var match = entry.Message.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        entry.Source.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        (entry.RuleName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (entry.RuleNames?.Any(r => r.Contains(search, StringComparison.OrdinalIgnoreCase)) ?? false) ||
                        (entry.Detail?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (entry.MatchedIps?.Any(ip => ip.Contains(search, StringComparison.OrdinalIgnoreCase)) ?? false);
            if (!match)
            {
                return false;
            }
        }

        return true;
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        return value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength - 1), "…");
    }

    private sealed class Subscriber(string stream, Channel<ClientLogEntry> channel)
    {
        public Channel<ClientLogEntry> Channel { get; } = channel;
        public bool Accepts(string entryStream) => stream == "all" || string.Equals(stream, entryStream, StringComparison.Ordinal);
    }

    private sealed class RingBuffer<T>(int capacity)
    {
        private readonly T[] _items = new T[capacity];
        private int _start;
        private int _count;

        public int Count => _count;

        public T this[int index] => _items[(_start + index) % _items.Length];

        public void Add(T item)
        {
            if (_count < _items.Length)
            {
                _items[(_start + _count) % _items.Length] = item;
                _count++;
            }
            else
            {
                _items[_start] = item;
                _start = (_start + 1) % _items.Length;
            }
        }
    }
}

/// <summary>Forwards Serilog events into <see cref="LiveLogBuffer"/> without blocking callers.</summary>
public sealed class ClientLogSink(LiveLogBuffer buffer) : ILogEventSink
{
    /// <inheritdoc/>
    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        var source = "Client";
        if (logEvent.Properties.TryGetValue("SourceContext", out var contextValue) &&
            contextValue is ScalarValue { Value: string rawContext } &&
            !string.IsNullOrWhiteSpace(rawContext))
        {
            var dot = rawContext.LastIndexOf('.');
            source = dot >= 0 && dot + 1 < rawContext.Length ? rawContext[(dot + 1)..] : rawContext;
        }

        var message = logEvent.RenderMessage(CultureInfo.InvariantCulture);
        var detail = logEvent.Exception is { } ex ? $"{ex.GetType().Name}: {ex.Message}" : null;
        buffer.RecordClientLog(logEvent.Level.ToString(), source, message, detail, logEvent.Timestamp);
    }
}
