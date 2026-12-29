using Nova.Core.Interfaces;
using Nova.Core.Models;

namespace Nova.Core.Planning;

public static class ToolSelector
{
    private static readonly Dictionary<string, string[]> GroupKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["apps_windows"] = ["app", "open ", "launch", "close ", "quit ", "kill ", "window", "monitor", "desktop", "workspace", "win+tab", "move ", "snap ", "switch", "focus", "maximize", "minimize", "notepad", "chrome", "edge", "discord", "whatsapp", "dm", "message", "text ", "send ", "channel", "server", "reply", "click", "button", "play", "pause", "music", "song", "spotify", "playlist", "next", "skip", "prev", "previous", "mute", "unmute", "louder", "quieter", "mouse", "scroll", "ui", "search bar", "type ", "type", "press ", "hotkey", "shortcut", "key", "ctrl+", "alt+", "win+"],
        ["files_docs"] = ["file", "folder", "document", "note ", "notes", "write ", "draft ", "save ", "find ", "search file", "rename", "delete", "organize", "downloads", "desktop", "documents", "read ", "preview", "list "],
        ["system_media"] = ["clipboard", "note", "notes", "ss", "specs", "volume", "mute", "brightness", "screen", "screenshot", "cpu", "ram", "memory", "disk", "battery", "system", "settings", "cache", "temp", "process", "service", "ip", "network", "wifi", "port"],
        ["web"] = ["yt", "youtube", "tab", "tabs", "webpage", "web page", "navigate", "reload", "scroll", "http", "www.", ".com", ".org", ".io", "url", "website", "browser", "google ", "search ", "research", "look up", "find out", "learn about", "information about", "internet", "online", "retrieve", "fetch", "web page", "webpage"],
        ["shell"] = ["powershell", "terminal", "cmd", "run script", "command line", "ipconfig", "netstat", "tasklist", "whoami", "ping", "port"]
    };

    private static readonly string[] QaStarters = ["what ", "what's ", "who ", "why ", "how ", "when ", "where ", "explain ", "compare ", "summarize ", "define ", "tell me", "write ", "draft ", "poem", "story", "joke"];

    private static readonly string[] MultiStepIndicators =
    [
        " and ", " then ", ",", ";", " after ", " before ", " first ", " finally ",
        " step ", " workflow", " organize ", " clean up", " audit "
    ];

    public static string StripBackendContext(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var idx = text.IndexOf("\n[Backend Context]", StringComparison.Ordinal);
        return idx >= 0 ? text[..idx].Trim() : text.Trim();
    }

    public static bool RequiresPlanning(string userText)
    {
        var trimmed = StripBackendContext(userText);
        if (trimmed.Length > 100)
            return true;

        var lower = trimmed.ToLowerInvariant();
        if (lower.Contains("virtual desktop", StringComparison.Ordinal)
            || lower.Contains("new desktop", StringComparison.Ordinal)
            || lower.Contains("different desktop", StringComparison.Ordinal)
            || lower.Contains("workspace", StringComparison.Ordinal)
            || lower.Contains("retrieve", StringComparison.Ordinal)
            || lower.Contains("fetch", StringComparison.Ordinal))
            return true;

        return MultiStepIndicators.Any(m => lower.Contains(m, StringComparison.Ordinal));
    }

    public static IReadOnlyList<ToolDefinition> SelectTools(string userText, IToolRegistry registry)
    {
        var lower = userText.Trim().ToLowerInvariant();
        var matchedGroups = GroupKeywords
            .Where(kv => kv.Value.Any(kw => lower.Contains(kw, StringComparison.Ordinal)))
            .Select(kv => kv.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (matchedGroups.Count == 0)
        {
            if ((QaStarters.Any(s => lower.StartsWith(s, StringComparison.Ordinal)) || lower.Contains('?'))
                && !lower.Contains("my ", StringComparison.Ordinal)
                && !lower.Contains("this ", StringComparison.Ordinal))
            {
                return [];
            }

            matchedGroups.Add("apps_windows");
            matchedGroups.Add("files_docs");
            matchedGroups.Add("shell");
        }
        else if (matchedGroups.Contains("files_docs") || matchedGroups.Contains("system_media") || matchedGroups.Contains("apps_windows"))
        {
            matchedGroups.Add("shell");
        }

        // Keep tool schema payload tight (top relevant tools in priority order) so local prompt eval stays fast
        var orderedNames = new List<string>();
        void AddTools(params string[] names)
        {
            foreach (var n in names)
            {
                if (!orderedNames.Contains(n, StringComparer.OrdinalIgnoreCase))
                    orderedNames.Add(n);
            }
        }

        var isMessagingAction = lower.Contains("whatsapp", StringComparison.Ordinal)
            || lower.Contains("discord", StringComparison.Ordinal)
            || lower.Contains("dm ", StringComparison.Ordinal) || lower.StartsWith("dm ", StringComparison.Ordinal)
            || lower.Contains("message", StringComparison.Ordinal) || lower.Contains("text ", StringComparison.Ordinal)
            || lower.Contains("send ", StringComparison.Ordinal) || lower.Contains("reply", StringComparison.Ordinal)
            || lower.Contains("channel", StringComparison.Ordinal) || lower.Contains("server", StringComparison.Ordinal);

        if (isMessagingAction)
        {
            AddTools("messaging_open_chat", "messaging_read_recent", "messaging_send_message", "ask_user", "open_app", "switch_window", "list_ui_elements", "click_ui_element", "type_into_active_window", "press_hotkey");
        }

        var isSiteOrBrowserAction = lower.Contains("youtube", StringComparison.Ordinal)
            || lower.Contains("browser", StringComparison.Ordinal) || lower.Contains("tab", StringComparison.Ordinal)
            || lower.Contains("webpage", StringComparison.Ordinal) || lower.Contains("website", StringComparison.Ordinal);

        if (isSiteOrBrowserAction)
        {
            AddTools("browser_navigate", "browser_new_tab", "browser_find_elements", "browser_click_element", "browser_type_into_element", "browser_evaluate_js", "browser_list_tabs", "browser_launch_debug", "open_url", "click_ui_element");
        }
        else if (matchedGroups.Contains("web"))
        {
            AddTools("fetch_web_page", "web_search", "open_url");
        }

        if (lower.Contains("desktop", StringComparison.Ordinal) || lower.Contains("workspace", StringComparison.Ordinal)
            || lower.Contains("win+tab", StringComparison.Ordinal))
        {
            AddTools("press_hotkey");
        }

        var isMediaOnly = (lower.Contains("music", StringComparison.Ordinal) || lower.Contains("song", StringComparison.Ordinal)
            || lower is "pause" or "next" or "skip" or "prev" or "previous")
            && !lower.Contains("click", StringComparison.Ordinal) && !lower.Contains("button", StringComparison.Ordinal)
            && !lower.Contains("mouse", StringComparison.Ordinal);

        if (isMediaOnly)
        {
            AddTools("media_play_pause", "media_next_track", "media_prev_track", "spotify_search", "open_app", "switch_window", "click_ui_element", "take_screenshot");
        }
        else if (lower.Contains("click", StringComparison.Ordinal) || lower.Contains("button", StringComparison.Ordinal)
            || lower.Contains("play", StringComparison.Ordinal) || lower.Contains("pause", StringComparison.Ordinal)
            || lower.Contains("mouse", StringComparison.Ordinal) || lower.Contains("scroll", StringComparison.Ordinal)
            || lower.Contains("search bar", StringComparison.Ordinal) || lower.Contains("type ", StringComparison.Ordinal)
            || lower.Contains(" ui", StringComparison.Ordinal) || lower.Contains("spotify", StringComparison.Ordinal) || lower.Contains("find ", StringComparison.Ordinal))
        {
            AddTools("switch_window", "list_ui_elements", "click_ui_element", "browser_find_elements", "browser_click_element", "take_screenshot", "mouse_click", "type_into_active_window", "open_app", "list_windows", "media_play_pause", "spotify_search", "press_hotkey", "move_mouse");
        }

        if (lower.Contains("monitor", StringComparison.Ordinal) || lower.Contains("window", StringComparison.Ordinal)
            || lower.Contains("move ", StringComparison.Ordinal) || lower.Contains("snap ", StringComparison.Ordinal)
            || lower.Contains("close ", StringComparison.Ordinal) || lower.Contains("focus", StringComparison.Ordinal))
        {
            AddTools("close_app", "list_monitors", "list_windows", "switch_window", "press_hotkey", "run_powershell");
        }

        if (lower is "ss" || lower.Contains("screenshot", StringComparison.Ordinal) || lower.Contains("capture", StringComparison.Ordinal))
            AddTools("list_monitors", "list_windows", "switch_window", "open_path", "take_screenshot", "present_in_workspace");

        if (matchedGroups.Contains("files_docs"))
            AddTools("list_files", "read_file", "write_file", "open_path", "present_in_workspace", "run_powershell");

        if (lower.Contains("clipboard", StringComparison.Ordinal) || lower.Contains("paste", StringComparison.Ordinal))
            AddTools("get_clipboard", "set_clipboard");

        if (matchedGroups.Contains("system_media"))
            AddTools("get_system_summary", "get_clipboard", "set_clipboard", "list_monitors", "take_screenshot", "run_powershell");

        if (matchedGroups.Contains("apps_windows"))
            AddTools("open_app", "close_app", "list_windows", "switch_window", "press_hotkey", "type_into_active_window", "run_powershell");

        AddTools("ask_user");

        foreach (var mcpTool in registry.AllTools.Where(t => t.Name.StartsWith("mcp_", StringComparison.OrdinalIgnoreCase)))
        {
            if (!matchedGroups.Contains(mcpTool.Group))
                continue;
            var isDuplicateNative = orderedNames.Any(n =>
                registry.Find(n) is not null &&
                (mcpTool.Name.EndsWith("_" + n, StringComparison.OrdinalIgnoreCase) ||
                 (n.StartsWith("browser_", StringComparison.OrdinalIgnoreCase) && mcpTool.Name.EndsWith("_" + n["browser_".Length..], StringComparison.OrdinalIgnoreCase))));
            if (!isDuplicateNative)
                AddTools(mcpTool.Name);
        }

        if (lower.Contains("youtube", StringComparison.Ordinal) || lower.Contains("spotify", StringComparison.Ordinal))
            orderedNames.RemoveAll(n => string.Equals(n, "web_search", StringComparison.OrdinalIgnoreCase));

        var selected = orderedNames
            .Select(registry.Find)
            .Where(t => t is not null)
            .Take(8)
            .Select(t => new ToolDefinition(t!.Name, t.Description, t.Group, t.ParametersSchema, t.IsHighRisk))
            .ToList();

        return selected;
    }

    public static bool IsPureTextQuery(string userText)
    {
        var lower = StripBackendContext(userText).ToLowerInvariant();
        if (string.IsNullOrEmpty(lower))
            return false;

        var matchedAnyGroup = GroupKeywords.Values.Any(kws => kws.Any(kw => lower.Contains(kw, StringComparison.Ordinal)));
        if (matchedAnyGroup)
            return false;

        return (QaStarters.Any(s => lower.StartsWith(s, StringComparison.Ordinal)) || lower.Contains('?'))
            && !lower.Contains("my ", StringComparison.Ordinal)
            && !lower.Contains("this ", StringComparison.Ordinal);
    }

    public static bool ShouldUseCloud(string userText)
    {
        var clean = StripBackendContext(userText);
        var lower = clean.ToLowerInvariant();
        if (lower.Length > 120)
            return true;

        string[] cloudTriggers =
        [
            "research", "internet", "online", "web", "fetch", "retrieve",
            "look up", "find out", "learn about",
            " and ", " then ", ",", ";", " after ",
            "write ", "draft ", "summarize", "explain", "compare", "analyze", "report", "plan "
        ];
        return cloudTriggers.Any(m => lower.Contains(m, StringComparison.Ordinal)) || RequiresPlanning(clean) || IsPureTextQuery(clean);
    }
}
