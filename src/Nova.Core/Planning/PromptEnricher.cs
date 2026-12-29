using System.Text.RegularExpressions;
using Nova.Core.Models;

namespace Nova.Core.Planning;

public sealed record InterpretedIntent(
    string TargetApp,
    string InterpretedGoal,
    string ActionPlan);

public static partial class PromptEnricher
{
    [GeneratedRegex(@"^(?:close|quit|kill|exit|stop)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex CloseAppRegex();

    [GeneratedRegex(@"^(?:restart|relaunch|reopen)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex RestartAppRegex();

    [GeneratedRegex(@"^(?:play|watch|open|find|search(?:\s+for)?)\s+(?:a\s+video\s+(?:about|on)\s+|videos?\s+(?:about|on)\s+)?(.+?)\s+(?:on|in)\s+youtube$", RegexOptions.IgnoreCase)]
    private static partial Regex YouTubeGoalRegex();

    [GeneratedRegex(@"^(?:send\s+(?:a\s+)?(?:message|dm|text)(?:\s+to\s+(.+?))?|message\s+(.+?)|dm\s+(.+?)|text\s+(.+?))(?:\s+(?:on|in)\s+(whatsapp|discord))?(?:\s+(?:saying|that|:)\s+(.+))?$", RegexOptions.IgnoreCase)]
    private static partial Regex MessagingSendRegex();

    [GeneratedRegex(@"^(?:check|read|show|open)\s+(?:my\s+)?(?:(whatsapp|discord)\s+)?(?:messages|dms|chats?)(?:\s+(?:from|with|in)\s+(.+?))?$", RegexOptions.IgnoreCase)]
    private static partial Regex MessagingReadRegex();

    [GeneratedRegex(@"^(?:play|listen\s+to)\s+(.+?)\s+(?:on|in)\s+spotify$", RegexOptions.IgnoreCase)]
    private static partial Regex SpotifyPlayRegex();

    [GeneratedRegex(@"^(?:find|locate|click|press|select)\s+(?:the\s+)?(.+?)\s+(?:(?:element|button|control|bar|box|field|tab|menu)\s+)?(?:in|on)\s+([a-zA-Z0-9 ._-]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex FindElementInAppRegex();

    [GeneratedRegex(@"^(?:search(?:\s+for)?|find)\s+(.+?)\s+(?:in|on)\s+([a-zA-Z0-9 ._-]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex SearchInAppRegex();

    [GeneratedRegex(@"^(?:search(?:\s+for)?|google)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex WebSearchRegex();

    [GeneratedRegex(@"\b(?:in|on)\s+(spotify|discord|whatsapp|chrome|edge|firefox|notepad|calculator|settings|steam|slack|teams|vlc|youtube|explorer|powershell|terminal|vs\s*code)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NamedAppRegex();

    [GeneratedRegex(@"\b(spotify|discord|whatsapp|chrome|edge|firefox|notepad|calculator|settings|steam|slack|teams|vlc|youtube|explorer|visual studio code|vs\s*code)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AnyKnownAppRegex();

    [GeneratedRegex(@"^(close|quit|kill|open|launch|focus|switch to|pause|play|minimize|maximize|screenshot|ss|restart)\s+it$", RegexOptions.IgnoreCase)]
    private static partial Regex PronounFollowUpRegex();

    public static string? ResolvePronounTarget(IReadOnlyList<ChatMessage>? recentHistory)
    {
        if (recentHistory is null || recentHistory.Count == 0)
            return null;

        for (var i = recentHistory.Count - 1; i >= 0; i--)
        {
            var content = recentHistory[i].Content;
            if (string.IsNullOrWhiteSpace(content))
                continue;

            var mApp = AnyKnownAppRegex().Match(content);
            if (mApp.Success)
                return NormalizeAppName(mApp.Groups[1].Value);
        }

        return null;
    }

    public static InterpretedIntent? InterpretIntent(string rawUserText)
    {
        var trimmed = rawUserText.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;

        var lower = trimmed.ToLowerInvariant();

        // 0a. Direct YouTube goal (never route through Google web_search)
        var mYt = YouTubeGoalRegex().Match(trimmed);
        if (mYt.Success)
        {
            var query = mYt.Groups[1].Value.Trim();
            var encoded = Uri.EscapeDataString(query);
            var ytUrl = $"https://www.youtube.com/results?search_query={encoded}";
            return new InterpretedIntent(
                "YouTube (Default Browser)",
                $"Open YouTube search for '{query}' directly and play the top video.",
                $"NEVER run a generic Google web_search. 1) Navigate directly to '{ytUrl}' via browser_new_tab / browser_navigate / open_url. 2) Proactively start the first video using browser_click_element or browser_evaluate_js(\"document.querySelector('ytd-video-renderer a#thumbnail')?.click()\") when CDP is active (or click_ui_element / take_screenshot(window_title='YouTube') only as last resort).");
        }

        // 0b. Direct Spotify song/artist playback
        var mSpot = SpotifyPlayRegex().Match(trimmed);
        if (mSpot.Success)
        {
            var query = mSpot.Groups[1].Value.Trim();
            return new InterpretedIntent(
                "Spotify",
                $"Search Spotify for '{query}' and start playback.",
                $"1) Call spotify_search(query='{query}') and switch_window('Spotify'). 2) Proactively start playback via click_ui_element('Spotify', 'Play') or media_play_pause / press_hotkey('space', window_title='Spotify') (call take_screenshot(window_title='Spotify') only as last resort).");
        }

        // 0b2. WhatsApp / Discord messaging intents (read or send with ask_user clarification when incomplete)
        var mMsgRead = MessagingReadRegex().Match(trimmed);
        if (mMsgRead.Success)
        {
            var rawPlatform = mMsgRead.Groups[1].Value.Trim();
            var recipient = mMsgRead.Groups[2].Value.Trim();
            var platformName = string.IsNullOrEmpty(rawPlatform)
                ? (lower.Contains("whatsapp", StringComparison.Ordinal) ? "WhatsApp" : lower.Contains("discord", StringComparison.Ordinal) ? "Discord" : "")
                : NormalizeAppName(rawPlatform);

            if (string.IsNullOrEmpty(platformName))
            {
                return new InterpretedIntent(
                    "WhatsApp / Discord (clarify)",
                    "Clarify which messaging platform (WhatsApp or Discord) to read messages from.",
                    "Missing platform: call ask_user(question='Which app should I check for messages?', options=['WhatsApp', 'Discord']) first, then call messaging_read_recent.");
            }

            var recNote = string.IsNullOrEmpty(recipient) ? string.Empty : $" for '{recipient}'";
            return new InterpretedIntent(
                platformName,
                $"Read recent {platformName} messages{recNote}.",
                $"1) Call messaging_read_recent(platform='{platformName.ToLowerInvariant()}'{(string.IsNullOrEmpty(recipient) ? "" : $", recipient='{recipient}'")}). 2) Call take_screenshot(window_title='{platformName}') ONLY as last resort if UI Automation exposes no readable items.");
        }

        var isExplicitMessaging = lower.Contains("whatsapp", StringComparison.Ordinal)
            || lower.Contains("discord", StringComparison.Ordinal)
            || lower.StartsWith("dm ", StringComparison.Ordinal)
            || lower.StartsWith("text ", StringComparison.Ordinal)
            || lower.StartsWith("message ", StringComparison.Ordinal)
            || lower.Contains("send a message", StringComparison.Ordinal)
            || lower.Contains("send message", StringComparison.Ordinal);

        if (isExplicitMessaging)
        {
            var mMsgSend = MessagingSendRegex().Match(trimmed);
            var platform = lower.Contains("whatsapp", StringComparison.Ordinal) ? "WhatsApp"
                : lower.Contains("discord", StringComparison.Ordinal) ? "Discord"
                : string.Empty;

            var recipient = mMsgSend.Success
                ? new[] { mMsgSend.Groups[1].Value, mMsgSend.Groups[2].Value, mMsgSend.Groups[3].Value, mMsgSend.Groups[4].Value }
                    .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? string.Empty
                : string.Empty;
            var messageBody = mMsgSend.Success ? mMsgSend.Groups[6].Value.Trim() : string.Empty;

            var missing = new List<string>();
            if (string.IsNullOrEmpty(platform)) missing.Add("platform (WhatsApp or Discord)");
            if (string.IsNullOrEmpty(recipient)) missing.Add("recipient/channel");
            if (string.IsNullOrEmpty(messageBody)) missing.Add("message text");

            if (missing.Count > 0)
            {
                var target = string.IsNullOrEmpty(platform) ? "WhatsApp / Discord (clarify)" : platform;
                var clarifyOpts = string.IsNullOrEmpty(platform) ? "options=['WhatsApp', 'Discord']" : "concise quick-reply options";
                return new InterpretedIntent(
                    target,
                    $"Clarify missing messaging details ({string.Join(", ", missing)}) before sending.",
                    $"Missing {string.Join(", ", missing)}: call ask_user with {clarifyOpts} to confirm before calling messaging_send_message. Never guess a recipient or send an incomplete message.");
            }

            return new InterpretedIntent(
                platform,
                $"Send {platform} message to '{recipient}'.",
                $"1) Call messaging_open_chat(platform='{platform.ToLowerInvariant()}', recipient='{recipient}') or messaging_send_message(platform='{platform.ToLowerInvariant()}', recipient='{recipient}', message='{messageBody}'). 2) If multiple contacts/channels match or the target is a public channel, call ask_user to confirm before sending.");
        }

        // 0c. Find / click any prompted element inside an app
        var mFindEl = FindElementInAppRegex().Match(trimmed);
        if (mFindEl.Success)
        {
            var element = mFindEl.Groups[1].Value.Trim();
            var app = NormalizeAppName(mFindEl.Groups[2].Value.Trim());
            return new InterpretedIntent(
                app,
                $"Locate and interact with '{element}' inside {app}.",
                $"1) Focus {app} with switch_window('{app}') (or open_app('{app}') if not running). 2) Search UI controls first via list_ui_elements(window_title='{app}', filter='{element}') and click_ui_element(window_title='{app}', element_name='{element}') (or browser_find_elements / browser_click_element if inside a browser). 3) Call take_screenshot(window_title='{app}') + mouse_click(window_title='{app}', relative_to_window=true) ONLY as last resort if native/MCP and UI Automation both fail.");
        }

        // 1. Search for X in Y
        var mSearch = SearchInAppRegex().Match(trimmed);
        if (mSearch.Success)
        {
            var query = mSearch.Groups[1].Value.Trim();
            var app = NormalizeAppName(mSearch.Groups[2].Value.Trim());
            return new InterpretedIntent(
                app,
                $"Focus {app}, locate the search input, type '{query}', and submit.",
                $"1) Check list_windows for '{app}'; if not running, call open_app('{app}') and wait. 2) Call switch_window('{app}'). 3) Use native/MCP tools first (spotify_search / browser_type_into_element) or UI Automation: list_ui_elements(window_title='{app}', filter='Search') and click_ui_element('{app}', 'Search', text_to_type='{query}', press_enter=true) or press_hotkey('ctrl+k', window_title='{app}') / 'ctrl+l'. Call take_screenshot(window_title='{app}') + mouse_click(window_title='{app}', relative_to_window=true) ONLY as last resort.");
        }

        // 2. Short web search ("search <query>" / "google <query>")
        var mWebSearch = WebSearchRegex().Match(trimmed);
        if (mWebSearch.Success)
        {
            var q = mWebSearch.Groups[1].Value.Trim();
            return new InterpretedIntent(
                "Default Browser",
                $"Search the web for '{q}' in the Windows default browser.",
                $"Call mcp_default_browser_web_search(query='{q}') or web_search(query='{q}').");
        }

        // 3. Terse & explicit Music / Audio playback intents
        if (lower is "music" or "play" or "spotify"
            || lower.Contains("music", StringComparison.Ordinal)
            || lower.Contains("song", StringComparison.Ordinal)
            || lower.Contains("spotify", StringComparison.Ordinal)
            || lower.Contains("playlist", StringComparison.Ordinal)
            || lower.Contains("track", StringComparison.Ordinal))
        {
            var app = lower.Contains("youtube", StringComparison.Ordinal) ? "YouTube"
                : lower.Contains("vlc", StringComparison.Ordinal) ? "VLC"
                : lower.Contains("apple music", StringComparison.Ordinal) ? "Apple Music"
                : "Spotify";

            var isPause = lower.Contains("pause", StringComparison.Ordinal) || lower.Contains("stop", StringComparison.Ordinal);
            var isNext = lower.Contains("next", StringComparison.Ordinal) || lower.Contains("skip", StringComparison.Ordinal);

            var goal = isPause
                ? $"Focus {app} and pause playback."
                : isNext
                    ? $"Focus {app} and skip to the next track."
                    : $"Open or focus {app} and resume playback / click Play on the current queue.";

            var controlHint = isPause ? "Pause" : isNext ? "Next" : "Play";
            var appHint = app == "Spotify"
                ? " (Spotify hints: mcp_spotify_media_play_pause, or when focused: Play/Pause button, press_hotkey('space', window_title='Spotify'), Search = 'ctrl+k' or 'ctrl+l')"
                : string.Empty;

            return new InterpretedIntent(
                app,
                goal,
                $"1) Check list_windows for '{app}'; if not running, call open_app('{app}') and wait for its window (or call mcp_spotify_media_play_pause). 2) Call switch_window('{app}') to bring it to the foreground. 3) Discover what to press: call list_ui_elements('{app}') or click_ui_element('{app}', '{controlHint}') first; if UI Automation returns no clear control, immediately call take_screenshot(window_title='{app}') to visually inspect the window and click strictly inside its bounds with mouse_click(window_title='{app}', relative_to_window=true){appHint}. Never click outside window bounds or send alt+tab.");
        }

        // 4. Terse transport & volume commands ("pause", "next", "skip", "prev", "mute", "louder", "quieter")
        if (lower is "pause" or "stop")
        {
            return new InterpretedIntent(
                "active media/browser window",
                "Pause active media playback.",
                "Call mcp_spotify_media_play_pause or focus the active media window and press Space.");
        }

        if (lower is "next" or "skip")
        {
            return new InterpretedIntent(
                "Spotify",
                "Skip to the next track.",
                "Call mcp_spotify_media_next_track or focus Spotify and click Next.");
        }

        if (lower is "prev" or "previous" or "back")
        {
            return new InterpretedIntent(
                "Spotify",
                "Return to the previous track.",
                "Call mcp_spotify_media_previous_track or focus Spotify and click Previous.");
        }

        if (lower is "mute" or "unmute" or "louder" or "quieter" or "volume up" or "volume down")
        {
            return new InterpretedIntent(
                "Windows Audio",
                $"Adjust Windows system audio ({trimmed}).",
                "Use run_powershell with (New-Object -ComObject WScript.Shell).SendKeys([char]173) for mute, [char]175 for volume up, or [char]174 for volume down.");
        }

        // 5. Terse browser / YouTube / tabs / notes / clipboard commands
        if (lower is "yt" or "youtube")
        {
            return new InterpretedIntent(
                "YouTube",
                "Open YouTube in the user's Windows default browser.",
                "Call mcp_default_browser_open_url(url='https://www.youtube.com') or open_url(url='https://www.youtube.com').");
        }

        if (lower is "tabs" or "browser")
        {
            return new InterpretedIntent(
                "Default Browser",
                "Inspect or control tabs in the user's Windows default browser.",
                "Call mcp_default_browser_list_tabs or mcp_default_browser_detect_default_browser.");
        }

        if (lower is "notes")
        {
            return new InterpretedIntent(
                "Quick Notes",
                "Read the user's saved quick notes.",
                "Call mcp_system_utils_read_notes or list_files in Documents/Nova.");
        }

        if (lower is "clipboard" or "paste")
        {
            return new InterpretedIntent(
                "Windows Clipboard",
                "Read the current text from the Windows clipboard.",
                "Call mcp_system_utils_get_clipboard or run_powershell('Get-Clipboard').");
        }

        // 6. Video playback intents without music keyword
        if ((lower.Contains("pause", StringComparison.Ordinal) || lower.Contains("play", StringComparison.Ordinal) || lower.Contains("resume", StringComparison.Ordinal))
            && (lower.Contains("video", StringComparison.Ordinal) || lower.Contains("youtube", StringComparison.Ordinal) || lower.Contains("stream", StringComparison.Ordinal)))
        {
            var mApp = NamedAppRegex().Match(trimmed);
            var app = mApp.Success ? NormalizeAppName(mApp.Groups[1].Value) : "active media/browser window";
            return new InterpretedIntent(
                app,
                $"Focus {app} and toggle video playback.",
                $"1) Call list_windows and switch_window for '{app}'. 2) Call click_ui_element or take_screenshot(window_title='{app}') to inspect the player and click Play/Pause with mouse_click(window_title='{app}', relative_to_window=true).");
        }

        // 7. Explicit UI interaction naming an app
        if (lower.Contains("click", StringComparison.Ordinal) || lower.Contains("button", StringComparison.Ordinal)
            || lower.Contains("play", StringComparison.Ordinal) || lower.Contains("pause", StringComparison.Ordinal)
            || lower.Contains("scroll", StringComparison.Ordinal) || lower.Contains("mouse", StringComparison.Ordinal)
            || lower.Contains("search bar", StringComparison.Ordinal) || lower.Contains("type ", StringComparison.Ordinal))
        {
            var mApp = NamedAppRegex().Match(trimmed);
            var app = mApp.Success ? NormalizeAppName(mApp.Groups[1].Value) : "the target window";
            return new InterpretedIntent(
                app,
                $"Focus {app} and complete '{trimmed}' using grounded UI controls.",
                $"1) Ensure '{app}' is open (list_windows -> open_app if needed) and call switch_window('{app}'). 2) Discover what to press via list_ui_elements('{app}') or click_ui_element; if UI Automation returns no clear control, immediately call take_screenshot(window_title='{app}') to visually inspect the window. 3) Click strictly inside '{app}' bounds using click_ui_element or mouse_click(window_title='{app}', relative_to_window=true) and type with window_title='{app}'. Never click outside window bounds or guess unverified coordinates.");
        }

        return null;
    }

    private static string NormalizeAppName(string raw)
    {
        var clean = raw.Trim().Trim('.', '!', '?');
        return clean.ToLowerInvariant() switch
        {
            "spotify" => "Spotify",
            "discord" => "Discord",
            "whatsapp" => "WhatsApp",
            "chrome" => "Chrome",
            "edge" => "Edge",
            "firefox" => "Firefox",
            "notepad" => "Notepad",
            "calculator" => "Calculator",
            "settings" => "Settings",
            "steam" => "Steam",
            "slack" => "Slack",
            "teams" => "Teams",
            "vlc" => "VLC",
            "youtube" => "YouTube",
            "explorer" => "File Explorer",
            "vs code" or "vscode" or "visual studio code" => "Visual Studio Code",
            _ => char.ToUpperInvariant(clean[0]) + clean[1..]
        };
    }

    public static string EnrichForLlm(string rawUserText) => EnrichForLlm(rawUserText, null);

    public static string EnrichForLlm(string rawUserText, IReadOnlyList<ChatMessage>? recentHistory)
    {
        var trimmed = rawUserText.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return trimmed;

        // Resolve "close it", "pause it", "screenshot it", etc. from recent conversation context
        var effectiveText = trimmed;
        var mPronoun = PronounFollowUpRegex().Match(trimmed);
        if (mPronoun.Success)
        {
            var resolvedTarget = ResolvePronounTarget(recentHistory);
            if (!string.IsNullOrEmpty(resolvedTarget))
            {
                var verb = mPronoun.Groups[1].Value;
                effectiveText = $"{verb} {resolvedTarget}";
            }
        }

        var mClose = CloseAppRegex().Match(effectiveText);
        if (mClose.Success)
        {
            var target = mClose.Groups[1].Value.Trim();
            return $"{trimmed}\n[Backend Context] Intent: Close the running '{target}' application safely using close_app(app_name='{target}') (never send blind alt+f4 to the desktop/shell), then confirm.";
        }

        var mRestart = RestartAppRegex().Match(effectiveText);
        if (mRestart.Success)
        {
            var target = mRestart.Groups[1].Value.Trim();
            return $"{trimmed}\n[Backend Context] Intent: Restart '{target}' by closing/stopping any running instance first, then launching it again with open_app.";
        }

        var lower = effectiveText.ToLowerInvariant();

        if (lower.Contains("new desktop", StringComparison.Ordinal) || lower.Contains("virtual desktop", StringComparison.Ordinal)
            || lower.Contains("new workspace", StringComparison.Ordinal) || lower.Contains("win+tab", StringComparison.Ordinal))
        {
            if (lower.Contains("internet", StringComparison.Ordinal) || lower.Contains("web", StringComparison.Ordinal)
                || lower.Contains("research", StringComparison.Ordinal) || lower.Contains("retrieve", StringComparison.Ordinal)
                || lower.Contains("search", StringComparison.Ordinal) || lower.Contains("online", StringComparison.Ordinal))
            {
                return $"{trimmed}\n[Backend Context] Intent: First create and switch to a new Windows Virtual Desktop using press_hotkey('win+ctrl+d') (cleanly without leaving Task View stuck open), then use web_search / open_url to open the default browser there and fetch_web_page to retrieve and summarize the requested data.";
            }

            return $"{trimmed}\n[Backend Context] Intent: Create and switch to a new Windows Virtual Desktop using press_hotkey('win+ctrl+d') (or 'win+tab' for Task View), then confirm.";
        }

        if (lower is "ss" || lower.Contains("screenshot", StringComparison.Ordinal) || lower.Contains("capture", StringComparison.Ordinal))
        {
            return $"{trimmed}\n[Backend Context] Intent: Capture a targeted screenshot across monitors. Use list_windows/list_monitors or open_path if needed, call take_screenshot(window_title=... or monitor_index=...), and present_in_workspace.";
        }

        var interpreted = InterpretIntent(effectiveText);
        if (interpreted is not null)
        {
            return $"{trimmed}\n[Backend Context] TargetApp: {interpreted.TargetApp} | InterpretedGoal: {interpreted.InterpretedGoal} | ActionPlan: {interpreted.ActionPlan}";
        }

        if (lower.Contains("browser", StringComparison.Ordinal) || lower.Contains("tab", StringComparison.Ordinal)
            || lower.Contains("webpage", StringComparison.Ordinal) || lower.Contains("website", StringComparison.Ordinal))
        {
            return $"{trimmed}\n[Backend Context] Intent: Control the user's Windows default browser. Prefer mcp_default_browser_* tools (detect_default_browser, list_tabs, new_tab, switch_tab, navigate, get_interactive_elements, click_element, type_into_element, get_page_text) or open_url / web_search / fetch_web_page rather than hardcoding open_app('chrome') or guessing raw screen coordinates.";
        }

        if (lower.Contains("research", StringComparison.Ordinal) || lower.Contains("look up", StringComparison.Ordinal)
            || lower.Contains("find out", StringComparison.Ordinal) || lower.Contains("learn about", StringComparison.Ordinal)
            || lower.Contains("information about", StringComparison.Ordinal))
        {
            return $"{trimmed}\n[Backend Context] Intent: Research this topic. Provide a concise, accurate summary and/or use fetch_web_page to retrieve readable content and/or web_search / open_url (which open the user's Windows default browser automatically). Never call open_app('chrome') or open_app('edge') unless the user explicitly named a specific browser.";
        }

        if (lower.Contains("monitor", StringComparison.Ordinal) || lower.Contains("snap ", StringComparison.Ordinal)
            || lower.Contains("move ", StringComparison.Ordinal) || lower.Contains("maximize", StringComparison.Ordinal)
            || lower.Contains("minimize", StringComparison.Ordinal))
        {
            return $"{trimmed}\n[Backend Context] Intent: Visual window placement across monitors. First call list_monitors and list_windows to check monitor X/Y coordinates and where the target window is; then call switch_window to focus it, use press_hotkey('win+shift+right') or press_hotkey('win+shift+left') (or 'win+up'/'win+left'/'win+right') to move/snap it, and verify with list_windows.";
        }

        if (lower.Contains("downloads", StringComparison.Ordinal) || lower.Contains("desktop", StringComparison.Ordinal)
            || lower.Contains("documents", StringComparison.Ordinal) || lower.Contains("folder", StringComparison.Ordinal)
            || lower.Contains("file", StringComparison.Ordinal))
        {
            return $"{trimmed}\n[Backend Context] Intent: Inspect or manage local files/folders using list_files, read_file, open_path, or read-only PowerShell (Get-ChildItem) and report exact paths/sizes.";
        }

        if (lower is "ip" or "wifi" or "specs" || lower.Contains("cpu", StringComparison.Ordinal) || lower.Contains("ram", StringComparison.Ordinal)
            || lower.Contains("memory", StringComparison.Ordinal) || lower.Contains("disk", StringComparison.Ordinal)
            || lower.Contains("ip", StringComparison.Ordinal) || lower.Contains("network", StringComparison.Ordinal)
            || lower.Contains("wifi", StringComparison.Ordinal) || lower.Contains("process", StringComparison.Ordinal)
            || lower.Contains("port", StringComparison.Ordinal) || lower.Contains("service", StringComparison.Ordinal))
        {
            return $"{trimmed}\n[Backend Context] Intent: Query live Windows system/network/process state using get_system_summary, list_monitors, or read-only run_powershell (Get-Process, Get-NetTCPConnection, ipconfig) and report exact figures.";
        }

        if (lower.Contains("window", StringComparison.Ordinal) || lower.Contains("focus", StringComparison.Ordinal))
        {
            return $"{trimmed}\n[Backend Context] Intent: Inspect open windows across monitors with list_windows and focus or control the target using switch_window or press_hotkey.";
        }

        if (ToolSelector.IsPureTextQuery(trimmed))
        {
            return trimmed;
        }

        if (trimmed.Length <= 80)
        {
            return $"{trimmed}\n[Backend Context] Intent: Fulfill this Windows desktop request directly using the most specific available tool or run_powershell without unnecessary <think> overhead.";
        }

        return trimmed;
    }
}
