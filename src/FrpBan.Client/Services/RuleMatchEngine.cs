using System.Text.Json;
using System.Text.RegularExpressions;
using FrpBan.Client.Matching;
using FrpBan.Protocol;
using Microsoft.Extensions.Logging;

namespace FrpBan.Client.Services;

/// <summary>Outcome of evaluating one complete log line against a single compiled rule.</summary>
/// <param name="Bans">Triggered ban requests, if any.</param>
/// <param name="MatchedIps">Canonical IPs matched on this line.</param>
/// <param name="Detail">Concise summary of threshold progress or ban action for live telemetry.</param>
public sealed record LineEvaluation(IReadOnlyList<BanMatch> Bans, string[] MatchedIps, string? Detail)
{
    /// <summary>Shared empty result to avoid allocating on non-matching lines.</summary>
    public static LineEvaluation NoMatch { get; } = new([], [], null);
}

/// <summary>Evaluates complete log lines against compiled rules. Stateless apart from the rules' own counters.</summary>
public sealed class RuleMatchEngine(ILogger<RuleMatchEngine> logger, TimeProvider? timeProvider = null)
{
    /// <summary>Maximum accepted log-line length in characters.</summary>
    public const int MaxLogLineLength = 65536;

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>Returns canonical IP ban requests for a single complete log line.</summary>
    public IReadOnlyList<BanMatch> ProcessLogLine(string logLine, CompiledRule rule) =>
        EvaluateLogLine(logLine, rule).Bans;

    /// <summary>Evaluates a single complete log line and returns matched IPs, threshold detail, and triggered bans.</summary>
    public LineEvaluation EvaluateLogLine(string logLine, CompiledRule rule)
    {
        if (!rule.Enabled || logLine.Length > MaxLogLineLength)
            return LineEvaluation.NoMatch;
        var ips = ExtractIps(logLine, rule.Expressions);
        if (ips.Count == 0)
            return LineEvaluation.NoMatch;

        var matchedIps = ips.ToArray();
        var action = rule.Definition.Action;
        if (rule.ActionKind == BanActionKind.Immediate)
        {
            var immediateBans = matchedIps.Select(ip => new BanMatch(ip, action.BanDurationSeconds, action.Reason, rule.Name)).ToList();
            var durationLabel = action.BanDurationSeconds == 0 ? "permanent" : $"{action.BanDurationSeconds}s";
            return new LineEvaluation(immediateBans, matchedIps, $"Immediate ban ({durationLabel})");
        }

        var results = new List<BanMatch>();
        List<string>? details = null;
        var state = rule.Threshold!;
        var now = _time.GetUtcNow();
        var cutoff = now.AddSeconds(-action.WindowSeconds);
        lock (state.Gate)
        {
            if (now >= state.NextCleanup)
            {
                foreach (var pair in state.Matches.ToArray())
                {
                    Prune(pair.Value, cutoff);
                    if (pair.Value.Count == 0)
                        state.Matches.Remove(pair.Key);
                }

                state.NextCleanup = now.AddSeconds(Math.Min(action.WindowSeconds, 60));
                state.CapacityWarningLogged = false;
            }

            foreach (var ip in matchedIps)
            {
                if (!state.Matches.TryGetValue(ip, out var matches))
                {
                    if (state.Matches.Count >= rule.Definition.MaxTrackedIps)
                    {
                        if (!state.CapacityWarningLogged)
                            logger.LogWarning("Rule {Rule} reached its tracked IP limit", rule.Name);
                        state.CapacityWarningLogged = true;
                        continue;
                    }

                    state.Matches[ip] = matches = new Queue<DateTimeOffset>();
                }

                Prune(matches, cutoff);
                matches.Enqueue(now);
                var count = matches.Count;
                if (count >= action.MaxMatches)
                {
                    state.Matches.Remove(ip);
                    results.Add(new BanMatch(ip, action.BanDurationSeconds, action.Reason, rule.Name));
                    var durationLabel = action.BanDurationSeconds == 0 ? "permanent" : $"{action.BanDurationSeconds}s";
                    (details ??= []).Add($"{ip}: {count}/{action.MaxMatches} -> ban ({durationLabel})");
                }
                else
                {
                    (details ??= []).Add($"{ip}: {count}/{action.MaxMatches} in {action.WindowSeconds}s");
                }
            }
        }

        return new LineEvaluation(results, matchedIps, details is null ? null : string.Join("; ", details));
    }

    private HashSet<string> ExtractIps(string line, IReadOnlyList<CompiledExpression> expressions)
    {
        var ips = new HashSet<string>(StringComparer.Ordinal);
        JsonDocument? document = null;
        var jsonAttempted = false;
        try
        {
            foreach (var expression in expressions)
            {
                try
                {
                    if (expression.Kind == MatchKind.Regex)
                    {
                        foreach (Match match in expression.Regex!.Matches(line))
                            AddIp(match.Groups["ip"].Value);
                        continue;
                    }

                    if (!jsonAttempted)
                    {
                        jsonAttempted = true;
                        document = JsonDocument.Parse(line);
                    }

                    if (document is null || NavigateJson(document.RootElement, expression.JsonPath!) is not { } value)
                        continue;
                    if (expression.JsonValue is not null)
                    {
                        if (!string.Equals(ReadJsonScalar(value), expression.JsonValue, StringComparison.OrdinalIgnoreCase))
                            continue;
                        // A condition field (e.g. status=401) is not itself an IP address.
                        if (NavigateJson(document.RootElement, expression.IpJsonPath!) is not { } ipValue)
                            continue;
                        value = ipValue;
                    }

                    AddIp(ReadJsonScalar(value));
                }
                catch (RegexMatchTimeoutException)
                {
                    logger.LogWarning("Regex timed out; pattern {Pattern}", expression.Regex);
                }
                catch (JsonException)
                {
                    // A non-JSON log line is a normal non-match.
                }
            }
        }
        finally
        {
            document?.Dispose();
        }

        return ips;

        void AddIp(string? value)
        {
            if (IpAddressUtilities.Normalize(value) is { } ip)
                ips.Add(ip);
        }
    }

    internal static string? ReadJsonScalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        _ => null,
    };

    internal static JsonElement? NavigateJson(JsonElement current, string[] path)
    {
        foreach (var part in path)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out var next))
                return null;
            current = next;
        }

        return current;
    }

    private static void Prune(Queue<DateTimeOffset> matches, DateTimeOffset cutoff)
    {
        while (matches.TryPeek(out var timestamp) && timestamp <= cutoff)
            matches.Dequeue();
    }
}
