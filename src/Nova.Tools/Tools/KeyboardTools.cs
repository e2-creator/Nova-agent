using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Tools.Native;

namespace Nova.Tools.Tools;

public sealed class PressHotkeyTool : ITool
{
    public string Name => "press_hotkey";
    public string Description => "Press a keyboard shortcut using native Win32 SendInput (e.g. 'ctrl+c', 'alt+tab', 'win+d', 'ctrl+shift+s').";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["hotkey"] = new JsonObject { ["type"] = "string", ["description"] = "Shortcut string separated by '+', e.g. 'ctrl+l' or 'alt+f4'." },
            ["window_title"] = new JsonObject { ["type"] = "string", ["description"] = "Optional target window title substring to focus before sending the hotkey." }
        },
        ["required"] = new JsonArray("hotkey")
    };

    public static bool TryResolveHotkeySequence(string hotkey, out List<ushort> virtualKeys, out string? unknownToken)
    {
        var tokens = hotkey.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        virtualKeys = new List<ushort>(tokens.Length);
        unknownToken = null;
        if (tokens.Length == 0)
            return false;

        foreach (var token in tokens)
        {
            if (!Win32Interop.TryResolveVirtualKey(token, out var vk))
            {
                unknownToken = token;
                return false;
            }
            virtualKeys.Add(vk);
        }
        return true;
    }

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var hotkey = arguments["hotkey"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(hotkey))
            return new ToolResult(false, "Missing hotkey.", "No hotkey provided");

        if (!TryResolveHotkeySequence(hotkey, out var vks, out var unknownToken))
            return new ToolResult(false, $"Unsupported key token '{unknownToken}'.", $"Unknown key: {unknownToken}");

        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "Win32 SendInput requires Windows.", "Windows-only");

        var targetWindow = arguments["window_title"]?.ToString()?.Trim();
        var lower = hotkey.ToLowerInvariant().Replace(" ", "");
        if (!string.IsNullOrEmpty(targetWindow) && (lower is "alt+tab" or "ctrl+alt+tab"))
            return new ToolResult(false, $"Blocked window-switching hotkey '{hotkey}' while targeting '{targetWindow}'. Keep input inside the target window.", "Blocked focus-stealing hotkey");

        var (focused, focusErr) = await TypeIntoActiveWindowTool.EnsureWindowFocusedAsync(targetWindow, ct).ConfigureAwait(false);
        if (!focused)
            return new ToolResult(false, focusErr!, "Focus confirmation failed");

        Win32Interop.SendHotkey(vks);

        if (lower is "win+ctrl+d" or "win+ctrl+left" or "win+ctrl+right" or "win+tab")
            await Task.Delay(250, ct).ConfigureAwait(false);

        return new ToolResult(true, $"Pressed hotkey '{hotkey}'.", $"Hotkey: {hotkey}");
    }
}

public sealed class PressKeySequenceTool : ITool
{
    public string Name => "press_key_sequence";
    public string Description => "Press a sequence of shortcuts or keys in order with a short delay between steps.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["keys"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["type"] = "string" },
                ["description"] = "List of keys or hotkeys to press in order."
            }
        },
        ["required"] = new JsonArray("keys")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (arguments["keys"] is not JsonArray arr || arr.Count == 0)
            return new ToolResult(false, "Missing key sequence.", "Empty key sequence");

        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "Win32 SendInput requires Windows.", "Windows-only");

        var pressed = new List<string>();
        foreach (var item in arr)
        {
            ct.ThrowIfCancellationRequested();
            var combo = item?.ToString()?.Trim();
            if (string.IsNullOrEmpty(combo)) continue;

            var vks = new List<ushort>();
            foreach (var token in combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Win32Interop.TryResolveVirtualKey(token, out var vk))
                    return new ToolResult(false, $"Unsupported key '{token}'.", $"Unknown key: {token}");
                vks.Add(vk);
            }

            var (focused, focusErr) = await TypeIntoActiveWindowTool.EnsureWindowFocusedAsync(arguments["window_title"]?.ToString(), ct).ConfigureAwait(false);
        if (!focused)
            return new ToolResult(false, focusErr!, "Window not found");

        Win32Interop.SendHotkey(vks);
            pressed.Add(combo);
            await Task.Delay(80, ct).ConfigureAwait(false);
        }

        return new ToolResult(true, $"Pressed sequence: {string.Join(" -> ", pressed)}", $"Sequence ({pressed.Count} keys)");
    }
}

public sealed class TypeIntoActiveWindowTool : ITool
{
    public string Name => "type_into_active_window";
    public string Description => "Type Unicode text directly into the currently focused window using Win32 SendInput.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["text"] = new JsonObject { ["type"] = "string", ["description"] = "Text to type." },
            ["press_enter"] = new JsonObject { ["type"] = "boolean", ["description"] = "Whether to press Enter after typing." },
            ["window_title"] = new JsonObject { ["type"] = "string", ["description"] = "Optional target window title substring to focus before typing." }
        },
        ["required"] = new JsonArray("text")
    };

    public static List<string> SplitLinesForTyping(string text) => Win32Interop.SplitLinesForTyping(text);

    internal static async Task<(bool Ok, string? Error)> EnsureWindowFocusedAsync(string? windowTitle, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(windowTitle))
            return (true, null);

        var match = Win32Interop.ListVisibleWindowsDetailed()
            .FirstOrDefault(w => w.Title.Contains(windowTitle.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null || match.Handle == nint.Zero)
            return (false, $"No visible window matching '{windowTitle}' was found to receive keyboard input.");

        if (!Win32Interop.EnsureForegroundWindow(match.Handle))
            return (false, $"Could not confirm foreground focus on '{match.Title}'. Aborting keyboard input so it does not type into another app.");

        await Task.Delay(80, ct).ConfigureAwait(false);
        return (true, null);
    }

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var text = arguments["text"]?.ToString() ?? string.Empty;
        var pressEnter = arguments["press_enter"]?.GetValue<bool>() ?? false;

        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "Win32 SendInput requires Windows.", "Windows-only");

        var (focused, focusErr) = await EnsureWindowFocusedAsync(arguments["window_title"]?.ToString(), ct).ConfigureAwait(false);
        if (!focused)
            return new ToolResult(false, focusErr!, "Window not found");

        Win32Interop.TypeUnicodeText(text);
        if (pressEnter && Win32Interop.TryResolveVirtualKey("enter", out var enterVk))
            Win32Interop.SendHotkey([enterVk]);

        return new ToolResult(true, $"Typed {text.Length} character(s) into active window.", $"Typed {text.Length} chars");
    }
}
