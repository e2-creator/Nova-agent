using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Tools.Native;

namespace Nova.Tools.Tools;

internal static class MessagingHelper
{
    private const ushort VkShift = 0x10;
    private const ushort VkReturn = 0x0D;
    private const ushort VkControl = 0x11;
    private const ushort VkK = 0x4B;
    private const ushort VkF = 0x46;

    public static string? NormalizePlatform(string? raw)
    {
        var value = raw?.Trim().ToLowerInvariant();
        return value switch
        {
            "whatsapp" or "wa" or "whats app" => "whatsapp",
            "discord" or "dc" => "discord",
            _ => null
        };
    }

    public static string DisplayName(string platform) => platform == "whatsapp" ? "WhatsApp" : "Discord";

    public static List<string> SplitMessageLines(string message) =>
        message.Replace("\r\n", "\n", StringComparison.Ordinal)
               .Replace('\r', '\n')
               .Split('\n')
               .ToList();

    public static async Task<(bool Ok, WindowPlacementInfo? Window, string? Error)> EnsureAppWindowAsync(
        string platform,
        CancellationToken ct)
    {
        var display = DisplayName(platform);
        var window = FindPlatformWindow(display);

        if (window is null)
        {
            var resolved = AppResolver.ResolveMessagingTarget(platform);
            if (!resolved.Found)
                return (false, null, $"Could not find {display} desktop app or web fallback.");

            try
            {
                var psi = resolved.LaunchViaExplorerAppsFolder
                    ? new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{resolved.Target}") { UseShellExecute = true }
                    : new ProcessStartInfo(resolved.Target) { UseShellExecute = true };
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                return (false, null, $"Failed to launch {display}: {ex.Message}");
            }

            for (var i = 0; i < 12 && window is null; i++)
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                window = FindPlatformWindow(display);
            }
        }

        if (window is null || window.Handle == nint.Zero)
            return (false, null, $"{display} window did not appear after launch. If using the web version, sign in in your browser first.");

        if (!Win32Interop.EnsureForegroundWindow(window.Handle))
            return (false, null, $"Could not bring '{window.Title}' to the foreground.");

