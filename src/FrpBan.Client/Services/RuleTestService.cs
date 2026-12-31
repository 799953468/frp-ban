using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using FrpBan.Client.Matching;
using FrpBan.Protocol;

namespace FrpBan.Client.Services;

/// <summary>Input to the isolated dry-run rule tester.</summary>
public sealed record RuleTestInput(
    string Mode,
    string? RuleName,
    bool IncludeDisabled,
    string? Yaml,
    string[] Lines);

/// <summary>Summary of a rule evaluated during a dry run.</summary>
public sealed record EvaluatedRuleInfo(
    string Name,
    bool Enabled,
    string SourceType,
    string SourceTarget,
    string ActionType,
    int WindowSeconds,
    int MaxMatches,
    int BanDurationSeconds,
    string Reason);

/// <summary>Per-IP threshold counter progress on one tested line.</summary>
public sealed record RuleTestThresholdProgress(
    string Ip,
    int Count,
    int MaxMatches,
    bool Triggered);

/// <summary>Simulated ban triggered during a dry run (never sent to server).</summary>
public sealed record RuleTestSimulatedBan(
    string Ip,
    string RuleName,
    string Reason,
    int DurationSeconds,
    int TriggerLineNumber,
    bool WouldTriggerInLive);

/// <summary>Match detail for one rule against one tested log line.</summary>
public sealed record RuleTestLineMatch(
    string RuleName,
    bool RuleEnabled,
    string[] MatchedIps,
    int[] MatchedExpressions,
    string[] RejectedCaptures,
    RuleTestThresholdProgress[] ThresholdProgress,
    bool BanTriggered,
    string? Warning);

/// <summary>Per-line outcome from a dry-run rule test.</summary>
public sealed record RuleTestLineResult(
    int LineNumber,
    string Text,
    bool Matched,
    RuleTestLineMatch[] Matches);

/// <summary>Complete dry-run test report.</summary>
public sealed record RuleTestResult(
    bool Valid,
    string[] Errors,
    string[] Warnings,
    EvaluatedRuleInfo[] RulesEvaluated,
    int TotalLines,
    int MatchedLineCount,
    string[] UniqueMatchedIps,
    RuleTestSimulatedBan[] TriggeredBans,
    RuleTestLineResult[] LineResults,
    bool Truncated);

/// <summary>
/// Evaluates sample log lines against loaded rules or custom YAML in complete isolation.
/// Never modifies live threshold counters, ban history, or server state.
/// </summary>
public sealed class RuleTestService(ClientStateRegistry stateRegistry)
{
    /// <summary>Maximum number of sample lines accepted in one dry-run test.</summary>
    public const int MaxSampleLines = 200;

    /// <summary>Maximum custom YAML payload size in characters.</summary>
    public const int MaxYamlLength = 65536;

    /// <summary>Maximum number of rules allowed in one custom YAML test.</summary>
    public const int MaxYamlRules = 20;

    /// <summary>Maximum line length echoed back in test results.</summary>
    public const int MaxDisplayedLineLength = 2048;

    private static readonly TimeSpan DefaultEvaluationBudget = TimeSpan.FromSeconds(2);

