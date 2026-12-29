using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Tools.Native;

namespace Nova.Tools.Tools;

public sealed class MoveMouseTool : ITool
{
    public string Name => "move_mouse";
    public string Description => "Move the mouse cursor to virtual-desktop screen coordinates (x, y), or window-relative coordinates when window_title and relative_to_window=true are provided.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["x"] = new JsonObject { ["type"] = "integer", ["description"] = "Target X coordinate (screen or window-relative)." },
            ["y"] = new JsonObject { ["type"] = "integer", ["description"] = "Target Y coordinate (screen or window-relative)." },
            ["window_title"] = new JsonObject { ["type"] = "string", ["description"] = "Optional target window title substring to focus and bounds-check before moving." },
            ["relative_to_window"] = new JsonObject { ["type"] = "boolean", ["description"] = "If true, (x, y) are offsets relative to the matched window's top-left corner." }
        },
        ["required"] = new JsonArray("x", "y")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "Mouse control requires Windows.", "Windows-only");

        var x = arguments["x"]?.GetValue<int>() ?? 0;
        var y = arguments["y"]?.GetValue<int>() ?? 0;
        var windowTitle = arguments["window_title"]?.ToString()?.Trim();
        var relativeToWindow = arguments["relative_to_window"]?.GetValue<bool>() ?? false;

        if (relativeToWindow && string.IsNullOrEmpty(windowTitle))
            return new ToolResult(false, "window_title is required when relative_to_window is true.", "Missing window_title");

        if (!string.IsNullOrEmpty(windowTitle))
        {
            var match = Win32Interop.ListVisibleWindowsDetailed()
                .FirstOrDefault(w => w.Title.Contains(windowTitle, StringComparison.OrdinalIgnoreCase));
            if (match is null || match.Handle == nint.Zero)
                return new ToolResult(false, $"No visible window matching '{windowTitle}' was found.", $"Window not found: {windowTitle}");

            if (!Win32Interop.EnsureForegroundWindow(match.Handle))
                return new ToolResult(false, $"Could not confirm foreground focus on '{match.Title}'. Aborting move_mouse so it does not interact with an unrelated app.", "Focus confirmation failed");

            await Task.Delay(100, ct).ConfigureAwait(false);
            var refreshed = Win32Interop.ListVisibleWindowsDetailed().FirstOrDefault(w => w.Handle == match.Handle) ?? match;
            (x, y) = MouseClickTool.ResolveCoordinates(x, y, refreshed.X, refreshed.Y, relativeToWindow);

            if (!MouseClickTool.IsWithinWindowBounds(x, y, refreshed.X, refreshed.Y, refreshed.Width, refreshed.Height))
            {
                return new ToolResult(
                    false,
                    $"Target coordinates ({x}, {y}) are outside '{refreshed.Title}' bounds (X={refreshed.X}, Y={refreshed.Y}, Width={refreshed.Width}, Height={refreshed.Height}). Refusing to move outside the target window.",
                    "Out of window bounds");
            }
        }

        Win32Interop.MoveMouse(x, y);
        return new ToolResult(true, $"Moved mouse cursor to ({x}, {y}).", $"Mouse -> ({x}, {y})");
    }
}