        await Task.Delay(120, ct).ConfigureAwait(false);
        return (true, window, null);
    }

    public static WindowPlacementInfo? FindPlatformWindow(string displayName)
    {
        var windows = Win32Interop.ListVisibleWindowsDetailed();
        return windows.FirstOrDefault(w =>
            w.Title.Contains(displayName, StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<(bool Ok, string Detail)> NavigateToChatAsync(
        string platform,
        WindowPlacementInfo window,
        string recipient,
        string? serverOrChannel,
        CancellationToken ct)
    {
        var searchQuery = string.IsNullOrWhiteSpace(serverOrChannel)
            ? recipient.Trim()
            : $"{serverOrChannel.Trim()} {recipient.Trim()}";

        if (platform == "discord")
        {
            // Discord Quick Switcher (Ctrl+K) jumps straight to DMs, users, or #channels
            Win32Interop.SendHotkey([VkControl, VkK]);
            await Task.Delay(220, ct).ConfigureAwait(false);
            Win32Interop.TypeUnicodeText(searchQuery);
            await Task.Delay(380, ct).ConfigureAwait(false);

            var elements = UiAutomationInterop.ListElements(window.Handle, null, 45);
            var matches = elements
                .Where(e => !e.IsOffscreen
                    && (e.ControlType is "ListItem" or "Button" or "MenuItem" or "Text")
                    && e.Name.Contains(recipient, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matches.Count > 1 && matches.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            {
                var names = matches.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
                return (true, $"Multiple Discord matches found for '{recipient}': {string.Join(", ", names)}. Verify or call ask_user to confirm the exact chat.");
            }

            Win32Interop.SendHotkey([VkReturn]);
            await Task.Delay(250, ct).ConfigureAwait(false);
            return (true, $"Opened Discord chat for '{searchQuery}' via Quick Switcher.");
        }

        // WhatsApp: find search box via UI Automation first, or Ctrl+F fallback
        var waElements = UiAutomationInterop.ListElements(window.Handle, null, 60);
        var searchBox = waElements.FirstOrDefault(e =>
            !e.IsOffscreen
            && e.ControlType == "Edit"
            && (e.Name.Contains("search", StringComparison.OrdinalIgnoreCase)
                || e.AutomationId.Contains("Search", StringComparison.OrdinalIgnoreCase)));

        if (searchBox is not null && searchBox.Width > 0)
        {
            Win32Interop.MouseClick(searchBox.CenterX, searchBox.CenterY, "left");
            await Task.Delay(120, ct).ConfigureAwait(false);
        }
        else
        {
            Win32Interop.SendHotkey([VkControl, VkF]);
            await Task.Delay(180, ct).ConfigureAwait(false);
        }

        Win32Interop.TypeUnicodeText(searchQuery);
        await Task.Delay(420, ct).ConfigureAwait(false);

        var postSearch = UiAutomationInterop.ListElements(window.Handle, recipient, 25)
            .Where(e => !e.IsOffscreen && (e.ControlType is "ListItem" or "Text" or "Button"))
            .ToList();

        var distinctMatches = postSearch
            .Select(e => e.Name.Trim())
            .Where(n => !string.IsNullOrEmpty(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToList();

        if (distinctMatches.Count > 1)
        {
            return (true, $"Multiple WhatsApp contacts/chats matched '{recipient}': {string.Join(", ", distinctMatches)}. Verify the active header or call ask_user to confirm which contact.");
        }

        if (postSearch.Count > 0)
        {
            var first = postSearch[0];
            Win32Interop.MouseClick(first.CenterX, first.CenterY, "left");
            await Task.Delay(220, ct).ConfigureAwait(false);
            return (true, $"Opened WhatsApp chat '{first.Name}'.");
        }

        Win32Interop.SendHotkey([VkReturn]);
        await Task.Delay(220, ct).ConfigureAwait(false);
        return (true, $"Searched WhatsApp for '{searchQuery}' and selected top result.");
    }

    public static UiElementSnapshot? FindMessageComposer(IReadOnlyList<UiElementSnapshot> elements)
    {
        var edits = elements
            .Where(e => !e.IsOffscreen && (e.ControlType is "Edit" or "Document") && e.Width > 80 && e.Height > 12)
            .ToList();

        var named = edits.FirstOrDefault(e =>
            e.Name.Contains("message", StringComparison.OrdinalIgnoreCase)
            || e.Name.Contains("type a message", StringComparison.OrdinalIgnoreCase)
            || e.Name.Contains("write", StringComparison.OrdinalIgnoreCase)
            || e.AutomationId.Contains("Input", StringComparison.OrdinalIgnoreCase)
            || e.AutomationId.Contains("Composer", StringComparison.OrdinalIgnoreCase));

        return named ?? edits.OrderByDescending(e => e.CenterY).FirstOrDefault();
    }

    public static void TypeMultilineAndSend(string message)
    {
        var lines = SplitMessageLines(message);
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Length > 0)
                Win32Interop.TypeUnicodeText(lines[i]);

            if (i < lines.Count - 1)
            {
                // Shift+Enter inserts a newline without prematurely sending in WhatsApp & Discord
                Win32Interop.SendHotkey([VkShift, VkReturn]);
                Thread.Sleep(25);
            }
        }

        Thread.Sleep(40);
        Win32Interop.SendHotkey([VkReturn]);
    }
}

public sealed class MessagingOpenChatTool : ITool
{
    public string Name => "messaging_open_chat";
    public string Description => "Open or switch to a WhatsApp or Discord chat, DM, group, or #channel using native app search/quick-switcher.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["platform"] = new JsonObject { ["type"] = "string", ["description"] = "Messaging platform: 'whatsapp' or 'discord'." },
            ["recipient"] = new JsonObject { ["type"] = "string", ["description"] = "Contact name, username, group, or #channel to open." },
            ["server_or_channel"] = new JsonObject { ["type"] = "string", ["description"] = "Optional Discord server name when targeting a specific server channel." }
        },
        ["required"] = new JsonArray("platform", "recipient")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "Messaging UI automation requires Windows.", "Windows-only");

        var platform = MessagingHelper.NormalizePlatform(arguments["platform"]?.ToString());
        if (platform is null)
            return new ToolResult(false, "Unsupported or missing platform. Use 'whatsapp' or 'discord' (or call ask_user to clarify).", "Missing platform");

        var recipient = arguments["recipient"]?.ToString()?.Trim();
        if (string.IsNullOrEmpty(recipient))
            return new ToolResult(false, "Missing recipient. Call ask_user to ask who to message.", "Missing recipient");

        var serverOrChannel = arguments["server_or_channel"]?.ToString()?.Trim();
        var (ok, window, err) = await MessagingHelper.EnsureAppWindowAsync(platform, ct).ConfigureAwait(false);
        if (!ok || window is null)
            return new ToolResult(false, err!, $"{MessagingHelper.DisplayName(platform)} unavailable");

        var (_, detail) = await MessagingHelper.NavigateToChatAsync(platform, window, recipient, serverOrChannel, ct).ConfigureAwait(false);
        return new ToolResult(true, detail, $"Opened {MessagingHelper.DisplayName(platform)} chat");
    }
}

public sealed class MessagingReadRecentTool : ITool
{
    public string Name => "messaging_read_recent";
    public string Description => "Read visible recent messages and the active chat header from WhatsApp or Discord via Windows UI Automation without taking a screenshot first.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["platform"] = new JsonObject { ["type"] = "string", ["description"] = "Messaging platform: 'whatsapp' or 'discord'." },
            ["recipient"] = new JsonObject { ["type"] = "string", ["description"] = "Optional contact, DM, or #channel to open before reading." },
            ["count"] = new JsonObject { ["type"] = "integer", ["description"] = "Maximum number of visible message/UI items to return (default 15)." }
        },
        ["required"] = new JsonArray("platform")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "Messaging UI automation requires Windows.", "Windows-only");

        var platform = MessagingHelper.NormalizePlatform(arguments["platform"]?.ToString());
        if (platform is null)
            return new ToolResult(false, "Unsupported or missing platform. Use 'whatsapp' or 'discord' (or call ask_user to clarify).", "Missing platform");

        var recipient = arguments["recipient"]?.ToString()?.Trim();
        var count = Math.Clamp(arguments["count"]?.GetValue<int>() ?? 15, 3, 40);

        var (ok, window, err) = await MessagingHelper.EnsureAppWindowAsync(platform, ct).ConfigureAwait(false);
        if (!ok || window is null)
            return new ToolResult(false, err!, $"{MessagingHelper.DisplayName(platform)} unavailable");

        if (!string.IsNullOrEmpty(recipient))
            await MessagingHelper.NavigateToChatAsync(platform, window, recipient, null, ct).ConfigureAwait(false);

        var elements = UiAutomationInterop.ListElements(window.Handle, null, 90);
        var items = elements
            .Where(e => !e.IsOffscreen
                && !string.IsNullOrWhiteSpace(e.Name)
                && (e.ControlType is "ListItem" or "Text" or "Document" or "Header" or "Heading"))
            .Select(e => $"[{e.ControlType}] {e.Name.Trim()}")
            .Distinct()
            .TakeLast(count)
            .ToList();

        if (items.Count == 0)
        {
            return new ToolResult(
                true,
                $"{MessagingHelper.DisplayName(platform)} window '{window.Title}' is focused, but UI Automation exposed 0 readable message items. Use take_screenshot(window_title='{MessagingHelper.DisplayName(platform)}') as fallback.",
                "No UIA messages exposed");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Window: {window.Title}");
        sb.AppendLine($"Visible {MessagingHelper.DisplayName(platform)} items ({items.Count}):");
        foreach (var item in items)
            sb.AppendLine($"- {item}");

        return new ToolResult(true, sb.ToString().TrimEnd(), $"Read {items.Count} {MessagingHelper.DisplayName(platform)} items");
    }
}

