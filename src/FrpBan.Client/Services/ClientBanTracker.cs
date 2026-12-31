using System.Text.Json;
using System.Text.Json.Serialization;
using FrpBan.Protocol;
using Microsoft.Extensions.Logging;

namespace FrpBan.Client.Services;

/// <summary>Delivery lifecycle state of a client-detected ban.</summary>
public enum ClientBanDeliveryStatus
{
    /// <summary>Queued locally and awaiting transmission.</summary>
    Pending,

    /// <summary>Delivery failed transiently or server is disconnected; retrying.</summary>
    Retrying,

    /// <summary>Server applied or extended the ban.</summary>
    Applied,

    /// <summary>Server reported an equal or stronger ban already exists.</summary>
    AlreadyBanned,

    /// <summary>Server rejected the ban because the address is exempt.</summary>
    Exempt,

    /// <summary>Server rejected the ban as invalid.</summary>
    Invalid,

    /// <summary>Server rejected the ban because ban capacity is full.</summary>
    CapacityReached,
}

/// <summary>Immutable snapshot of one tracked IP banned or attempted by this client.</summary>
public sealed record ClientBanRecord(
    string Ip,
    string RuleName,
    string Reason,
    int? DurationSeconds,
    string DeliveryStatus,
    string EffectiveState,
    string? ServerMessage,
    DateTimeOffset FirstTriggeredAt,
    DateTimeOffset LastTriggeredAt,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset? ExpiresAt,
    bool IsPermanent,
    bool UsesServerDefaultDuration,
    int TriggerCount,
    int PendingDeliveries);

/// <summary>Aggregate client ban tracking snapshot.</summary>
public sealed record ClientBanSnapshot(
    ClientBanRecord[] Items,
    int ActiveCount,
    int PendingCount,
    int RejectedCount,
    int ExpiredCount,
    int TotalTracked,
    long TotalTriggers);

/// <summary>Outcome of reconciling local client ban history against active server bans.</summary>
public sealed record ClientBanSyncSummary(
    int ImportedCount,
    int UpdatedCount,
    int ReconciledRemovedCount,
    int ServerTotalCount,
    DateTimeOffset SyncedAt);

/// <summary>
/// Bounded, thread-safe in-memory tracker for bans detected and delivered by this client.
/// Preserves stronger active bans when weaker matches follow, mirroring server semantics.
/// </summary>
public sealed class ClientBanTracker
{
    /// <summary>Default maximum distinct IPs retained in client UI history.</summary>
    public const int DefaultMaxEntries = 10_000;

    private readonly object _gate = new();
    private readonly Dictionary<string, MutableBanRecord> _entries = new(StringComparer.Ordinal);
    private readonly int _maxEntries;
    private readonly TimeProvider _time;
    private long _totalTriggers;
    private long _version;

    /// <summary>Raised outside the internal lock whenever tracked ban state changes.</summary>
    public event Action? Changed;

    /// <summary>Monotonically increasing state version incremented on every mutation.</summary>
    public long Version => Volatile.Read(ref _version);