public sealed class MouseClickTool : ITool
{
    public string Name => "mouse_click";
    public string Description => "Move the mouse to (x, y) and click ('left', 'right', or 'double'). Supports window_title + relative_to_window=true for bounds-checked clicks from a window screenshot. Prefer click_ui_element when interacting with named controls.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["x"] = new JsonObject { ["type"] = "integer", ["description"] = "Target X coordinate (screen or window-relative)." },
            ["y"] = new JsonObject { ["type"] = "integer", ["description"] = "Target Y coordinate (screen or window-relative)." },
            ["button"] = new JsonObject { ["type"] = "string", ["description"] = "Click type: left, right, or double." },
            ["window_title"] = new JsonObject { ["type"] = "string", ["description"] = "Target window title substring to focus and bounds-check before clicking." },
            ["relative_to_window"] = new JsonObject { ["type"] = "boolean", ["description"] = "If true, (x, y) are offsets relative to the matched window's top-left corner." }
        },
        ["required"] = new JsonArray("x", "y")
    };

    public static (int Left, int Top, int Right, int Bottom) SelectEffectiveBounds(
        int dwmHr,
        (int Left, int Top, int Right, int Bottom) dwmBounds,
        (int Left, int Top, int Right, int Bottom) fallbackBounds)
    {
        var r = Win32Interop.NormalizeWindowRect(
            dwmHr,
            new Win32Interop.RECT { Left = dwmBounds.Left, Top = dwmBounds.Top, Right = dwmBounds.Right, Bottom = dwmBounds.Bottom },
            new Win32Interop.RECT { Left = fallbackBounds.Left, Top = fallbackBounds.Top, Right = fallbackBounds.Right, Bottom = fallbackBounds.Bottom });
        return (r.Left, r.Top, r.Right, r.Bottom);
    }

    public static (int X, int Y) ResolveCoordinates(int x, int y, int windowX, int windowY, bool relativeToWindow) =>
        relativeToWindow ? (windowX + x, windowY + y) : (x, y);

    public static bool IsWithinWindowBounds(int absX, int absY, int winX, int winY, int winWidth, int winHeight) =>
        winWidth > 0 && winHeight > 0 &&
        absX >= winX && absX < winX + winWidth &&
        absY >= winY && absY < winY + winHeight;

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "Mouse click requires Windows.", "Windows-only");

        var x = arguments["x"]?.GetValue<int>() ?? 0;
        var y = arguments["y"]?.GetValue<int>() ?? 0;
        var button = arguments["button"]?.ToString()?.Trim() ?? "left";
        var windowTitle = arguments["window_title"]?.ToString()?.Trim();
        var relativeToWindow = arguments["relative_to_window"]?.GetValue<bool>() ?? false;

        if (relativeToWindow && string.IsNullOrEmpty(windowTitle))
            return new ToolResult(false, "window_title is required when relative_to_window is true.", "Missing window_title");

        if (!string.IsNullOrEmpty(windowTitle))
        {
            var match = Win32Interop.ListVisibleWindowsDetailed()
                .FirstOrDefault(w => w.Title.Contains(windowTitle, StringComparison.OrdinalIgnoreCase));
            if (match is null || match.Handle == nint.Zero)
                return new ToolResult(false, $"No visible window matching '{windowTitle}' was found.", $"Window not found: {windowTitle}");

            if (!Win32Interop.EnsureForegroundWindow(match.Handle))
                return new ToolResult(false, $"Could not confirm foreground focus on '{match.Title}'. Aborting click so it does not unfocus into another app.", "Focus confirmation failed");

            await Task.Delay(100, ct).ConfigureAwait(false);
            var refreshed = Win32Interop.ListVisibleWindowsDetailed().FirstOrDefault(w => w.Handle == match.Handle) ?? match;
            (x, y) = ResolveCoordinates(x, y, refreshed.X, refreshed.Y, relativeToWindow);

            if (!IsWithinWindowBounds(x, y, refreshed.X, refreshed.Y, refreshed.Width, refreshed.Height))
            {
                return new ToolResult(
                    false,
                    $"Target coordinates ({x}, {y}) are outside '{refreshed.Title}' bounds (X={refreshed.X}, Y={refreshed.Y}, Width={refreshed.Width}, Height={refreshed.Height}). Refusing to click outside the target window.",
                    "Out of window bounds");
            }
        }

        Win32Interop.MouseClick(x, y, button);
        return new ToolResult(true, $"Performed {button} click at ({x}, {y}).", $"{button} click ({x}, {y})");
    }
}

public sealed class MouseScrollTool : ITool
{
    public string Name => "mouse_scroll";
    public string Description => "Scroll the mouse wheel vertically (positive = up, negative = down, e.g. -240 or 240), optionally at (x, y).";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["delta"] = new JsonObject { ["type"] = "integer", ["description"] = "Wheel delta (120 per notch; negative scrolls down)." },
            ["x"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional X coordinate to hover before scrolling." },
            ["y"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional Y coordinate to hover before scrolling." }
        },
        ["required"] = new JsonArray("delta")
    };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(new ToolResult(false, "Mouse scroll requires Windows.", "Windows-only"));

        var delta = arguments["delta"]?.GetValue<int>() ?? -240;
        int? x = arguments["x"]?.GetValue<int>();
        int? y = arguments["y"]?.GetValue<int>();
        Win32Interop.MouseScroll(delta, x, y);
        return Task.FromResult(new ToolResult(true, $"Scrolled mouse wheel by {delta}.", $"Scroll {delta}"));
    }
}