    /// <summary>Validates input constraints and executes an isolated dry-run evaluation.</summary>
    /// <param name="input">Test mode, target rule or YAML, and sample log lines.</param>
    /// <param name="evaluationBudget">Optional wall-clock cap for regex/JSON evaluation.</param>
    /// <param name="validationError">Non-null when the request shape itself is invalid (HTTP 400).</param>
    public RuleTestResult? Execute(RuleTestInput input, out string? validationError, TimeSpan? evaluationBudget = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        validationError = null;

        if (input.Mode is not ("loaded" or "yaml"))
        {
            validationError = "Mode must be 'loaded' or 'yaml'.";
            return null;
        }

        if (input.Lines is null || input.Lines.Length == 0 || input.Lines.Length > MaxSampleLines)
        {
            validationError = $"Provide between 1 and {MaxSampleLines} sample log lines.";
            return null;
        }

        for (var i = 0; i < input.Lines.Length; i++)
        {
            if (input.Lines[i] is null)
            {
                validationError = "Sample log lines cannot contain null entries.";
                return null;
            }

            if (input.Lines[i].Length > RuleMatchEngine.MaxLogLineLength)
            {
                validationError = $"Line {i + 1} exceeds the {RuleMatchEngine.MaxLogLineLength}-character log line limit.";
                return null;
            }
        }

        var errors = new List<string>();
        var warnings = new List<string>();
        List<CompiledRule> rules;

        if (input.Mode == "yaml")
        {
            if (string.IsNullOrWhiteSpace(input.Yaml) || input.Yaml.Length > MaxYamlLength)
            {
                validationError = $"Provide YAML rule text between 1 and {MaxYamlLength} characters.";
                return null;
            }

            rules = CompileCustomYaml(input.Yaml, errors);
        }
        else
        {
            rules = ResolveLoadedRules(input.RuleName, input.IncludeDisabled, errors);
        }

        if (errors.Count > 0)
        {
            return new RuleTestResult(
                Valid: false,
                Errors: errors.ToArray(),
                Warnings: warnings.ToArray(),
                RulesEvaluated: [],
                TotalLines: input.Lines.Length,
                MatchedLineCount: 0,
                UniqueMatchedIps: [],
                TriggeredBans: [],
                LineResults: [],
                Truncated: false);
        }

        foreach (var rule in rules)
        {
            if (!rule.Enabled)
            {
                warnings.Add($"Rule '{rule.Name}' is disabled; simulated in dry run only (will not ban in live monitoring).");
            }
        }

        return EvaluateIsolated(rules, input.Lines, warnings, evaluationBudget ?? DefaultEvaluationBudget);
    }

    private List<CompiledRule> ResolveLoadedRules(string? ruleName, bool includeDisabled, List<string> errors)
    {
        var loaded = stateRegistry.GetRules();
        if (!string.IsNullOrWhiteSpace(ruleName))
        {
            var found = stateRegistry.FindRule(ruleName.Trim());
            if (found is null)
            {
                errors.Add($"Loaded rule '{ruleName.Trim()}' was not found.");
                return [];
            }

            return [found];
        }

        var selected = includeDisabled
            ? loaded.ToList()
            : loaded.Where(rule => rule.Enabled).ToList();
        if (selected.Count == 0)
        {
            errors.Add("No loaded rules matched the selection.");
        }

        return selected;
    }