    /// <summary>Creates a bounded tracker using <paramref name="timeProvider"/> for timestamps and expiry checks.</summary>
    public ClientBanTracker(int maxEntries = DefaultMaxEntries, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
        _maxEntries = maxEntries;
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Records a newly matched ban placed on the delivery queue.</summary>
    public void RecordQueued(BanMatch match)
    {
        ArgumentNullException.ThrowIfNull(match);
        var now = _time.GetUtcNow();
        var ip = CanonicalIp(match.Ip);
        var ruleName = NormalizeRuleName(match.RuleName);

        lock (_gate)
        {
            _totalTriggers++;
            if (!_entries.TryGetValue(ip, out var record))
            {
                EnsureCapacity(now);
                record = new MutableBanRecord(ip, ruleName, match.Reason, match.DurationSeconds, now);
                _entries.Add(ip, record);
            }
            else
            {
                record.TriggerCount++;
                record.LastTriggeredAt = now;
                if (!record.IsConfirmedActive(now))
                {
                    record.DisplayRuleName = ruleName;
                    record.DisplayReason = match.Reason;
                    record.DisplayDurationSeconds = match.DurationSeconds;
                }
            }

            record.PendingDeliveries++;
            record.LatestStatus = ClientBanDeliveryStatus.Pending;
            record.SyncedFromOtherNode = false;
            if (!record.IsConfirmedActive(now))
            {
                record.LatestServerMessage = null;
            }

            Interlocked.Increment(ref _version);
        }

        NotifyChanged();
    }

    /// <summary>Reverts a queued record when enqueuing was cancelled before the channel accepted it.</summary>
    internal void CancelQueued(BanMatch match)
    {
        var ip = CanonicalIp(match.Ip);
        lock (_gate)
        {
            if (_totalTriggers > 0)
            {
                _totalTriggers--;
            }

            if (!_entries.TryGetValue(ip, out var record))
            {
                return;
            }

            if (record.PendingDeliveries > 0)
            {
                record.PendingDeliveries--;
            }

            if (record.TriggerCount > 1)
            {
                record.TriggerCount--;
            }
            else if (!record.HasConfirmedBan && record.PendingDeliveries == 0)
            {
                _entries.Remove(ip);
            }

            Interlocked.Increment(ref _version);
        }

        NotifyChanged();
    }

    /// <summary>Marks a queued ban as retrying due to disconnect or retryable server status.</summary>
    public void RecordRetrying(BanMatch match, string? message)
    {
        ArgumentNullException.ThrowIfNull(match);
        var ip = CanonicalIp(match.Ip);

        lock (_gate)
        {
            if (!_entries.TryGetValue(ip, out var record))
            {
                return;
            }

            record.LatestStatus = ClientBanDeliveryStatus.Retrying;
            if (!string.IsNullOrWhiteSpace(message))
            {
                record.LatestServerMessage = message;
            }

            Interlocked.Increment(ref _version);
        }

        NotifyChanged();
    }

    /// <summary>Records the terminal server outcome for a delivered ban request.</summary>
    public void RecordOutcome(BanMatch match, BanStatus status, string? message)
    {
        ArgumentNullException.ThrowIfNull(match);
        var now = _time.GetUtcNow();
        var ip = CanonicalIp(match.Ip);
        var ruleName = NormalizeRuleName(match.RuleName);
        var deliveryStatus = MapStatus(status);

        lock (_gate)
        {
            if (!_entries.TryGetValue(ip, out var record))
            {
                EnsureCapacity(now);
                record = new MutableBanRecord(ip, ruleName, match.Reason, match.DurationSeconds, now);
                _entries.Add(ip, record);
            }

            if (record.PendingDeliveries > 0)
            {
                record.PendingDeliveries--;
            }

            record.LastDeliveredAt = now;
            record.LatestStatus = deliveryStatus;
            record.LatestServerMessage = string.IsNullOrWhiteSpace(message) ? null : message;

            if (status.IsSuccess())
            {
                ApplyConfirmedBan(record, ruleName, match.Reason, match.DurationSeconds, now);
            }
            else if (!record.IsConfirmedActive(now))
            {
                record.HasConfirmedBan = false;
                record.ConfirmedPermanent = false;
                record.ConfirmedUsesServerDefault = false;
                record.ConfirmedExpiresAt = null;
                record.DisplayRuleName = ruleName;
                record.DisplayReason = match.Reason;
                record.DisplayDurationSeconds = match.DurationSeconds;
            }

            record.SyncedFromOtherNode = false;
            Interlocked.Increment(ref _version);
        }

        NotifyChanged();
    }

    /// <summary>
    /// Reconciles local ban tracking against active server bans.
    /// Imports missing active bans, updates server-extended expiries while preserving local rule metadata,
    /// and marks locally active bans that were removed on the server as expired/unbanned.
    /// </summary>
    public ClientBanSyncSummary ReconcileFromServer(
        IReadOnlyList<SyncedBanItem> serverBans,
        bool includeAllNodes,
        string? localNodeName = null)
    {
        ArgumentNullException.ThrowIfNull(serverBans);
        var now = _time.GetUtcNow();
        var serverByIp = new Dictionary<string, SyncedBanItem>(serverBans.Count, StringComparer.Ordinal);
        foreach (var item in serverBans)
        {
            if (string.IsNullOrWhiteSpace(item.Ip))
            {
                continue;
            }

            serverByIp[CanonicalIp(item.Ip)] = item;
        }

        var imported = 0;
        var updated = 0;
        var reconciledRemoved = 0;
        var mutated = false;

        lock (_gate)
        {
            foreach (var (ip, item) in serverByIp)
            {
                var belongsToLocalNode = !string.IsNullOrWhiteSpace(item.SourceNode) &&
                                         !string.IsNullOrWhiteSpace(localNodeName) &&
                                         string.Equals(item.SourceNode, localNodeName, StringComparison.OrdinalIgnoreCase);
                var fromOtherNode = !belongsToLocalNode;

                if (_entries.TryGetValue(ip, out var existing))
                {
                    var changed = false;
                    var incomingPermanent = item.ExpiresAt is null;
                    if (!existing.IsConfirmedActive(now) ||
                        existing.ConfirmedPermanent != incomingPermanent ||
                        existing.ConfirmedUsesServerDefault ||
                        existing.ConfirmedExpiresAt != item.ExpiresAt)
                    {
                        existing.HasConfirmedBan = true;
                        existing.ConfirmedPermanent = incomingPermanent;
                        existing.ConfirmedUsesServerDefault = false;
                        existing.ConfirmedExpiresAt = item.ExpiresAt;
                        existing.LastDeliveredAt ??= item.BannedAt;
                        if (existing.LatestStatus is not (ClientBanDeliveryStatus.Applied or ClientBanDeliveryStatus.AlreadyBanned))
                        {
                            existing.LatestStatus = ClientBanDeliveryStatus.Applied;
                        }

                        changed = true;
                    }

                    if (changed)
                    {
                        updated++;
                        mutated = true;
                    }
                }
                else
                {
                    EnsureCapacity(now);
                    var ruleLabel = DeriveSyncedRuleName(item, includeAllNodes, localNodeName);
                    int? durationSeconds = item.ExpiresAt is null
                        ? 0
                        : Math.Max(1, (int)Math.Ceiling((item.ExpiresAt.Value - item.BannedAt).TotalSeconds));
                    var record = new MutableBanRecord(ip, ruleLabel, item.Reason, durationSeconds, item.BannedAt)
                    {
                        LastTriggeredAt = item.BannedAt,
                        LastDeliveredAt = item.BannedAt,
                        TriggerCount = 1,
                        PendingDeliveries = 0,
                        LatestStatus = ClientBanDeliveryStatus.Applied,
                        LatestServerMessage = "Synced from server",
                        HasConfirmedBan = true,
                        ConfirmedPermanent = item.ExpiresAt is null,
                        ConfirmedUsesServerDefault = false,
                        ConfirmedExpiresAt = item.ExpiresAt,
                        SyncedFromOtherNode = fromOtherNode,
                    };
                    _entries.Add(ip, record);
                    imported++;
                    mutated = true;
                }
            }

            foreach (var (ip, entry) in _entries)
            {
                if (!entry.IsConfirmedActive(now) || entry.PendingDeliveries > 0 || serverByIp.ContainsKey(ip))
                {
                    continue;
                }

                // During node-scoped sync, only reconcile entries that were applied by this node
                // (avoid clearing AlreadyBanned records owned by another node or manual entries).
                if (!includeAllNodes &&
                    (entry.SyncedFromOtherNode || entry.LatestStatus != ClientBanDeliveryStatus.Applied))
                {
                    continue;
                }

                entry.ConfirmedPermanent = false;
                entry.ConfirmedUsesServerDefault = false;
                entry.ConfirmedExpiresAt = now;
                entry.LatestServerMessage = "Removed on server";
                reconciledRemoved++;
                mutated = true;
            }

            if (mutated)
            {
                Interlocked.Increment(ref _version);
            }
        }

        if (mutated)
        {
            NotifyChanged();
        }

        return new ClientBanSyncSummary(imported, updated, reconciledRemoved, serverByIp.Count, now);
    }

    /// <summary>Loads persisted ban history from disk when present. Corrupt or unreadable files are logged and skipped.</summary>
    public int LoadFromFile(string path, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            return 0;
        }

        ClientBanHistoryDocument? doc;
        try
        {
            using var stream = File.OpenRead(path);
            doc = JsonSerializer.Deserialize(stream, ClientBanHistoryJsonContext.Default.ClientBanHistoryDocument);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not load client ban history from {Path}; starting with empty history", path);
            return 0;
        }

        if (doc?.Entries is null)
        {
            return 0;
        }

        var now = _time.GetUtcNow();
        var loaded = 0;

        lock (_gate)
        {
            _totalTriggers = Math.Max(_totalTriggers, Math.Max(0, doc.TotalTriggers));
            foreach (var item in doc.Entries)
            {
                if (string.IsNullOrWhiteSpace(item.Ip))
                {
                    continue;
                }

                var ip = CanonicalIp(item.Ip);
                if (_entries.ContainsKey(ip))
                {
                    continue;
                }

                EnsureCapacity(now);
                var status = Enum.TryParse<ClientBanDeliveryStatus>(item.LatestStatus, ignoreCase: true, out var parsed)
                    ? parsed
                    : ClientBanDeliveryStatus.Applied;
                var record = new MutableBanRecord(
                    ip,
                    NormalizeRuleName(item.RuleName),
                    string.IsNullOrWhiteSpace(item.Reason) ? "client request" : item.Reason,
                    item.DurationSeconds,
                    item.FirstTriggeredAt)
                {
                    LastTriggeredAt = item.LastTriggeredAt == default ? item.FirstTriggeredAt : item.LastTriggeredAt,
                    LastDeliveredAt = item.LastDeliveredAt,
                    TriggerCount = Math.Max(1, item.TriggerCount),
                    // In-memory delivery queue does not survive restart; never restore phantom pending deliveries.
                    PendingDeliveries = 0,
                    LatestStatus = status,
                    LatestServerMessage = item.LatestServerMessage,
                    HasConfirmedBan = item.HasConfirmedBan,
                    ConfirmedPermanent = item.ConfirmedPermanent,
                    ConfirmedUsesServerDefault = item.ConfirmedUsesServerDefault,
                    ConfirmedExpiresAt = item.ConfirmedExpiresAt,
                    SyncedFromOtherNode = item.SyncedFromOtherNode,
                };
                _entries.Add(ip, record);
                loaded++;
            }
        }

        logger?.LogInformation("Loaded {Count} tracked ban record(s) from {Path}", loaded, path);
        return loaded;
    }

