using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Nova.Tools.Native;

public sealed record AppResolutionResult(
    bool Found,
    string Target,
    string Source,
    bool LaunchViaExplorerAppsFolder = false,
    IReadOnlyList<string>? Suggestions = null);

public static class AppResolver
{
    private static readonly Dictionary<string, string> BuiltInAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["notepad"] = "notepad.exe",
        ["calculator"] = "calc.exe",
        ["calc"] = "calc.exe",
        ["explorer"] = "explorer.exe",
        ["file explorer"] = "explorer.exe",
        ["files"] = "explorer.exe",
        ["terminal"] = "wt.exe",
        ["windows terminal"] = "wt.exe",
        ["cmd"] = "cmd.exe",
        ["command prompt"] = "cmd.exe",
        ["powershell"] = "powershell.exe",
        ["edge"] = "msedge.exe",
        ["microsoft edge"] = "msedge.exe",
        ["chrome"] = "chrome.exe",
        ["google chrome"] = "chrome.exe",
        ["firefox"] = "firefox.exe",
        ["brave"] = "brave.exe",
        ["vscode"] = "code",
        ["vs code"] = "code",
        ["code"] = "code",
        ["visual studio code"] = "code",
        ["settings"] = "ms-settings:",
        ["windows settings"] = "ms-settings:",
        ["paint"] = "mspaint.exe",
        ["mspaint"] = "mspaint.exe",
        ["snipping tool"] = "snippingtool.exe",
        ["task manager"] = "taskmgr.exe",
        ["taskmgr"] = "taskmgr.exe",
        ["control panel"] = "control.exe",
        ["discord"] = "Discord",
        ["whatsapp"] = "WhatsApp",
        ["whatsapp desktop"] = "WhatsApp",
        ["spotify"] = "Spotify",
        ["slack"] = "Slack",
        ["teams"] = "Microsoft Teams",
        ["microsoft teams"] = "Microsoft Teams",
        ["steam"] = "Steam",
        ["obs"] = "OBS Studio",
        ["obs studio"] = "OBS Studio",
        ["word"] = "winword.exe",
        ["excel"] = "excel.exe",
        ["powerpoint"] = "powerpnt.exe",
        ["outlook"] = "olk.exe"
    };

    private static readonly object CacheLock = new();
    private static Dictionary<string, AppResolutionResult>? _cachedIndex;
    private static DateTime _cacheBuiltAtUtc;


    public static AppResolutionResult ResolveMessagingTarget(string platform)
    {
        var normalized = platform.Trim().ToLowerInvariant();
        var (appName, uriScheme, webUrl) = normalized switch
        {
            "whatsapp" or "wa" => ("WhatsApp", "whatsapp:", "https://web.whatsapp.com"),
            "discord" => ("Discord", "discord:", "https://discord.com/app"),
            _ => (platform.Trim(), string.Empty, string.Empty)
        };

        var desktop = Resolve(appName);
        if (desktop.Found)
            return desktop;

        if (!string.IsNullOrEmpty(webUrl))
            return new AppResolutionResult(true, webUrl, "web_fallback");

        if (!string.IsNullOrEmpty(uriScheme))
            return new AppResolutionResult(true, uriScheme, "uri_fallback");

        return desktop;
    }

    public static bool TryGetBuiltInAlias(string query, out string mapped)
    {
        return BuiltInAliases.TryGetValue(query.Trim(), out mapped!);
    }

    public static AppResolutionResult Resolve(string appName)
    {
        var query = appName.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(query))
            return new AppResolutionResult(false, string.Empty, "empty");

        // Direct path or URI scheme (e.g. ms-settings:, C:\...\app.exe)
        if (File.Exists(query) || Directory.Exists(query) || query.Contains("://", StringComparison.Ordinal) || query.EndsWith(':'))
            return new AppResolutionResult(true, query, "direct");

        var searchTerm = BuiltInAliases.TryGetValue(query, out var alias) ? alias : query;
        if (searchTerm.EndsWith(':'))
            return new AppResolutionResult(true, searchTerm, "alias_uri");

        if (!OperatingSystem.IsWindows())
        {
            if (BuiltInAliases.TryGetValue(query, out var nonWinAlias))
                return new AppResolutionResult(true, nonWinAlias, "alias");
            return new AppResolutionResult(false, query, "non_windows", Suggestions: FindSuggestions(query, BuiltInAliases.Keys));
        }

        var index = GetOrBuildWindowsIndex();

        // 1. Exact match on raw query or mapped alias
        if (index.TryGetValue(query, out var exactRaw))
            return exactRaw;
        if (index.TryGetValue(searchTerm, out var exactAlias))
            return exactAlias;

        var stem = Path.GetFileNameWithoutExtension(searchTerm);
        if (!string.IsNullOrWhiteSpace(stem) && index.TryGetValue(stem, out var exactStem))
            return exactStem;

        // 2. Prefix or substring match on cached Start Menu / Registry / UWP index
        var prefixMatch = index.FirstOrDefault(kv => kv.Key.StartsWith(query, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(prefixMatch.Key))
            return prefixMatch.Value;

        var containsMatch = index.FirstOrDefault(kv => kv.Key.Contains(query, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(containsMatch.Key))
            return containsMatch.Value;

        // 3. PATH executable fallback
        var pathHit = FindInPath(searchTerm);
        if (!string.IsNullOrEmpty(pathHit))
            return new AppResolutionResult(true, pathHit, "path");

        // 4. Built-in executable alias fallback (e.g. notepad.exe, calc.exe, msedge.exe)
        if (searchTerm.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return new AppResolutionResult(true, searchTerm, "alias_exe");

        var suggestions = FindSuggestions(query, index.Keys.Concat(BuiltInAliases.Keys));
        return new AppResolutionResult(false, query, "not_found", Suggestions: suggestions);
    }

    public static IReadOnlyList<string> FindSuggestions(string query, IEnumerable<string> candidates, int maxCount = 4)
    {
        var q = query.Trim();
        if (string.IsNullOrEmpty(q))
            return [];

        return candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(c => (Name: c, Score: ScoreMatch(q, c)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Name.Length)
            .Take(maxCount)
            .Select(x => x.Name)
            .ToList();
    }

    private static int ScoreMatch(string query, string candidate)
    {
        if (candidate.Equals(query, StringComparison.OrdinalIgnoreCase))
            return 100;
        if (candidate.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            return 80;
        if (candidate.Contains(query, StringComparison.OrdinalIgnoreCase))
            return 60;
        if (query.Contains(candidate, StringComparison.OrdinalIgnoreCase))
            return 40;

        var qTokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = qTokens.Count(t => candidate.Contains(t, StringComparison.OrdinalIgnoreCase));
        return hits * 20;
    }

    [SupportedOSPlatform("windows")]
    private static Dictionary<string, AppResolutionResult> GetOrBuildWindowsIndex()
    {
        lock (CacheLock)
        {
            if (_cachedIndex is not null && (DateTime.UtcNow - _cacheBuiltAtUtc).TotalMinutes < 5)
                return _cachedIndex;

            var map = new Dictionary<string, AppResolutionResult>(StringComparer.OrdinalIgnoreCase);

            IndexRegistryAppPaths(Registry.CurrentUser, map);
            IndexRegistryAppPaths(Registry.LocalMachine, map);
            IndexStartMenuShortcuts(map);
            IndexStartApps(map);

            _cachedIndex = map;
            _cacheBuiltAtUtc = DateTime.UtcNow;
            return _cachedIndex;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void IndexRegistryAppPaths(RegistryKey root, Dictionary<string, AppResolutionResult> map)
    {
        try
        {
            using var appPaths = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
            if (appPaths is null)
                return;

            foreach (var subName in appPaths.GetSubKeyNames())
            {
                try
                {
                    using var sub = appPaths.OpenSubKey(subName);
                    var rawVal = sub?.GetValue(null)?.ToString()?.Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(rawVal))
                        continue;

                    var expanded = Environment.ExpandEnvironmentVariables(rawVal);
                    if (!File.Exists(expanded))
                        continue;

                    var keyNoExt = Path.GetFileNameWithoutExtension(subName);
                    map.TryAdd(subName, new AppResolutionResult(true, expanded, "registry"));
                    if (!string.IsNullOrWhiteSpace(keyNoExt))
                        map.TryAdd(keyNoExt, new AppResolutionResult(true, expanded, "registry"));
                }
                catch
                {
                    // Skip unreadable registry entries
                }
            }
        }
        catch
        {
            // Ignore registry permission errors
        }
    }

    private static void IndexStartMenuShortcuts(Dictionary<string, AppResolutionResult> map)
    {
        string[] dirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
        ];

        foreach (var dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                continue;

            try
            {
                foreach (var lnk in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileNameWithoutExtension(lnk);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    if (name.Contains("uninstall", StringComparison.OrdinalIgnoreCase))
                        continue;

                    map.TryAdd(name, new AppResolutionResult(true, lnk, "start_menu"));
                }
            }
            catch
            {
                // Skip inaccessible folders
            }
        }
    }

    private static void IndexStartApps(Dictionary<string, AppResolutionResult> map)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -Command \"Get-StartApps | ForEach-Object { \\\"$($_.Name)`t$($_.AppID)\\\" }\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (proc is null)
                return;

            if (!proc.WaitForExit(2500))
            {
                try { proc.Kill(); } catch { }
                return;
            }

            var output = proc.StandardOutput.ReadToEnd();
            foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('\t', 2);
                if (parts.Length != 2)
                    continue;

                var name = parts[0].Trim();
                var appId = parts[1].Trim();
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(appId))
                    map.TryAdd(name, new AppResolutionResult(true, appId, "apps_folder", LaunchViaExplorerAppsFolder: true));
            }
        }
        catch
        {
            // Ignore if PowerShell Get-StartApps is unavailable
        }
    }

    private static string? FindInPath(string executable)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVar))
            return null;

        string[] candidates = executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? [executable]
            : [executable, executable + ".exe", executable + ".cmd"];

        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var file in candidates)
            {
                var full = Path.Combine(dir.Trim(), file);
                if (File.Exists(full))
                    return full;
            }
        }

        return null;
    }
}
