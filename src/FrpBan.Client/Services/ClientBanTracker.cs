using FrpBan.Protocol;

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
            if (!record.IsConfirmedActive(now))
            {
                record.LatestServerMessage = null;
            }
        }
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
        }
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
        }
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
        }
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
