using FrpBan.Client.Matching;
using Microsoft.Extensions.Logging;

namespace FrpBan.Client.Services;

/// <summary>
/// Reads complete lines from one physical log source and fans them out to every rule subscribed
/// to that source, avoiding duplicate watchers, file streams, and journalctl subprocesses.
/// </summary>
public abstract class LogMonitor
{
    protected readonly ILogger _logger;
    protected readonly IReadOnlyList<CompiledRule> _rules;
    protected readonly CompiledRule _rule;
    protected readonly RuleMatchEngine _matchEngine;
    protected readonly Func<IReadOnlyList<BanMatch>, Task> _onMatches;
    private readonly LiveLogBuffer? _logBuffer;
    private readonly ClientStateRegistry? _stateRegistry;
    private readonly string _sourceLabel;
    private readonly string[] _ruleNames;

    protected LogMonitor(
        ILogger logger,
        CompiledRule rule,
        RuleMatchEngine matchEngine,
        Func<IReadOnlyList<BanMatch>, Task> onMatches,
        LiveLogBuffer? logBuffer = null,
        ClientStateRegistry? stateRegistry = null)
        : this(logger, [rule], matchEngine, onMatches, logBuffer, stateRegistry)
    {
    }

    protected LogMonitor(
        ILogger logger,
        IReadOnlyList<CompiledRule> rules,
        RuleMatchEngine matchEngine,
        Func<IReadOnlyList<BanMatch>, Task> onMatches,
        LiveLogBuffer? logBuffer = null,
        ClientStateRegistry? stateRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Count == 0)
        {
            throw new ArgumentException("At least one compiled rule is required.", nameof(rules));
        }

