using System.Diagnostics;
using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Tools.Native;

namespace Nova.Tools.Tools;

public sealed class SystemSummaryTool : ITool
{
    public string Name => "get_system_summary";
    public string Description => "Get a concise summary of OS, machine name, CPU count, monitors, memory, and disk free space.";
    public string Group => "system_media";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new() { ["type"] = "object", ["properties"] = new JsonObject() };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var os = Environment.OSVersion.VersionString;
        var cpus = Environment.ProcessorCount;
        var monitors = Win32Interop.ListMonitors().Count;
        var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady);
        var diskLine = drive is not null
            ? $"{drive.Name} {drive.AvailableFreeSpace / (1024.0 * 1024 * 1024):F1} GB free of {drive.TotalSize / (1024.0 * 1024 * 1024):F1} GB"
            : "Unknown disk";

        var procMemMb = Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024);
        var summary = $"Machine: {Environment.MachineName}\nOS: {os}\nLogical CPUs: {cpus}\nMonitors: {monitors}\nDisk: {diskLine}\nNova Working Set: {procMemMb:F1} MB";
        return Task.FromResult(new ToolResult(true, summary, $"System summary ({cpus} CPUs, {monitors} monitor(s))"));
    }
}

public sealed class TakeScreenshotTool : ITool
{
    public string Name => "take_screenshot";
    public string Description => "Capture a PNG screenshot of a specific window (window_title), a specific monitor (monitor_index), or the full multi-monitor virtual desktop, and attach it for visual inspection.";
    public string Group => "system_media";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["window_title"] = new JsonObject { ["type"] = "string", ["description"] = "Optional substring of a window title to focus and capture." },
            ["monitor_index"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional 1-based monitor index to capture." }
        }
    };

    public static string FormatWindowNotFoundError(string windowTitle, IReadOnlyList<string> visibleWindowTitles)
    {
        var listText = visibleWindowTitles.Count > 0
            ? string.Join(", ", visibleWindowTitles.Select(t => $"'{t}'"))
            : "(none)";
        return $"No visible window matching '{windowTitle}' found across monitors. Open or focus '{windowTitle}' first instead of capturing unrelated desktop context. Visible windows: {listText}.";
    }

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Nova");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png");

        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "Native screen capture requires Windows.", "Windows-only");

        var windowTitle = arguments["window_title"]?.ToString()?.Trim();
        var monitorIndex = arguments["monitor_index"]?.GetValue<int?>();

        if (!string.IsNullOrEmpty(windowTitle))
        {
            var match = Win32Interop.ListVisibleWindowsDetailed()
                .FirstOrDefault(w => w.Title.Contains(windowTitle, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                var visibleTitles = Win32Interop.ListVisibleWindowsDetailed()
                    .Select(w => w.Title)
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(12)
                    .ToList();
                return new ToolResult(false, FormatWindowNotFoundError(windowTitle, visibleTitles), $"Window not found: {windowTitle}");
            }

            if (match.IsMinimized)
                Win32Interop.ShowWindow(match.Handle, Win32Interop.SW_RESTORE);
            Win32Interop.SetForegroundWindow(match.Handle);
            await Task.Delay(180, ct).ConfigureAwait(false);

            // Re-read bounds after restore/focus
            var refreshed = Win32Interop.ListVisibleWindowsDetailed().FirstOrDefault(w => w.Handle == match.Handle) ?? match;
            if (refreshed.Width <= 0 || refreshed.Height <= 0)
                return new ToolResult(false, $"Window '{refreshed.Title}' has invalid bounds ({refreshed.Width}x{refreshed.Height}).", "Invalid window bounds");

            var okWin = Win32Interop.CaptureRegionPng(path, refreshed.X, refreshed.Y, refreshed.Width, refreshed.Height);
            if (!okWin)
                return new ToolResult(false, $"Failed to capture window '{refreshed.Title}'.", "Window capture failed");

            var winBase64 = Convert.ToBase64String(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false));
            return new ToolResult(
                true,
                $"Captured '{refreshed.Title}' on Monitor {refreshed.MonitorIndex} (bounds: X={refreshed.X}, Y={refreshed.Y}, Width={refreshed.Width}, Height={refreshed.Height}) and saved to '{path}'. Use window_title='{refreshed.Title}' with relative_to_window=true when clicking coordinates from this screenshot.",
                $"Window screenshot: {refreshed.Title}",
                LastFilePath: path,
                WorkspacePreviewPath: path,
                ImageBase64: winBase64,
                ImageMimeType: "image/png");
        }

        if (monitorIndex is > 0)
        {
            var mon = Win32Interop.ListMonitors().FirstOrDefault(m => m.Index == monitorIndex.Value);
            if (mon is null)
                return new ToolResult(false, $"Monitor {monitorIndex.Value} not found.", $"Invalid monitor {monitorIndex.Value}");

            var okMon = Win32Interop.CaptureRegionPng(path, mon.X, mon.Y, mon.Width, mon.Height);
            if (!okMon)
                return new ToolResult(false, $"Failed to capture Monitor {mon.Index}.", "Monitor capture failed");

            var monBase64 = Convert.ToBase64String(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false));
            return new ToolResult(
                true,
                $"Captured Monitor {mon.Index} (X={mon.X}, Y={mon.Y}, Width={mon.Width}, Height={mon.Height}) to '{path}'.",
                $"Monitor {mon.Index} screenshot",
                LastFilePath: path,
                WorkspacePreviewPath: path,
                ImageBase64: monBase64,
                ImageMimeType: "image/png");
        }

        var okAll = Win32Interop.CaptureVirtualDesktopPng(path);
        if (!okAll)
            return new ToolResult(false, "Failed to capture virtual desktop.", "Capture failed");

        var desktopBase64 = Convert.ToBase64String(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false));
        return new ToolResult(
            true,
            $"Captured full virtual desktop screenshot to '{path}'.",
            $"Screenshot: {Path.GetFileName(path)}",
            LastFilePath: path,
            WorkspacePreviewPath: path,
            ImageBase64: desktopBase64,
            ImageMimeType: "image/png");
    }
}
