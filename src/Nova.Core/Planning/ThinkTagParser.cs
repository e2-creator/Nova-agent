using System.Text.RegularExpressions;
using Nova.Core.Models;

namespace Nova.Core.Planning;

public static partial class ThinkTagParser
{
    [GeneratedRegex(@"<think>(.*?)</think>", RegexOptions.Singleline)]
    private static partial Regex ClosedThinkRegex();

    [GeneratedRegex(@"<think>(.*)$", RegexOptions.Singleline)]
    private static partial Regex UnclosedThinkRegex();

    public static (IReadOnlyList<string> ThinkingParts, string CleanedContent) SplitThinkTags(string? rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
            return ([], string.Empty);

        var parts = new List<string>();
        foreach (Match m in ClosedThinkRegex().Matches(rawContent))
        {
            var body = m.Groups[1].Value.Trim();
            if (!string.IsNullOrEmpty(body))
                parts.Add(body);
        }

        var cleaned = ClosedThinkRegex().Replace(rawContent, string.Empty);
        var unclosed = UnclosedThinkRegex().Match(cleaned);
        if (unclosed.Success)
        {
            var tail = unclosed.Groups[1].Value.Trim();
            if (!string.IsNullOrEmpty(tail))
                parts.Add(tail);
            cleaned = cleaned[..unclosed.Index];
        }

        return (parts, cleaned.Trim());
    }

    public static string SynthesizePlanThinking(string userText, IReadOnlyList<PlannedAction> actions, int stepNumber = 1)
    {
        if (actions.Count == 0)
            return string.Empty;

        var lines = new List<string>
        {
            $"Goal: {userText.Trim()}",
            $"Plan (Step {stepNumber}):"
        };

        for (var i = 0; i < actions.Count; i++)
        {
            var act = actions[i];
            var args = string.Join(", ", act.Arguments.Select(kv => $"{kv.Key}={kv.Value?.ToJsonString()}"));
            lines.Add($"{i + 1}. {act.ToolName}({args})");
        }

        return string.Join(Environment.NewLine, lines);
    }
}
