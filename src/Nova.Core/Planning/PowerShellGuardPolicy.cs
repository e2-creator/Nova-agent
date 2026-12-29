using System.Text.RegularExpressions;

namespace Nova.Core.Planning;

public static partial class PowerShellGuardPolicy
{
    private static readonly string[] DestructiveTokens =
    [
        "remove-item", "ri ", "rm ", "del ", "erase ", "rmdir ", "rd ",
        "stop-process", "kill ", "taskkill",
        "stop-service", "restart-service", "set-service",
        "restart-computer", "stop-computer", "shutdown",
        "set-item", "set-itemproperty", "new-item", "new-itemproperty", "remove-itemproperty",
        "set-content", "add-content", "clear-content", "out-file",
        "move-item", "rename-item", "copy-item",
        "format-", "clear-disk", "clear-recyclebin",
        "set-executionpolicy", "invoke-expression", "iex ",
        "start-process", "reg ", "regedit", "sc.exe", "net user", "net localgroup"
    ];

    private static readonly string[] SafeReadOnlyPrefixes =
    [
        "get-", "dir", "ls", "gci", "select-string", "test-path", "resolve-path",
        "whoami", "hostname", "ipconfig", "netstat", "tasklist", "systeminfo",
        "pwd", "get-location", "measure-object", "where-object", "sort-object",
        "select-object", "format-table", "out-string", "ping ", "tracert ", "nslookup "
    ];

    [GeneratedRegex(@"(^|[|;&])\s*([a-z0-9_.-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CommandHeadRegex();

    public static bool IsDestructiveOrHighRisk(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return true;

        var normalized = command.Trim();
        var lower = normalized.ToLowerInvariant();

        // Any file redirection (> or >>) can mutate files
        if (lower.Contains('>', StringComparison.Ordinal))
            return true;

        // Explicit destructive or state-changing commands always require Guard
        if (DestructiveTokens.Any(tok => lower.Contains(tok, StringComparison.Ordinal)))
            return true;

        // Every piped/chained segment must start with a known safe read-only command
        var matches = CommandHeadRegex().Matches(lower);
        if (matches.Count == 0)
            return true;

        foreach (Match m in matches)
        {
            var head = m.Groups[2].Value;
            var isSafeHead = SafeReadOnlyPrefixes.Any(prefix =>
                head.StartsWith(prefix.TrimEnd(), StringComparison.OrdinalIgnoreCase));
            if (!isSafeHead)
                return true;
        }

        return false;
    }
}
