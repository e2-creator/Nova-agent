using System.Diagnostics;
using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Tools.Native;

namespace Nova.Tools.Tools;

public sealed class MediaPlayPauseTool : ITool
{
    public string Name => "media_play_pause";
    public string Description => "Toggle play/pause for Spotify and Windows media playback using native Win32 media key.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new() { ["type"] = "object", ["properties"] = new JsonObject() };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(new ToolResult(false, "Media key control requires Windows.", "Windows-only"));
        Win32Interop.SendMediaKey(Win32Interop.VK_MEDIA_PLAY_PAUSE);
        return Task.FromResult(new ToolResult(true, "Sent media Play/Pause key.", "Media Play/Pause"));
    }
}

public sealed class MediaNextTrackTool : ITool
{
    public string Name => "media_next_track";
    public string Description => "Skip to the next media track using native Win32 media key.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new() { ["type"] = "object", ["properties"] = new JsonObject() };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(new ToolResult(false, "Media key control requires Windows.", "Windows-only"));
        Win32Interop.SendMediaKey(Win32Interop.VK_MEDIA_NEXT_TRACK);
        return Task.FromResult(new ToolResult(true, "Skipped to next track.", "Next track"));
    }
}

public sealed class MediaPrevTrackTool : ITool
{
    public string Name => "media_prev_track";
    public string Description => "Return to the previous media track using native Win32 media key.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new() { ["type"] = "object", ["properties"] = new JsonObject() };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(new ToolResult(false, "Media key control requires Windows.", "Windows-only"));
        Win32Interop.SendMediaKey(Win32Interop.VK_MEDIA_PREV_TRACK);
        return Task.FromResult(new ToolResult(true, "Returned to previous track.", "Previous track"));
    }
}

public sealed class SpotifySearchTool : ITool
{
    public string Name => "spotify_search";
    public string Description => "Open Spotify directly to search for a song, artist, album, or playlist.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["query"] = new JsonObject { ["type"] = "string", ["description"] = "Song, artist, or playlist query." } },
        ["required"] = new JsonArray("query")
    };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var query = arguments["query"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(query))
            return Task.FromResult(new ToolResult(false, "Missing query.", "Missing query"));
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(new ToolResult(false, "Spotify URI launch requires Windows.", "Windows-only"));

        var uri = "spotify:search:" + Uri.EscapeDataString(query);
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        return Task.FromResult(new ToolResult(true, $"Opened Spotify search for '{query}'.", $"Spotify: {query}"));
    }
}

public sealed class GetClipboardTool : ITool
{
    public string Name => "get_clipboard";
    public string Description => "Read text currently stored in the Windows clipboard.";
    public string Group => "system_media";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new() { ["type"] = "object", ["properties"] = new JsonObject() };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(new ToolResult(false, "Clipboard access requires Windows.", "Windows-only"));
        var text = Win32Interop.GetClipboardText();
        return Task.FromResult(text is null
            ? new ToolResult(false, "Could not open Windows clipboard.", "Clipboard busy")
            : new ToolResult(true, text, $"Clipboard ({text.Length} chars)"));
    }
}

public sealed class SetClipboardTool : ITool
{
    public string Name => "set_clipboard";
    public string Description => "Copy text to the Windows clipboard.";
    public string Group => "system_media";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["text"] = new JsonObject { ["type"] = "string", ["description"] = "Text to copy." } },
        ["required"] = new JsonArray("text")
    };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var text = arguments["text"]?.ToString() ?? string.Empty;
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(new ToolResult(false, "Clipboard access requires Windows.", "Windows-only"));
        var ok = Win32Interop.SetClipboardText(text);
        return Task.FromResult(ok
            ? new ToolResult(true, $"Copied {text.Length} character(s) to clipboard.", "Copied to clipboard")
            : new ToolResult(false, "Could not write to Windows clipboard.", "Clipboard error"));
    }
}
