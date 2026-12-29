using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nova.Core.Planning;

public sealed record FastRouteMatch(string ToolName, JsonObject Arguments);

public sealed record ClarificationPrecheck(string Kind, string Question, IReadOnlyList<string> Options);

public static partial class FastRouter
{
    private static readonly Dictionary<string, string> Greetings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hi"] = "Hey! How can I help?",
        ["hello"] = "Hello! What would you like to do?",
        ["hey"] = "Hey! Ready when you are.",
        ["thanks"] = "You're welcome!",
        ["thank you"] = "You're welcome!",
        ["ok"] = "Got it.",
        ["okay"] = "Got it."
    };

    private static readonly HashSet<string> FolderAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "downloads", "desktop", "documents", "pictures"
    };

    private static readonly string[] MultiStepMarkers = [" and ", " then ", ",", ";", " after "];

    [GeneratedRegex(@"^(?:system\s+summary|system\s+status|pc\s+status|stats|disk\s+space|free\s+space|check\s+(?:cpu|ram|memory|disk))$", RegexOptions.IgnoreCase)]
    private static partial Regex SummaryRegex();

    [GeneratedRegex(@"^(?:my\s+ip|ip\s+address|check\s+ip|ipconfig|network\s+info)$", RegexOptions.IgnoreCase)]
    private static partial Regex IpRegex();

    [GeneratedRegex(@"^(?:check\s+)?port\s+(\d{1,5})$", RegexOptions.IgnoreCase)]
    private static partial Regex PortRegex();

    [GeneratedRegex(@"^(?:list|show)\s+(?:recent\s+)?(?:files\s+in\s+)?(downloads|desktop|documents|pictures)$", RegexOptions.IgnoreCase)]
    private static partial Regex ListFolderRegex();

    [GeneratedRegex(@"^(?:close|quit)\s+([a-z0-9 ._-]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex CloseAppMacroRegex();

    [GeneratedRegex(@"^(?:kill)\s+([a-z0-9._-]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex KillProcessRegex();

    [GeneratedRegex(@"^(?:screenshot|take\s+(?:a\s+)?screenshot)\s+(?:of\s+)?(?:my\s+)?(.+?)(?:\s+folder)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ScreenshotTargetRegex();

    [GeneratedRegex(@"^open\s+(?:my\s+)?(.+?)(?:\s+folder)?\s+and\s+(?:take\s+(?:a\s+)?)?screenshot(?:\s+of\s+it)?$", RegexOptions.IgnoreCase)]
    private static partial Regex OpenAndScreenshotRegex();

    [GeneratedRegex(@"^(?:screenshot|take\s+screenshot|take\s+a\s+screenshot)$", RegexOptions.IgnoreCase)]
    private static partial Regex ScreenshotRegex();

    [GeneratedRegex(@"^(?:open|launch|start)\s+([a-z0-9 ._-]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex OpenAppRegex();

    [GeneratedRegex(@"^(?:switch\s+to|focus)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex SwitchWindowRegex();

    [GeneratedRegex(@"^(?:search|google|research|look\s+up)\s+(?:for\s+|about\s+)?(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex SearchRegex();

    public static string? MatchFastReply(string input)
    {
        var cleaned = input.Trim().TrimEnd('!', '.', ',', '?');
        return Greetings.TryGetValue(cleaned, out var reply) ? reply : null;
    }

    public static ClarificationPrecheck? MatchPrecheckClarification(string input)
    {
        var trimmed = input.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;

        if (Regex.IsMatch(trimmed, @"^(?:open|launch)\s*$", RegexOptions.IgnoreCase))
        {
            return new ClarificationPrecheck(
                "missing_app",
                "Which app or folder would you like me to open?",
                ["Notepad", "Downloads", "Browser", "Cancel"]);
        }

        return null;
    }

    public static IReadOnlyList<FastRouteMatch>? MatchFastMacro(string input)
    {
        var raw = input.Trim();
        if (string.IsNullOrEmpty(raw))
            return null;

        var mOpenShot = OpenAndScreenshotRegex().Match(raw);
        if (mOpenShot.Success)
        {
            var target = mOpenShot.Groups[1].Value.Trim();
            if (FolderAliases.Contains(target))
            {
                return
                [
                    new FastRouteMatch("open_path", new JsonObject { ["path"] = target.ToLowerInvariant() }),
                    new FastRouteMatch("take_screenshot", new JsonObject { ["window_title"] = target })
                ];
            }

            return
            [
                new FastRouteMatch("open_app", new JsonObject { ["app_name"] = target }),
                new FastRouteMatch("take_screenshot", new JsonObject { ["window_title"] = target })
            ];
        }

        var mShotTarget = ScreenshotTargetRegex().Match(raw);
        if (mShotTarget.Success)
        {
            var target = mShotTarget.Groups[1].Value.Trim();
            if (FolderAliases.Contains(target))
            {
                return
                [
                    new FastRouteMatch("open_path", new JsonObject { ["path"] = target.ToLowerInvariant() }),
                    new FastRouteMatch("take_screenshot", new JsonObject { ["window_title"] = target })
                ];
            }

            if (Regex.IsMatch(target, @"^monitor\s*(\d+)$", RegexOptions.IgnoreCase))
            {
                var monNum = int.Parse(Regex.Match(target, @"\d+").Value);
                return [new FastRouteMatch("take_screenshot", new JsonObject { ["monitor_index"] = monNum })];
            }

            return [new FastRouteMatch("take_screenshot", new JsonObject { ["window_title"] = target })];
        }

        return null;
    }

    public static FastRouteMatch? MatchFastCommand(string input)
    {
        var raw = input.Trim();
        if (string.IsNullOrEmpty(raw))
            return null;

        var lower = raw.ToLowerInvariant();
        if (MultiStepMarkers.Any(m => lower.Contains(m, StringComparison.Ordinal)))
            return null;

        if (lower is "pause")
            return new FastRouteMatch("media_play_pause", new JsonObject());

        if (lower is "next" or "skip")
            return new FastRouteMatch("media_next_track", new JsonObject());

        if (lower is "prev" or "previous")
            return new FastRouteMatch("media_prev_track", new JsonObject());

        if (lower is "yt" or "youtube")
            return new FastRouteMatch("open_url", new JsonObject { ["url"] = "https://www.youtube.com" });

        if (SummaryRegex().IsMatch(raw))
            return new FastRouteMatch("get_system_summary", new JsonObject());

        if (IpRegex().IsMatch(raw))
            return new FastRouteMatch("run_powershell", new JsonObject { ["command"] = "ipconfig" });

        var mPort = PortRegex().Match(raw);
        if (mPort.Success)
        {
            var port = mPort.Groups[1].Value;
            return new FastRouteMatch("run_powershell", new JsonObject
            {
                ["command"] = $"Get-NetTCPConnection -LocalPort {port} -ErrorAction SilentlyContinue | Select-Object LocalAddress,LocalPort,State,OwningProcess"
            });
        }

        var mClose = CloseAppMacroRegex().Match(raw);
        if (mClose.Success)
        {
            var target = mClose.Groups[1].Value.Trim();
            return new FastRouteMatch("close_app", new JsonObject { ["app_name"] = target });
        }

        var mKill = KillProcessRegex().Match(raw);
        if (mKill.Success)
        {
            var proc = mKill.Groups[1].Value.Trim();
            return new FastRouteMatch("run_powershell", new JsonObject { ["command"] = $"Stop-Process -Name '{proc}' -Force" });
        }

        var mList = ListFolderRegex().Match(raw);
        if (mList.Success)
            return new FastRouteMatch("list_files", new JsonObject { ["path"] = mList.Groups[1].Value.ToLowerInvariant() });

        if (ScreenshotRegex().IsMatch(raw))
            return new FastRouteMatch("take_screenshot", new JsonObject());

        if (Regex.IsMatch(raw, @"^(?:open\s+)?(?:a\s+)?new\s+(?:virtual\s+)?desktop(?:\s+workspace)?$", RegexOptions.IgnoreCase))
            return new FastRouteMatch("press_hotkey", new JsonObject { ["hotkey"] = "win+ctrl+d" });

        var mOpen = OpenAppRegex().Match(raw);
        if (mOpen.Success)
        {
            var target = mOpen.Groups[1].Value.Trim();
            if (target.Contains("desktop", StringComparison.OrdinalIgnoreCase) || target.Contains("workspace", StringComparison.OrdinalIgnoreCase))
                return null;
            if (FolderAliases.Contains(target))
                return new FastRouteMatch("open_path", new JsonObject { ["path"] = target.ToLowerInvariant() });
            if (target.Contains('.'))
                return new FastRouteMatch("open_url", new JsonObject { ["url"] = target });
            return new FastRouteMatch("open_app", new JsonObject { ["app_name"] = target });
        }

        var mSwitch = SwitchWindowRegex().Match(raw);
        if (mSwitch.Success)
            return new FastRouteMatch("switch_window", new JsonObject { ["title_query"] = mSwitch.Groups[1].Value.Trim() });

        string[] nonSearchQualifiers =
        [
            "desktop", "workspace", "win+tab", "new tab", "monitor",
            "summarize", "fetch", "retrieve", "file", "folder", "window"
        ];
        if (!nonSearchQualifiers.Any(q => lower.Contains(q, StringComparison.Ordinal)))
        {
            var mSearch = SearchRegex().Match(raw);
            if (mSearch.Success)
                return new FastRouteMatch("web_search", new JsonObject { ["query"] = mSearch.Groups[1].Value.Trim() });
        }

        return null;
    }
}