        _logger = logger;
        _rules = rules;
        _rule = rules[0];
        _matchEngine = matchEngine;
        _onMatches = onMatches;
        _logBuffer = logBuffer;
        _stateRegistry = stateRegistry;
        _sourceLabel = _rule.SourceKind == LogSourceKind.File
            ? _rule.Definition.LogSource.Path ?? string.Empty
            : _rule.Definition.LogSource.Service ?? string.Empty;
        _ruleNames = rules.Select(r => r.Name).ToArray();
    }

    /// <summary>Rules evaluated by this shared log monitor.</summary>
    public IReadOnlyList<CompiledRule> Rules => _rules;

    /// <summary>Monitors until cancelled. Any other completion means the monitor failed.</summary>
    public abstract Task StartAsync(CancellationToken cancellationToken);

    /// <summary>Creates a monitor for a single rule's log source.</summary>
    public static LogMonitor Create(
        CompiledRule rule,
        RuleMatchEngine matchEngine,
        Func<IReadOnlyList<BanMatch>, Task> onMatches,
        ILogger logger,
        LiveLogBuffer? logBuffer = null,
        ClientStateRegistry? stateRegistry = null)
    {
        return CreateForSource([rule], matchEngine, onMatches, logger, logBuffer, stateRegistry);
    }

    /// <summary>
    /// Groups rules by canonical physical log source (file path or systemd unit) so each unique
    /// source is watched by a single monitor that fans out each line to all subscribed rules.
    /// </summary>
    public static IReadOnlyList<LogMonitor> CreateGrouped(
        IReadOnlyList<CompiledRule> rules,
        RuleMatchEngine matchEngine,
        Func<IReadOnlyList<BanMatch>, Task> onMatches,
        ILogger logger,
        LiveLogBuffer? logBuffer = null,
        ClientStateRegistry? stateRegistry = null)
    {
        var keyComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var grouped = new Dictionary<(LogSourceKind Kind, string Target), List<CompiledRule>>(
            new SourceKeyComparer(keyComparer));
        var order = new List<(LogSourceKind Kind, string Target)>();

        foreach (var rule in rules)
        {
            var key = CanonicalSourceKey(rule);
            if (!grouped.TryGetValue(key, out var bucket))
            {
                bucket = [];
                grouped[key] = bucket;
                order.Add(key);
            }

            bucket.Add(rule);
        }

        var monitors = new List<LogMonitor>(order.Count);
        foreach (var key in order)
        {
            var bucket = grouped[key];
            if (bucket.Count > 1)
            {
                logger.LogInformation("Sharing one {Kind} monitor for {Target} across {Count} rules: {Rules}",
                    key.Kind, key.Target, bucket.Count, string.Join(", ", bucket.Select(r => r.Name)));
            }

            monitors.Add(CreateForSource(bucket, matchEngine, onMatches, logger, logBuffer, stateRegistry));
        }

        return monitors;
    }

    internal static (LogSourceKind Kind, string Target) CanonicalSourceKey(CompiledRule rule)
    {
        return rule.SourceKind switch
        {
            LogSourceKind.File => (LogSourceKind.File, Path.GetFullPath(rule.Definition.LogSource.Path ?? string.Empty)),
            LogSourceKind.Journal => (LogSourceKind.Journal, (rule.Definition.LogSource.Service ?? string.Empty).Trim()),
            _ => throw new InvalidOperationException($"Unknown log source kind: {rule.SourceKind}"),
        };
    }

    private static LogMonitor CreateForSource(
        IReadOnlyList<CompiledRule> rules,
        RuleMatchEngine matchEngine,
        Func<IReadOnlyList<BanMatch>, Task> onMatches,
        ILogger logger,
        LiveLogBuffer? logBuffer,
        ClientStateRegistry? stateRegistry)
    {
        return rules[0].SourceKind switch
        {
            LogSourceKind.File => new FileLogMonitor(logger, rules, matchEngine, onMatches, logBuffer, stateRegistry),
            LogSourceKind.Journal => new JournalLogMonitor(logger, rules, matchEngine, onMatches, logBuffer, stateRegistry),
            _ => throw new InvalidOperationException($"Unknown log source kind: {rules[0].SourceKind}"),
        };
    }

    /// <summary>Evaluates one complete line against all subscribed rules and delivers any resulting bans.</summary>
    protected async Task ProcessLineAsync(string line)
    {
        List<BanMatch>? allBans = null;
        var anyMatched = false;

        for (var i = 0; i < _rules.Count; i++)
        {
            var rule = _rules[i];
            var evaluation = _matchEngine.EvaluateLogLine(line, rule);
            if (evaluation.MatchedIps.Length > 0)
            {
                anyMatched = true;
                _stateRegistry?.RecordLineEvaluation(rule.Name, matched: true, evaluation.Bans.Count);
                _logBuffer?.RecordSourceLine(
                    rule.Name,
                    _sourceLabel,
                    line,
                    evaluation.MatchedIps,
                    evaluation.Bans.Count > 0,
                    evaluation.Detail);

                if (evaluation.Bans.Count > 0)
                {
                    allBans ??= new List<BanMatch>(evaluation.Bans.Count);
                    allBans.AddRange(evaluation.Bans);
                }
            }
        }

        // Emit unmatched source lines only once even when multiple rules share this log file/unit.
        if (!anyMatched)
        {
            _logBuffer?.RecordSourceLine(
                _rules[0].Name,
                _sourceLabel,
                line,
                matchedIps: null,
                banTriggered: false,
                detail: null,
                sharedRuleNames: _ruleNames.Length > 1 ? _ruleNames : null);
        }

        if (allBans is { Count: > 0 })
        {
            await _onMatches(allBans).ConfigureAwait(false);
        }
    }

    private sealed class SourceKeyComparer(StringComparer targetComparer)
        : IEqualityComparer<(LogSourceKind Kind, string Target)>
    {
        public bool Equals((LogSourceKind Kind, string Target) x, (LogSourceKind Kind, string Target) y) =>
            x.Kind == y.Kind && targetComparer.Equals(x.Target, y.Target);

        public int GetHashCode((LogSourceKind Kind, string Target) obj) =>
            HashCode.Combine(obj.Kind, targetComparer.GetHashCode(obj.Target));
    }
}