    private static List<CompiledRule> CompileCustomYaml(string yaml, List<string> errors)
    {
        Configuration.RulesConfiguration? parsed;
        try
        {
            parsed = RulesYamlParser.Parse(yaml);
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or OverflowException or YamlDotNet.Core.YamlException)
        {
            errors.Add($"YAML error: {ex.Message}");
            return [];
        }

        if (parsed?.Rules is not { Count: > 0 })
        {
            errors.Add("YAML must define at least one rule under 'rules:'.");
            return [];
        }

        if (parsed.Rules.Count > MaxYamlRules)
        {
            errors.Add($"Custom YAML test supports at most {MaxYamlRules} rules at once.");
            return [];
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var compiled = new List<CompiledRule>(parsed.Rules.Count);
        for (var i = 0; i < parsed.Rules.Count; i++)
        {
            var rule = parsed.Rules[i];
            if (rule is null)
            {
                errors.Add($"Rule #{i + 1}: rule definition cannot be null.");
                continue;
            }

            try
            {
                var compiledRule = CompiledRule.Compile(rule);
                if (!names.Add(compiledRule.Name))
                {
                    errors.Add($"Rule '{compiledRule.Name}': duplicate rule name.");
                    continue;
                }

                compiled.Add(compiledRule);
            }
            catch (InvalidDataException ex)
            {
                var label = string.IsNullOrWhiteSpace(rule.Name) ? $"#{i + 1}" : $"'{rule.Name}'";
                errors.Add($"Rule {label}: {ex.Message}");
            }
        }

        return compiled;
    }

    private static RuleTestResult EvaluateIsolated(
        List<CompiledRule> rules,
        string[] lines,
        List<string> warnings,
        TimeSpan budget)
    {
        // Isolated per-rule counters so live CompiledRule.Threshold state is never touched.
        var thresholdCounts = rules.Select(_ => new Dictionary<string, int>(StringComparer.Ordinal)).ToArray();
        var uniqueIps = new HashSet<string>(StringComparer.Ordinal);
        var triggeredBans = new List<RuleTestSimulatedBan>();
        var lineResults = new List<RuleTestLineResult>(lines.Length);
        var matchedLineCount = 0;
        var truncated = false;
        var stopwatch = Stopwatch.StartNew();

        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            if (stopwatch.Elapsed >= budget)
            {
                truncated = true;
                warnings.Add($"Test stopped after {lineIndex} of {lines.Length} lines because the evaluation time budget was exceeded.");
                break;
            }

            var line = lines[lineIndex];
            var lineNumber = lineIndex + 1;
            var matchesForLine = new List<RuleTestLineMatch>();
            var lineMatched = false;

            for (var ruleIndex = 0; ruleIndex < rules.Count; ruleIndex++)
            {
                if (stopwatch.Elapsed >= budget)
                {
                    truncated = true;
                    warnings.Add($"Evaluation time budget exceeded on line {lineNumber}.");
                    break;
                }

                var rule = rules[ruleIndex];
                var outcome = EvaluateSingleRuleOnLine(line, rule, thresholdCounts[ruleIndex], lineNumber, triggeredBans);
                if (outcome is not null)
                {
                    if (outcome.MatchedIps.Length > 0)
                    {
                        lineMatched = true;
                        foreach (var ip in outcome.MatchedIps)
                        {
                            uniqueIps.Add(ip);
                        }
                    }

                    matchesForLine.Add(outcome);
                }
            }

            if (lineMatched)
            {
                matchedLineCount++;
            }

            var displayText = line.Length <= MaxDisplayedLineLength
                ? line
                : string.Concat(line.AsSpan(0, MaxDisplayedLineLength - 1), "…");
            lineResults.Add(new RuleTestLineResult(lineNumber, displayText, lineMatched, matchesForLine.ToArray()));
            if (truncated)
            {
                break;
            }
        }

        var ruleInfos = rules.Select(rule => new EvaluatedRuleInfo(
            rule.Name,
            rule.Enabled,
            rule.Definition.LogSource.Type,
            rule.SourceKind == LogSourceKind.File
                ? rule.Definition.LogSource.Path ?? string.Empty
                : rule.Definition.LogSource.Service ?? string.Empty,
            rule.Definition.Action.Type,
            rule.Definition.Action.WindowSeconds,
            rule.Definition.Action.MaxMatches,
            rule.Definition.Action.BanDurationSeconds,
            rule.Definition.Action.Reason)).ToArray();

        return new RuleTestResult(
            Valid: true,
            Errors: [],
            Warnings: warnings.ToArray(),
            RulesEvaluated: ruleInfos,
            TotalLines: lines.Length,
            MatchedLineCount: matchedLineCount,
            UniqueMatchedIps: uniqueIps.OrderBy(ip => ip, StringComparer.Ordinal).ToArray(),
            TriggeredBans: triggeredBans.ToArray(),
            LineResults: lineResults.ToArray(),
            Truncated: truncated);
    }

