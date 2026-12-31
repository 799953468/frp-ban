using FrpBan.Client.Matching;
using Microsoft.Extensions.Logging;

namespace FrpBan.Client.Services;

/// <summary>Reads complete lines from one log source and hands rule matches to a callback.</summary>
public abstract class LogMonitor
{
    protected readonly ILogger _logger;
    protected readonly CompiledRule _rule;
    protected readonly RuleMatchEngine _matchEngine;
    protected readonly Func<IReadOnlyList<BanMatch>, Task> _onMatches;
    private readonly LiveLogBuffer? _logBuffer;
    private readonly ClientStateRegistry? _stateRegistry;
    private readonly string _sourceLabel;

    protected LogMonitor(
        ILogger logger,
        CompiledRule rule,
        RuleMatchEngine matchEngine,
        Func<IReadOnlyList<BanMatch>, Task> onMatches,
        LiveLogBuffer? logBuffer = null,
        ClientStateRegistry? stateRegistry = null)
    {
        _logger = logger;
        _rule = rule;
        _matchEngine = matchEngine;
        _onMatches = onMatches;
        _logBuffer = logBuffer;
        _stateRegistry = stateRegistry;
        _sourceLabel = rule.SourceKind == LogSourceKind.File
            ? rule.Definition.LogSource.Path ?? string.Empty
            : rule.Definition.LogSource.Service ?? string.Empty;
    }

    /// <summary>Monitors until cancelled. Any other completion means the monitor failed.</summary>
    public abstract Task StartAsync(CancellationToken cancellationToken);

    /// <summary>Creates the monitor for the rule's log source.</summary>
    public static LogMonitor Create(
        CompiledRule rule,
        RuleMatchEngine matchEngine,
        Func<IReadOnlyList<BanMatch>, Task> onMatches,
        ILogger logger,
        LiveLogBuffer? logBuffer = null,
        ClientStateRegistry? stateRegistry = null)
    {
        return rule.SourceKind switch
        {
            LogSourceKind.File => new FileLogMonitor(logger, rule, matchEngine, onMatches, logBuffer, stateRegistry),
            LogSourceKind.Journal => new JournalLogMonitor(logger, rule, matchEngine, onMatches, logBuffer, stateRegistry),
            _ => throw new InvalidOperationException($"Unknown log source kind: {rule.SourceKind}"),
        };
    }

    /// <summary>Matches one complete line and delivers any resulting bans.</summary>
    protected async Task ProcessLineAsync(string line)
    {
        var evaluation = _matchEngine.EvaluateLogLine(line, _rule);
        if (_stateRegistry is not null && evaluation.MatchedIps.Length > 0)
        {
            _stateRegistry.RecordLineEvaluation(_rule.Name, matched: true, evaluation.Bans.Count);
        }

        _logBuffer?.RecordSourceLine(
            _rule.Name,
            _sourceLabel,
            line,
            evaluation.MatchedIps,
            evaluation.Bans.Count > 0,
            evaluation.Detail);

        if (evaluation.Bans.Count > 0)
            await _onMatches(evaluation.Bans).ConfigureAwait(false);
    }
}
