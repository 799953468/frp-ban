using FrpBan.Client.Configuration;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace FrpBan.Client.Services;

/// <summary>
/// Serializes a <see cref="BanRule"/> into clean YAML accepted by <see cref="RulesYamlParser"/>,
/// so operators can copy a loaded rule into the dry-run YAML tester.
/// </summary>
internal static class RulesYamlSerializer
{
    public static string Serialize(BanRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        var matching = new YamlSequenceNode();
        foreach (var expr in rule.Matching)
        {
            var exprNode = new YamlMappingNode
            {
                { "type", expr.Type },
            };
            if (expr.Pattern is not null)
            {
                var style = expr.Pattern.Contains('\n') ? ScalarStyle.Literal : ScalarStyle.Plain;
                exprNode.Add("pattern", new YamlScalarNode(expr.Pattern) { Style = style });
            }

            if (expr.JsonPath is not null) exprNode.Add("jsonPath", expr.JsonPath);
            if (expr.JsonValue is not null) exprNode.Add("jsonValue", expr.JsonValue);
            if (expr.IpJsonPath is not null) exprNode.Add("ipJsonPath", expr.IpJsonPath);
            matching.Add(exprNode);
        }

        var logSource = new YamlMappingNode
        {
            { "type", rule.LogSource.Type },
        };
        if (rule.LogSource.Path is not null) logSource.Add("path", rule.LogSource.Path);
        if (rule.LogSource.Service is not null) logSource.Add("service", rule.LogSource.Service);

        var action = new YamlMappingNode
        {
            { "type", rule.Action.Type },
        };
        if (string.Equals(rule.Action.Type, "threshold", StringComparison.Ordinal))
        {
            action.Add("windowSeconds", rule.Action.WindowSeconds.ToString());
            action.Add("maxMatches", rule.Action.MaxMatches.ToString());
        }

        action.Add("banDurationSeconds", rule.Action.BanDurationSeconds.ToString());
        action.Add("reason", rule.Action.Reason);

        var ruleNode = new YamlMappingNode
        {
            { "name", rule.Name },
            { "enabled", rule.Enabled ? "true" : "false" },
            { "logSource", logSource },
            { "matching", matching },
            { "action", action },
        };
        if (rule.MaxTrackedIps != 10000)
        {
            ruleNode.Add("maxTrackedIps", rule.MaxTrackedIps.ToString());
        }

        var root = new YamlMappingNode
        {
            { "rules", new YamlSequenceNode(ruleNode) },
        };

        var stream = new YamlStream(new YamlDocument(root));
        using var writer = new StringWriter();
        stream.Save(writer, assignAnchors: false);
        var yaml = writer.ToString();
        // YamlStream.Save appends a trailing "...\n" document end marker; trim it for cleaner editing.
        if (yaml.EndsWith("...\r\n", StringComparison.Ordinal))
        {
            yaml = yaml[..^5];
        }
        else if (yaml.EndsWith("...\n", StringComparison.Ordinal))
        {
            yaml = yaml[..^4];
        }

        return yaml.TrimEnd() + "\n";
    }
}
