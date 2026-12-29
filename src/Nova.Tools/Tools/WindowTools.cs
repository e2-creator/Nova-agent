using System.Net;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Tools.Native;

namespace Nova.Tools.Tools;

public sealed class OpenAppTool : ITool
{
    public string Name => "open_app";
    public string Description => "Launch a Windows application by name, alias, Start Menu shortcut, Store app, or executable path (e.g. discord, spotify, notepad, chrome, vscode).";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["app_name"] = new JsonObject { ["type"] = "string", ["description"] = "Application name, alias, or executable path." }
        },
        ["required"] = new JsonArray("app_name")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var appName = arguments["app_name"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(appName))
            return new ToolResult(false, "Missing app_name.", "No app name");

        var resolved = AppResolver.Resolve(appName);
        if (!resolved.Found)
        {
            var hint = resolved.Suggestions is { Count: > 0 }
                ? $" Closest matches: {string.Join(", ", resolved.Suggestions)}."
                : string.Empty;
            return new ToolResult(false, $"Could not find application '{appName}'.{hint}", $"Not found: {appName}");
        }

        try
        {
            var psi = resolved.LaunchViaExplorerAppsFolder
                ? new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{resolved.Target}") { UseShellExecute = true }
                : new ProcessStartInfo(resolved.Target) { UseShellExecute = true };

            Process.Start(psi);
            await Task.Delay(250, ct).ConfigureAwait(false);

            var existingWindow = Win32Interop.ListVisibleWindowsDetailed()
                .FirstOrDefault(w => w.Title.Contains(appName, StringComparison.OrdinalIgnoreCase));

            if (existingWindow is not null)
            {
                return new ToolResult(
                    true,
                    $"Launched '{appName}' (window '{existingWindow.Title}' active on Monitor {existingWindow.MonitorIndex}).",
                    $"Opened {appName}");
            }

            return new ToolResult(true, $"Launched '{appName}' via {resolved.Source}.", $"Opened {appName}");
        }
        catch (Exception ex)
        {
            var existingWindow = Win32Interop.ListVisibleWindowsDetailed()
                .FirstOrDefault(w => w.Title.Contains(appName, StringComparison.OrdinalIgnoreCase));
            if (existingWindow is not null && existingWindow.Handle != nint.Zero)
            {
                if (existingWindow.IsMinimized)
                    Win32Interop.ShowWindow(existingWindow.Handle, Win32Interop.SW_RESTORE);
                Win32Interop.SetForegroundWindow(existingWindow.Handle);
                return new ToolResult(true, $"Focused already-running '{existingWindow.Title}' on Monitor {existingWindow.MonitorIndex}.", $"Focused {appName}");
            }

            return new ToolResult(false, $"Failed to launch '{appName}': {ex.Message}", $"Launch failed: {appName}");
        }
    }
}

public sealed class CloseAppTool : ITool
{
    public string Name => "close_app";
    public string Description => "Safely close a running application or window by name/title using WM_CLOSE (protects Windows Explorer and shell UI).";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["app_name"] = new JsonObject { ["type"] = "string", ["description"] = "Application or window title to close (e.g. discord, notepad)." },
            ["force"] = new JsonObject { ["type"] = "boolean", ["description"] = "Force kill process only if graceful close fails." }
        },
        ["required"] = new JsonArray("app_name")
    };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var appName = arguments["app_name"]?.ToString()?.Trim() ?? string.Empty;
        var force = arguments["force"]?.GetValue<bool>() ?? false;
        var (success, message) = Win32Interop.CloseAppSafely(appName, force);
        return Task.FromResult(new ToolResult(success, message, success ? $"Closed {appName}" : $"Close failed: {appName}"));
    }
}

public sealed class ListMonitorsTool : ITool
{
    public string Name => "list_monitors";
    public string Description => "List all connected monitors with their index, primary status, and screen bounds (X, Y, Width, Height).";
    public string Group => "system_media";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new() { ["type"] = "object", ["properties"] = new JsonObject() };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var monitors = Win32Interop.ListMonitors();
        if (monitors.Count == 0)
            return Task.FromResult(new ToolResult(true, "No monitors detected (or non-Windows host).", "0 monitors"));

        var lines = monitors.Select(m =>
            $"Monitor {m.Index}{(m.IsPrimary ? " (Primary)" : "")}: {m.Width}x{m.Height} at ({m.X}, {m.Y}) [{m.DeviceName}]");
        return Task.FromResult(new ToolResult(true, string.Join(Environment.NewLine, lines), $"{monitors.Count} monitor(s)"));
    }
}

public sealed class ListWindowsTool : ITool
{
    public string Name => "list_windows";
    public string Description => "List open visible windows with their bounds, minimized/focused state, and which monitor they are on.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new() { ["type"] = "object", ["properties"] = new JsonObject() };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var windows = Win32Interop.ListVisibleWindowsDetailed();
        if (windows.Count == 0)
            return Task.FromResult(new ToolResult(true, "No visible windows found.", "0 windows"));

        var lines = windows.Take(30).Select((w, idx) =>
        {
            var flags = new List<string> { $"Monitor {w.MonitorIndex}" };
            if (w.IsForeground) flags.Add("Focused");
            if (w.IsMinimized) flags.Add("Minimized");
            return $"{idx + 1}. {w.Title} [{string.Join(", ", flags)} | {w.Width}x{w.Height} at ({w.X},{w.Y})]";
        });
        return Task.FromResult(new ToolResult(true, string.Join(Environment.NewLine, lines), $"{windows.Count} window(s)"));
    }
}