public sealed class MessagingSendMessageTool : ITool
{
    public string Name => "messaging_send_message";
    public string Description => "Open a WhatsApp or Discord chat, focus the message composer via UI Automation, type the message cleanly (preserving newlines via Shift+Enter), and send it.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["platform"] = new JsonObject { ["type"] = "string", ["description"] = "Messaging platform: 'whatsapp' or 'discord'." },
            ["recipient"] = new JsonObject { ["type"] = "string", ["description"] = "Target contact, DM, group, or #channel." },
            ["message"] = new JsonObject { ["type"] = "string", ["description"] = "Exact message text to send." },
            ["server_or_channel"] = new JsonObject { ["type"] = "string", ["description"] = "Optional Discord server name when targeting a specific channel." }
        },
        ["required"] = new JsonArray("platform", "recipient", "message")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "Messaging UI automation requires Windows.", "Windows-only");

        var platform = MessagingHelper.NormalizePlatform(arguments["platform"]?.ToString());
        if (platform is null)
            return new ToolResult(false, "Missing or invalid platform. Call ask_user to ask whether to use WhatsApp or Discord.", "Missing platform");

        var recipient = arguments["recipient"]?.ToString()?.Trim();
        if (string.IsNullOrEmpty(recipient))
            return new ToolResult(false, "Missing recipient. Call ask_user to ask who should receive the message.", "Missing recipient");

        var message = arguments["message"]?.ToString();
        if (string.IsNullOrWhiteSpace(message))
            return new ToolResult(false, "Missing message text. Call ask_user to ask what the message should say.", "Missing message");

        var serverOrChannel = arguments["server_or_channel"]?.ToString()?.Trim();
        var (ok, window, err) = await MessagingHelper.EnsureAppWindowAsync(platform, ct).ConfigureAwait(false);
        if (!ok || window is null)
            return new ToolResult(false, err!, $"{MessagingHelper.DisplayName(platform)} unavailable");

        var (_, navDetail) = await MessagingHelper.NavigateToChatAsync(platform, window, recipient, serverOrChannel, ct).ConfigureAwait(false);
        if (navDetail.StartsWith("Multiple ", StringComparison.OrdinalIgnoreCase))
            return new ToolResult(false, navDetail, "Ambiguous recipient");

        var elements = UiAutomationInterop.ListElements(window.Handle, null, 70);
        var composer = MessagingHelper.FindMessageComposer(elements);
        if (composer is not null)
        {
            Win32Interop.MouseClick(composer.CenterX, composer.CenterY, "left");
            await Task.Delay(120, ct).ConfigureAwait(false);
        }

        MessagingHelper.TypeMultilineAndSend(message);
        return new ToolResult(
            true,
            $"Sent {MessagingHelper.DisplayName(platform)} message to '{recipient}'. ({navDetail})",
            $"Sent to {recipient}");
    }
}