public sealed class ListUiElementsTool : ITool
{
    public string Name => "list_ui_elements";
    public string Description => "Inspect interactive UI elements (buttons, inputs, menu items) inside a window by title, returning their names, types, and coordinates.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["window_title"] = new JsonObject { ["type"] = "string", ["description"] = "Substring of the target window title (e.g. 'Spotify')." },
            ["filter"] = new JsonObject { ["type"] = "string", ["description"] = "Optional filter substring for element name or control type." },
            ["max_results"] = new JsonObject { ["type"] = "integer", ["description"] = "Maximum elements to return (default 30)." }
        },
        ["required"] = new JsonArray("window_title")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var windowTitle = arguments["window_title"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(windowTitle))
            return new ToolResult(false, "Missing window_title.", "Empty window_title");

        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "UI element inspection requires Windows.", "Windows-only");

        var filter = arguments["filter"]?.ToString()?.Trim();
        var maxResults = Math.Clamp(arguments["max_results"]?.GetValue<int>() ?? 30, 1, 80);

        var match = Win32Interop.ListVisibleWindowsDetailed()
            .FirstOrDefault(w => w.Title.Contains(windowTitle, StringComparison.OrdinalIgnoreCase));

        if (match is null || match.Handle == nint.Zero)
            return new ToolResult(false, $"No visible window matching '{windowTitle}' was found.", $"Window not found: {windowTitle}");

        if (!Win32Interop.EnsureForegroundWindow(match.Handle))
            return new ToolResult(false, $"Could not focus '{match.Title}'.", "Focus confirmation failed");

        await Task.Delay(120, ct).ConfigureAwait(false);
        var elements = UiAutomationInterop.ListElements(match.Handle, filter, maxResults);
        if (elements.Count == 0)
            return new ToolResult(true, $"No UI Automation elements found in '{match.Title}'. Call take_screenshot(window_title='{match.Title}') to visually locate controls instead of guessing coordinates.", "0 UI elements");

        var lines = elements.Select((e, i) =>
            $"{i + 1}. [{e.ControlType}] \"{e.Name}\" at ({e.CenterX}, {e.CenterY}){(string.IsNullOrEmpty(e.AutomationId) ? "" : $" id={e.AutomationId}")}");
        return new ToolResult(true, string.Join(Environment.NewLine, lines), $"{elements.Count} UI element(s)");
    }
}

public sealed class ClickUiElementTool : ITool
{
    public string Name => "click_ui_element";
    public string Description => "Focus a window, locate a named UI element (e.g. 'Play', 'Pause', 'Search') via Windows UI Automation, click it, and optionally type text.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["window_title"] = new JsonObject { ["type"] = "string", ["description"] = "Substring of the target window title (e.g. 'Spotify')." },
            ["element_name"] = new JsonObject { ["type"] = "string", ["description"] = "Name or AutomationId of the button/input/control (e.g. 'Play', 'Search')." },
            ["control_type"] = new JsonObject { ["type"] = "string", ["description"] = "Optional ControlType filter (e.g. 'Button', 'Edit')." },
            ["text_to_type"] = new JsonObject { ["type"] = "string", ["description"] = "Optional text to type after clicking the element." },
            ["press_enter"] = new JsonObject { ["type"] = "boolean", ["description"] = "Whether to press Enter after typing text_to_type." }
        },
        ["required"] = new JsonArray("window_title", "element_name")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var windowTitle = arguments["window_title"]?.ToString()?.Trim() ?? string.Empty;
        var elementName = arguments["element_name"]?.ToString()?.Trim() ?? string.Empty;
        var controlType = arguments["control_type"]?.ToString()?.Trim();
        var textToType = arguments["text_to_type"]?.ToString();
        var pressEnter = arguments["press_enter"]?.GetValue<bool>() ?? false;

        if (string.IsNullOrEmpty(windowTitle) || string.IsNullOrEmpty(elementName))
            return new ToolResult(false, "Both window_title and element_name are required.", "Missing parameters");

        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "UI element clicking requires Windows.", "Windows-only");

        var match = Win32Interop.ListVisibleWindowsDetailed()
            .FirstOrDefault(w => w.Title.Contains(windowTitle, StringComparison.OrdinalIgnoreCase));

        if (match is null || match.Handle == nint.Zero)
            return new ToolResult(false, $"No visible window matching '{windowTitle}' was found.", $"Window not found: {windowTitle}");

        if (!Win32Interop.EnsureForegroundWindow(match.Handle))
            return new ToolResult(false, $"Could not confirm foreground focus on '{match.Title}'. Aborting click_ui_element so it does not click another app.", "Focus confirmation failed");

        await Task.Delay(120, ct).ConfigureAwait(false);

        var (success, message, _, suggestions) = UiAutomationInterop.ClickElement(match.Handle, elementName, controlType);
        if (!success)
        {
            var hint = suggestions.Count > 0
                ? $" Closest elements: {string.Join(", ", suggestions)}. Or call take_screenshot(window_title='{match.Title}') to locate the control visually."
                : $" Call take_screenshot(window_title='{match.Title}') to locate the control visually.";
            return new ToolResult(false, message + hint, $"Element not found: {elementName}");
        }

        if (!string.IsNullOrEmpty(textToType))
        {
            await Task.Delay(120, ct).ConfigureAwait(false);
            Win32Interop.TypeUnicodeText(textToType);
            if (pressEnter && Win32Interop.TryResolveVirtualKey("enter", out var enterVk))
            {
                await Task.Delay(60, ct).ConfigureAwait(false);
                Win32Interop.SendHotkey([enterVk]);
            }
            return new ToolResult(true, $"{message} Typed '{textToType}'.", $"Clicked & typed in {windowTitle}");
        }

        return new ToolResult(true, message, $"Clicked '{elementName}'");
    }
}