    /// <summary>Atomically writes the current ban history snapshot to <paramref name="path"/>.</summary>
    public async Task SaveToFileAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ClientBanHistoryDocument document;
        lock (_gate)
        {
            var entries = new ClientBanHistoryEntry[_entries.Count];
            var index = 0;
            foreach (var entry in _entries.Values)
            {
                entries[index++] = new ClientBanHistoryEntry(
                    entry.Ip,
                    entry.DisplayRuleName,
                    entry.DisplayReason,
                    entry.DisplayDurationSeconds,
                    entry.LatestStatus.ToString(),
                    entry.LatestServerMessage,
                    entry.FirstTriggeredAt,
                    entry.LastTriggeredAt,
                    entry.LastDeliveredAt,
                    entry.TriggerCount,
                    entry.HasConfirmedBan,
                    entry.ConfirmedPermanent,
                    entry.ConfirmedUsesServerDefault,
                    entry.ConfirmedExpiresAt,
                    entry.SyncedFromOtherNode);
            }

            document = new ClientBanHistoryDocument(1, _time.GetUtcNow(), _totalTriggers, entries);
        }

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 16_384,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    document,
                    ClientBanHistoryJsonContext.Default.ClientBanHistoryDocument,
                    cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    private void NotifyChanged()
    {
        Changed?.Invoke();
    }

