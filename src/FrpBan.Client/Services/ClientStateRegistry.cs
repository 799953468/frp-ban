using FrpBan.Client.Matching;

namespace FrpBan.Client.Services;

/// <summary>Runtime metrics and metadata for one loaded rule.</summary>
public sealed record RuleRuntimeSnapshot(
    CompiledRule Rule,
    long MatchedLines,
    long TriggeredBans,
    DateTimeOffset? LastMatchAt,
    int ActiveTrackedIps);

/// <summary>Tracks loaded rules and lightweight runtime match counters for the client UI.</summary>
public sealed class ClientStateRegistry
{
    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private IReadOnlyList<CompiledRule> _rules = [];
    private Dictionary<string, RuleCounters> _counters = new(StringComparer.Ordinal);

    /// <summary>Creates an empty registry stamped with the startup time.</summary>
    public ClientStateRegistry(TimeProvider? timeProvider = null)
    {
        _time = timeProvider ?? TimeProvider.System;
        StartedAt = _time.GetUtcNow();
    }

    private int _activeMonitorCount;
    private DateTimeOffset? _lastRulesReloadAt;

    /// <summary>UTC timestamp when the client process initialized.</summary>
    public DateTimeOffset StartedAt { get; }

    /// <summary>Number of deduplicated shared log-source monitors currently running.</summary>
    public int ActiveMonitorCount => Volatile.Read(ref _activeMonitorCount);

    /// <summary>UTC timestamp of the latest successful hot reload, if any.</summary>
    public DateTimeOffset? LastRulesReloadAt
    {
        get
        {
            lock (_gate) return _lastRulesReloadAt;
        }
    }

    /// <summary>Publishes compiled rules loaded at startup or hot reload, preserving counters for unchanged rule names.</summary>
    public void SetRules(IReadOnlyList<CompiledRule> rules, int activeMonitorCount = 0, bool isReload = false)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var copy = rules.ToArray();

        lock (_gate)
        {
            var counters = new Dictionary<string, RuleCounters>(copy.Length, StringComparer.Ordinal);
            foreach (var rule in copy)
            {
                counters[rule.Name] = _counters.TryGetValue(rule.Name, out var existing)
                    ? existing
                    : new RuleCounters();
            }

            _rules = copy;
            _counters = counters;
            Volatile.Write(ref _activeMonitorCount, activeMonitorCount);
            if (isReload)
            {
                _lastRulesReloadAt = _time.GetUtcNow();
            }
        }
    }

    /// <summary>Returns a snapshot of all currently loaded rules.</summary>
    public IReadOnlyList<CompiledRule> GetRules()
    {
        lock (_gate)
        {
            return _rules;
        }
    }

    /// <summary>Finds a loaded rule by exact ordinal name.</summary>
    public CompiledRule? FindRule(string name)
    {
        lock (_gate)
        {
            foreach (var rule in _rules)
            {
                if (string.Equals(rule.Name, name, StringComparison.Ordinal))
                {
                    return rule;
                }
            }

            return null;
        }
    }

    /// <summary>Increments match and ban counters for one monitored line evaluation.</summary>
    public void RecordLineEvaluation(string ruleName, bool matched, int triggeredBanCount)
    {
        if (!matched && triggeredBanCount <= 0)
        {
            return;
        }

        RuleCounters? counter;
        lock (_gate)
        {
            _counters.TryGetValue(ruleName, out counter);
        }

        if (counter is null)
        {
            return;
        }

        if (matched)
        {
            Interlocked.Increment(ref counter.MatchedLines);
            Interlocked.Exchange(ref counter.LastMatchTicks, _time.GetUtcNow().UtcTicks);
        }

        if (triggeredBanCount > 0)
        {
            Interlocked.Add(ref counter.TriggeredBans, triggeredBanCount);
        }
    }

    /// <summary>Returns runtime snapshots for every loaded rule.</summary>
    public RuleRuntimeSnapshot[] GetRuleSnapshots()
    {
        IReadOnlyList<CompiledRule> rules;
        Dictionary<string, RuleCounters> counters;
        lock (_gate)
        {
            rules = _rules;
            counters = _counters;
        }

        var now = _time.GetUtcNow();
        var snapshots = new RuleRuntimeSnapshot[rules.Count];
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            counters.TryGetValue(rule.Name, out var counter);
            var ticks = counter is null ? 0 : Interlocked.Read(ref counter.LastMatchTicks);
            snapshots[i] = new RuleRuntimeSnapshot(
                rule,
                counter is null ? 0 : Interlocked.Read(ref counter.MatchedLines),
                counter is null ? 0 : Interlocked.Read(ref counter.TriggeredBans),
                ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null,
                rule.GetActiveTrackedCount(now));
        }

        return snapshots;
    }

    private sealed class RuleCounters
    {
        public long MatchedLines;
        public long TriggeredBans;
        public long LastMatchTicks;
    }
}