public sealed class SwitchWindowTool : ITool
{
    public string Name => "switch_window";
    public string Description => "Bring an open window matching title_query to the foreground across any monitor.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["title_query"] = new JsonObject { ["type"] = "string", ["description"] = "Substring of the window title to focus." }
        },
        ["required"] = new JsonArray("title_query")
    };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var query = arguments["title_query"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(query))
            return Task.FromResult(new ToolResult(false, "Missing title_query.", "Empty query"));

        var match = Win32Interop.ListVisibleWindowsDetailed()
            .FirstOrDefault(w => w.Title.Contains(query, StringComparison.OrdinalIgnoreCase));

        if (match is null || match.Handle == nint.Zero)
            return Task.FromResult(new ToolResult(false, $"No window matching '{query}' was found.", $"Not found: {query}"));

        if (match.IsMinimized)
            Win32Interop.ShowWindow(match.Handle, Win32Interop.SW_RESTORE);
        Win32Interop.SetForegroundWindow(match.Handle);

        return Task.FromResult(new ToolResult(
            true,
            $"Focused window '{match.Title}' on Monitor {match.MonitorIndex}.",
            $"Focused: {match.Title} (Monitor {match.MonitorIndex})"));
    }
}

public sealed class OpenUrlTool : ITool
{
    public string Name => "open_url";
    public string Description => "Open a URL in the default web browser.";
    public string Group => "web";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["url"] = new JsonObject { ["type"] = "string", ["description"] = "Web URL to open." }
        },
        ["required"] = new JsonArray("url")
    };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var url = arguments["url"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(url))
            return Task.FromResult(new ToolResult(false, "Missing URL.", "Empty URL"));

        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }

        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return Task.FromResult(new ToolResult(true, $"Opened {url} in default browser.", $"Opened {url}"));
    }
}

public sealed class WebSearchTool : ITool
{
    public string Name => "web_search";
    public string Description => "Open a web search query in the default browser.";
    public string Group => "web";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["query"] = new JsonObject { ["type"] = "string", ["description"] = "Search query." }
        },
        ["required"] = new JsonArray("query")
    };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var query = arguments["query"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(query))
            return Task.FromResult(new ToolResult(false, "Missing search query.", "Empty query"));

        var url = $"https://www.google.com/search?q={Uri.EscapeDataString(query)}";
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return Task.FromResult(new ToolResult(true, $"Opened web search for '{query}'.", $"Searched: {query}"));
    }
}

public sealed partial class WebFetchTool : ITool
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public string Name => "fetch_web_page";
    public string Description => "Fetch and extract readable text content from a web URL or search topic so Nova can read and summarize online data.";
    public string Group => "web";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["url"] = new JsonObject { ["type"] = "string", ["description"] = "Full URL (https://...) or search topic to fetch." },
            ["max_chars"] = new JsonObject { ["type"] = "integer", ["description"] = "Maximum characters to return (default 6000)." }
        },
        ["required"] = new JsonArray("url")
    };

    [GeneratedRegex(@"<(script|style|noscript|svg)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex StripBlocksRegex();

    [GeneratedRegex(@"</?(?:p|div|h[1-6]|li|tr|br)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockBreakRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex HorizontalWhitespaceRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultiNewlineRegex();

    public static string ExtractReadableText(string html, int maxChars = 6000)
    {
        if (string.IsNullOrWhiteSpace(html))
            return string.Empty;

        var stripped = StripBlocksRegex().Replace(html, " ");
        stripped = BlockBreakRegex().Replace(stripped, "\n");
        stripped = HtmlTagRegex().Replace(stripped, " ");
        stripped = WebUtility.HtmlDecode(stripped);
        stripped = stripped.Replace("\r\n", "\n").Replace('\r', '\n');
        stripped = HorizontalWhitespaceRegex().Replace(stripped, " ");
        stripped = string.Join("\n", stripped.Split('\n').Select(l => l.Trim()));
        stripped = MultiNewlineRegex().Replace(stripped, "\n\n").Trim();

        if (maxChars > 0 && stripped.Length > maxChars)
            return stripped[..maxChars] + "\n...[truncated]";

        return stripped;
    }

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var raw = arguments["url"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(raw))
            return new ToolResult(false, "Missing url or query.", "Empty URL");

        var maxChars = arguments["max_chars"]?.GetValue<int>() ?? 6000;
        maxChars = Math.Clamp(maxChars, 500, 20000);

        var targetUrl = raw;
        if (!targetUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !targetUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            targetUrl = targetUrl.Contains('.') && !targetUrl.Contains(' ')
                ? "https://" + targetUrl
                : $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(targetUrl)}";
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, targetUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) NovaDesktopAgent/1.0");
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new ToolResult(false, $"HTTP {(int)resp.StatusCode} fetching {targetUrl}.", $"HTTP {(int)resp.StatusCode}");

            var text = ExtractReadableText(body, maxChars);
            if (string.IsNullOrWhiteSpace(text))
                return new ToolResult(true, $"Fetched {targetUrl}, but no readable text was found.", "Empty page text");

            return new ToolResult(true, $"Source: {targetUrl}\n\n{text}", $"Fetched {text.Length} chars");
        }
        catch (Exception ex)
        {
            return new ToolResult(false, $"Failed to fetch {targetUrl}: {ex.Message}", "Fetch failed");
        }
    }
}