    private static string DeriveSyncedRuleName(SyncedBanItem item, bool includeAllNodes, string? localNodeName)
    {
        if (includeAllNodes && !string.IsNullOrWhiteSpace(item.SourceNode) &&
            !string.Equals(item.SourceNode, localNodeName, StringComparison.OrdinalIgnoreCase))
        {
            return $"node:{item.SourceNode}";
        }

        return string.IsNullOrWhiteSpace(item.SourceNode) ? "server-manual" : "server-sync";
    }

    /// <summary>Returns a consistent point-in-time snapshot of all tracked bans and summary counts.</summary>
    public ClientBanSnapshot GetSnapshot()
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            var items = new ClientBanRecord[_entries.Count];
            var active = 0;
            var pending = 0;
            var rejected = 0;
            var expired = 0;
            var index = 0;

            foreach (var entry in _entries.Values)
            {
                var record = entry.ToRecord(now);
                items[index++] = record;
                switch (record.EffectiveState)
                {
                    case "active":
                        active++;
                        break;
                    case "pending":
                        pending++;
                        break;
                    case "rejected":
                        rejected++;
                        break;
                    case "expired":
                        expired++;
                        break;
                }
            }

            return new ClientBanSnapshot(items, active, pending, rejected, expired, items.Length, _totalTriggers);
        }
    }

    private static void ApplyConfirmedBan(
        MutableBanRecord record,
        string ruleName,
        string reason,
        int? durationSeconds,
        DateTimeOffset now)
    {
        var existingActive = record.IsConfirmedActive(now);
        var incomingPermanent = durationSeconds == 0;
        var incomingServerDefault = durationSeconds is null;
        DateTimeOffset? incomingExpiry = durationSeconds is > 0 ? now.AddSeconds(durationSeconds.Value) : null;

        if (!existingActive)
        {
            record.HasConfirmedBan = true;
            record.ConfirmedPermanent = incomingPermanent;
            record.ConfirmedUsesServerDefault = incomingServerDefault;
            record.ConfirmedExpiresAt = incomingExpiry;
            record.DisplayRuleName = ruleName;
            record.DisplayReason = reason;
            record.DisplayDurationSeconds = durationSeconds;
            return;
        }

        // Preserve existing stronger protection, matching server BanService behavior.
        if (record.ConfirmedPermanent)
        {
            return;
        }

        if (incomingPermanent)
        {
            record.ConfirmedPermanent = true;
            record.ConfirmedUsesServerDefault = false;
            record.ConfirmedExpiresAt = null;
            record.DisplayRuleName = ruleName;
            record.DisplayReason = reason;
            record.DisplayDurationSeconds = 0;
            return;
        }

        if (incomingExpiry is not null &&
            (record.ConfirmedExpiresAt is null || incomingExpiry > record.ConfirmedExpiresAt))
        {
            record.ConfirmedUsesServerDefault = false;
            record.ConfirmedExpiresAt = incomingExpiry;
            record.DisplayRuleName = ruleName;
            record.DisplayReason = reason;
            record.DisplayDurationSeconds = durationSeconds;
        }
    }

    private void EnsureCapacity(DateTimeOffset now)
    {
        if (_entries.Count < _maxEntries)
        {
            return;
        }

        string? victimKey = null;
        var victimPriority = int.MaxValue;
        var victimTime = DateTimeOffset.MaxValue;

        // Evict expired/rejected records first, then active records, and only evict pending records last.
        foreach (var (key, entry) in _entries)
        {
            var state = entry.GetEffectiveState(now);
            var priority = state switch
            {
                "expired" => 0,
                "rejected" => 1,
                "active" => 2,
                _ => 3,
            };

            if (priority < victimPriority || (priority == victimPriority && entry.LastTriggeredAt < victimTime))
            {
                victimKey = key;
                victimPriority = priority;
                victimTime = entry.LastTriggeredAt;
            }
        }

        if (victimKey is not null)
        {
            _entries.Remove(victimKey);
        }
    }

    private static string CanonicalIp(string ip) => IpAddressUtilities.Normalize(ip) ?? ip;

    private static string NormalizeRuleName(string? ruleName) =>
        string.IsNullOrWhiteSpace(ruleName) ? "Rule" : ruleName;

    private static ClientBanDeliveryStatus MapStatus(BanStatus status) => status switch
    {
        BanStatus.Applied => ClientBanDeliveryStatus.Applied,
        BanStatus.AlreadyBanned => ClientBanDeliveryStatus.AlreadyBanned,
        BanStatus.Exempt => ClientBanDeliveryStatus.Exempt,
        BanStatus.Invalid => ClientBanDeliveryStatus.Invalid,
        BanStatus.CapacityReached => ClientBanDeliveryStatus.CapacityReached,
        _ => ClientBanDeliveryStatus.Retrying,
    };

    private sealed class MutableBanRecord(
        string ip,
        string ruleName,
        string reason,
        int? durationSeconds,
        DateTimeOffset now)
    {
        public string Ip { get; } = ip;
        public string DisplayRuleName { get; set; } = ruleName;
        public string DisplayReason { get; set; } = reason;
        public int? DisplayDurationSeconds { get; set; } = durationSeconds;
        public DateTimeOffset FirstTriggeredAt { get; } = now;
        public DateTimeOffset LastTriggeredAt { get; set; } = now;
        public DateTimeOffset? LastDeliveredAt { get; set; }
        public int TriggerCount { get; set; } = 1;
        public int PendingDeliveries { get; set; }
        public ClientBanDeliveryStatus LatestStatus { get; set; } = ClientBanDeliveryStatus.Pending;
        public string? LatestServerMessage { get; set; }
        public bool HasConfirmedBan { get; set; }
        public bool ConfirmedPermanent { get; set; }
        public bool ConfirmedUsesServerDefault { get; set; }
        public DateTimeOffset? ConfirmedExpiresAt { get; set; }
        public bool SyncedFromOtherNode { get; set; }

        public bool IsConfirmedActive(DateTimeOffset now) =>
            HasConfirmedBan && (ConfirmedPermanent || ConfirmedUsesServerDefault ||
                                (ConfirmedExpiresAt is { } expires && expires > now));

        public string GetEffectiveState(DateTimeOffset now)
        {
            if (IsConfirmedActive(now))
            {
                return "active";
            }

            if (PendingDeliveries > 0 || LatestStatus is ClientBanDeliveryStatus.Pending or ClientBanDeliveryStatus.Retrying)
            {
                return "pending";
            }

            if (LatestStatus is ClientBanDeliveryStatus.Exempt or ClientBanDeliveryStatus.Invalid
                or ClientBanDeliveryStatus.CapacityReached)
            {
                return "rejected";
            }

            return HasConfirmedBan ? "expired" : "pending";
        }

        public ClientBanRecord ToRecord(DateTimeOffset now)
        {
            var state = GetEffectiveState(now);
            var status = state switch
            {
                "active" when LatestStatus is not (ClientBanDeliveryStatus.Applied or ClientBanDeliveryStatus.AlreadyBanned)
                    => ClientBanDeliveryStatus.Applied,
                _ => LatestStatus,
            };

            return new ClientBanRecord(
                Ip,
                DisplayRuleName,
                DisplayReason,
                DisplayDurationSeconds,
                status.ToString(),
                state,
                LatestServerMessage,
                FirstTriggeredAt,
                LastTriggeredAt,
                LastDeliveredAt,
                HasConfirmedBan ? ConfirmedExpiresAt : null,
                HasConfirmedBan ? ConfirmedPermanent : DisplayDurationSeconds == 0,
                HasConfirmedBan ? ConfirmedUsesServerDefault : DisplayDurationSeconds is null,
                TriggerCount,
                PendingDeliveries);
        }
    }
}

internal sealed record ClientBanHistoryDocument(
    int Version,
    DateTimeOffset SavedAt,
    long TotalTriggers,
    ClientBanHistoryEntry[] Entries);

internal sealed record ClientBanHistoryEntry(
    string Ip,
    string RuleName,
    string Reason,
    int? DurationSeconds,
    string LatestStatus,
    string? LatestServerMessage,
    DateTimeOffset FirstTriggeredAt,
    DateTimeOffset LastTriggeredAt,
    DateTimeOffset? LastDeliveredAt,
    int TriggerCount,
    bool HasConfirmedBan,
    bool ConfirmedPermanent,
    bool ConfirmedUsesServerDefault,
    DateTimeOffset? ConfirmedExpiresAt,
    bool SyncedFromOtherNode = false);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ClientBanHistoryDocument))]
internal partial class ClientBanHistoryJsonContext : JsonSerializerContext
{
}