    private static RuleTestLineMatch? EvaluateSingleRuleOnLine(
        string line,
        CompiledRule rule,
        Dictionary<string, int> counts,
        int lineNumber,
        List<RuleTestSimulatedBan> triggeredBans)
    {
        var matchedIps = new HashSet<string>(StringComparer.Ordinal);
        var matchedExpressions = new List<int>();
        var rejectedCaptures = new HashSet<string>(StringComparer.Ordinal);
        string? warning = null;
        JsonDocument? document = null;
        var jsonAttempted = false;

        try
        {
            for (var exprIndex = 0; exprIndex < rule.Expressions.Count; exprIndex++)
            {
                var expression = rule.Expressions[exprIndex];
                try
                {
                    if (expression.Kind == MatchKind.Regex)
                    {
                        var exprMatched = false;
                        foreach (Match match in expression.Regex!.Matches(line))
                        {
                            var raw = match.Groups["ip"].Value;
                            if (IpAddressUtilities.Normalize(raw) is { } canonical)
                            {
                                matchedIps.Add(canonical);
                                exprMatched = true;
                            }
                            else if (!string.IsNullOrEmpty(raw))
                            {
                                rejectedCaptures.Add(raw);
                            }
                        }

                        if (exprMatched)
                        {
                            matchedExpressions.Add(exprIndex + 1);
                        }

                        continue;
                    }

                    if (!jsonAttempted)
                    {
                        jsonAttempted = true;
                        document = JsonDocument.Parse(line);
                    }

                    if (document is null || RuleMatchEngine.NavigateJson(document.RootElement, expression.JsonPath!) is not { } value)
                    {
                        continue;
                    }

                    if (expression.JsonValue is not null)
                    {
                        if (!string.Equals(RuleMatchEngine.ReadJsonScalar(value), expression.JsonValue, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (RuleMatchEngine.NavigateJson(document.RootElement, expression.IpJsonPath!) is not { } ipValue)
                        {
                            continue;
                        }

                        value = ipValue;
                    }

                    var scalar = RuleMatchEngine.ReadJsonScalar(value);
                    if (IpAddressUtilities.Normalize(scalar) is { } jsonIp)
                    {
                        matchedIps.Add(jsonIp);
                        matchedExpressions.Add(exprIndex + 1);
                    }
                    else if (!string.IsNullOrEmpty(scalar))
                    {
                        rejectedCaptures.Add(scalar);
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    warning = $"Expression #{exprIndex + 1} timed out after {CompiledRule.RegexTimeout.TotalMilliseconds:0} ms.";
                }
                catch (JsonException)
                {
                    // Non-JSON line is a normal non-match for JSON expressions.
                }
            }
        }
        finally
        {
            document?.Dispose();
        }

        if (matchedIps.Count == 0 && rejectedCaptures.Count == 0 && warning is null)
        {
            return null;
        }

        var progress = new List<RuleTestThresholdProgress>();
        var banTriggered = false;
        var action = rule.Definition.Action;

        foreach (var ip in matchedIps.OrderBy(value => value, StringComparer.Ordinal))
        {
            if (rule.ActionKind == BanActionKind.Immediate)
            {
                banTriggered = true;
                triggeredBans.Add(new RuleTestSimulatedBan(
                    ip,
                    rule.Name,
                    action.Reason,
                    action.BanDurationSeconds,
                    lineNumber,
                    rule.Enabled));
            }
            else
            {
                var nextCount = counts.TryGetValue(ip, out var current) ? current + 1 : 1;
                var triggered = nextCount >= action.MaxMatches;
                progress.Add(new RuleTestThresholdProgress(ip, nextCount, action.MaxMatches, triggered));
                if (triggered)
                {
                    counts.Remove(ip);
                    banTriggered = true;
                    triggeredBans.Add(new RuleTestSimulatedBan(
                        ip,
                        rule.Name,
                        action.Reason,
                        action.BanDurationSeconds,
                        lineNumber,
                        rule.Enabled));
                }
                else
                {
                    counts[ip] = nextCount;
                }
            }
        }

        return new RuleTestLineMatch(
            rule.Name,
            rule.Enabled,
            matchedIps.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            matchedExpressions.ToArray(),
            rejectedCaptures.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            progress.ToArray(),
            banTriggered,
            warning);
    }
}
