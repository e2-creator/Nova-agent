using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Tools.Native;

namespace Nova.Tools.Tools;

public static class BrowserCdpHelper
{
    private const string CdpBase = "http://127.0.0.1:9222";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    private static readonly HashSet<string> ChromeTabButtons = new(StringComparer.OrdinalIgnoreCase)
    {
        "New Tab", "Open a new tab", "List all tabs", "Close", "Close tab", "Tab actions"
    };

    public static (string Name, string Executable, bool SupportsCdp) MapProgIdToBrowser(string? progId)
    {
        var key = (progId ?? string.Empty).Trim().ToLowerInvariant();
        if (key.StartsWith("msedgehtm", StringComparison.Ordinal))
            return ("Microsoft Edge", "msedge.exe", true);
        if (key.StartsWith("chromehtml", StringComparison.Ordinal))
            return ("Google Chrome", "chrome.exe", true);
        if (key.StartsWith("bravehtml", StringComparison.Ordinal))
            return ("Brave", "brave.exe", true);
        if (key.StartsWith("operastable", StringComparison.Ordinal))
            return ("Opera", "opera.exe", true);
        if (key.StartsWith("vivaldihtm", StringComparison.Ordinal))
            return ("Vivaldi", "vivaldi.exe", true);
        if (key.StartsWith("firefoxurl", StringComparison.Ordinal))
            return ("Mozilla Firefox", "firefox.exe", false);

        return (string.IsNullOrWhiteSpace(progId) ? "System Default Browser" : progId.Trim(), string.Empty, false);
    }

    public static (string Name, string Executable, bool SupportsCdp) DetectDefaultBrowser()
    {
        if (!OperatingSystem.IsWindows())
            return ("System Default Browser", string.Empty, false);

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            var progId = key?.GetValue("ProgId")?.ToString();
            return MapProgIdToBrowser(progId);
        }
        catch
        {
            return ("System Default Browser", string.Empty, false);
        }
    }

    public static void OpenInDefaultBrowser(string url)
    {
        var target = url.Trim();
        if (!target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            target = "https://" + target;
        }
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    internal static WindowPlacementInfo? FindActiveBrowserWindow()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        var (name, _, _) = DetectDefaultBrowser();
        var shortName = name.Contains("Firefox", StringComparison.OrdinalIgnoreCase) ? "Firefox"
            : name.Contains("Edge", StringComparison.OrdinalIgnoreCase) ? "Edge"
            : name.Contains("Chrome", StringComparison.OrdinalIgnoreCase) ? "Chrome"
            : name.Contains("Brave", StringComparison.OrdinalIgnoreCase) ? "Brave"
            : name.Contains("Opera", StringComparison.OrdinalIgnoreCase) ? "Opera"
            : name.Contains("Vivaldi", StringComparison.OrdinalIgnoreCase) ? "Vivaldi"
            : string.Empty;

        var windows = Win32Interop.ListVisibleWindowsDetailed();
        if (!string.IsNullOrEmpty(shortName))
        {
            var matched = windows
                .Where(w => w.Title.Contains(shortName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(w => w.IsForeground)
                .FirstOrDefault();
            if (matched is not null)
                return matched;
        }

        string[] knownBrowsers = ["Firefox", "Chrome", "Edge", "Brave", "Opera", "Vivaldi"];
        return windows
            .Where(w => knownBrowsers.Any(b => w.Title.Contains(b, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(w => w.IsForeground)
            .FirstOrDefault();
    }

    public static List<UiElementSnapshot> FilterTabElements(IEnumerable<UiElementSnapshot> elements) =>
        elements
            .Where(e => string.Equals(e.ControlType, "TabItem", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(e.Name)
                        && !ChromeTabButtons.Contains(e.Name.Trim()))
            .ToList();

    public static bool TryParseTabIndex(string? tabId, out int oneBasedIndex)
    {
        oneBasedIndex = 0;
        if (string.IsNullOrWhiteSpace(tabId))
            return false;

        var clean = tabId.Trim();
        if (clean.StartsWith("tab", StringComparison.OrdinalIgnoreCase))
            clean = clean[3..].Trim();
        return int.TryParse(clean, out oneBasedIndex) && oneBasedIndex > 0;
    }

    public static async Task<List<JsonObject>> GetTabsAsync(CancellationToken ct)
    {
        var json = await Http.GetStringAsync($"{CdpBase}/json/list", ct).ConfigureAwait(false);
        var arr = JsonNode.Parse(json)?.AsArray() ?? [];
        return arr
            .OfType<JsonObject>()
            .Where(t => string.Equals(t["type"]?.ToString(), "page", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public static async Task<JsonNode?> SendCdpAsync(string wsUrl, string method, JsonObject? @params, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(wsUrl), ct).ConfigureAwait(false);

        var req = new JsonObject
        {
            ["id"] = 1,
            ["method"] = method,
            ["params"] = @params ?? new JsonObject()
        };
        var bytes = Encoding.UTF8.GetBytes(req.ToJsonString());
        await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);

        var buffer = new byte[65536];
        var ms = new MemoryStream();
        while (true)
        {
            ms.SetLength(0);
            WebSocketReceiveResult res;
            do
            {
                res = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (res.MessageType == WebSocketMessageType.Close)
                    throw new IOException("CDP WebSocket closed.");
                ms.Write(buffer, 0, res.Count);
            }
            while (!res.EndOfMessage);

            var msg = JsonNode.Parse(ms.ToArray());
            if (msg?["id"]?.GetValue<int>() == 1)
            {
                if (msg["error"] is JsonObject err)
                    throw new InvalidOperationException(err["message"]?.ToString() ?? "CDP error");
                return msg["result"];
            }
        }
    }

    public static async Task<JsonNode?> EvaluateActiveTabAsync(string expression, CancellationToken ct)
    {
        var tabs = await GetTabsAsync(ct).ConfigureAwait(false);
        if (tabs.Count == 0)
            throw new InvalidOperationException("No open CDP page tabs found.");

        var wsUrl = tabs[0]["webSocketDebuggerUrl"]?.ToString()
            ?? throw new InvalidOperationException("Active tab has no WebSocket debugger URL.");

        var result = await SendCdpAsync(
            wsUrl,
            "Runtime.evaluate",
            new JsonObject { ["expression"] = expression, ["returnByValue"] = true },
            ct).ConfigureAwait(false);

        return result?["result"]?["value"];
    }

    public static ToolResult CdpUnavailableResult(Exception ex)
    {
        var (name, _, supportsCdp) = DetectDefaultBrowser();
        if (!supportsCdp)
        {
            return new ToolResult(
                false,
                $"{name} does not use Chromium CDP ({ex.Message}). Use browser_list_tabs, browser_switch_tab, browser_new_tab, browser_close_tab, browser_navigate, browser_find_elements, or browser_click_element directly (native UI Automation fallback), or open_url/web_search.",
                "Native UIA mode");
        }

        return new ToolResult(
            false,
            $"CDP is not active on 127.0.0.1:9222 ({ex.Message}). Use open_url/web_search for simple navigation, or call browser_launch_debug to launch your default browser with remote debugging enabled.",
            "CDP unavailable");
    }
}

public sealed class BrowserDetectDefaultTool : ITool
{
    public string Name => "browser_detect_default";
    public string Description => "Detect the user's Windows default browser from Registry UserChoice.";
    public string Group => "web";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new() { ["type"] = "object", ["properties"] = new JsonObject() };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var (name, exe, cdp) = BrowserCdpHelper.DetectDefaultBrowser();
        return Task.FromResult(new ToolResult(true, $"Default browser: {name} (exe={exe}, cdp_supported={cdp}, native_uia_supported=True)", name));
    }
}

public sealed class BrowserListTabsTool : ITool
{
    public string Name => "browser_list_tabs";
    public string Description => "List open tabs in the default browser (via CDP on Chromium or native Windows UI Automation on Firefox/other browsers).";
    public string Group => "web";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new() { ["type"] = "object", ["properties"] = new JsonObject() };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        try
        {
            var tabs = await BrowserCdpHelper.GetTabsAsync(ct).ConfigureAwait(false);
            if (tabs.Count == 0)
                return new ToolResult(true, "No open browser tabs.", "0 tabs");
            var lines = tabs.Select((t, i) => $"{i + 1}. [{t["id"]}] {t["title"]} — {t["url"]}");
            return new ToolResult(true, string.Join(Environment.NewLine, lines), $"{tabs.Count} tab(s)");
        }
        catch (Exception ex)
        {
            var win = BrowserCdpHelper.FindActiveBrowserWindow();
            if (win is not null && win.Handle != nint.Zero)
            {
                var elements = UiAutomationInterop.ListElements(win.Handle, filter: null, maxResults: 120);
                var uiTabs = BrowserCdpHelper.FilterTabElements(elements);
                if (uiTabs.Count > 0)
                {
                    var lines = uiTabs.Select((t, i) => $"{i + 1}. [Tab {i + 1}] {t.Name}");
                    return new ToolResult(
                        true,
                        $"Open tabs in '{win.Title}':\n{string.Join(Environment.NewLine, lines)}",
                        $"{uiTabs.Count} tab(s)");
                }
                return new ToolResult(true, $"Active browser window: '{win.Title}' (tab items were not exposed; use switch_window or take_screenshot(window_title='{win.Title}') if needed).", "1 browser window");
            }

            return BrowserCdpHelper.CdpUnavailableResult(ex);
        }
    }
}

public sealed class BrowserNewTabTool : ITool
{
    public string Name => "browser_new_tab";
    public string Description => "Open a new tab at a URL in the default browser (uses CDP when available, or default browser fallback).";
    public string Group => "web";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["url"] = new JsonObject { ["type"] = "string", ["description"] = "URL to open." } },
        ["required"] = new JsonArray("url")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var url = arguments["url"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(url))
            return new ToolResult(false, "Missing url.", "Missing url");

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var json = await http.GetStringAsync($"http://127.0.0.1:9222/json/new?{Uri.EscapeDataString(url)}", ct).ConfigureAwait(false);
            var tab = JsonNode.Parse(json);
            return new ToolResult(true, $"Opened new tab [{tab?["id"]}] at {url}.", $"New tab: {url}");
        }
        catch
        {
            BrowserCdpHelper.OpenInDefaultBrowser(url);
            return new ToolResult(true, $"Opened '{url}' in a new tab in your Windows default browser.", $"Opened {url}");
        }
    }
}

public sealed class BrowserSwitchTabTool : ITool
{
    public string Name => "browser_switch_tab";
    public string Description => "Activate a specific browser tab by tab_id, 1-based tab number (e.g. '2'), or tab title substring.";
    public string Group => "web";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["tab_id"] = new JsonObject { ["type"] = "string", ["description"] = "CDP tab ID, 1-based tab index, or tab title substring." } },
        ["required"] = new JsonArray("tab_id")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var tabId = arguments["tab_id"]?.ToString()?.Trim() ?? string.Empty;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            await http.GetStringAsync($"http://127.0.0.1:9222/json/activate/{Uri.EscapeDataString(tabId)}", ct).ConfigureAwait(false);
            return new ToolResult(true, $"Switched to tab {tabId}.", $"Tab {tabId}");
        }
        catch (Exception ex)
        {
            var win = BrowserCdpHelper.FindActiveBrowserWindow();
            if (win is not null && win.Handle != nint.Zero)
            {
                Win32Interop.EnsureForegroundWindow(win.Handle);
                var uiTabs = BrowserCdpHelper.FilterTabElements(UiAutomationInterop.ListElements(win.Handle, maxResults: 120));
                UiElementSnapshot? target = null;
                if (BrowserCdpHelper.TryParseTabIndex(tabId, out var idx) && idx <= uiTabs.Count)
                    target = uiTabs[idx - 1];
                else
                    target = uiTabs.FirstOrDefault(t => t.Name.Contains(tabId, StringComparison.OrdinalIgnoreCase));

                if (target is not null)
                {
                    Win32Interop.MouseClick(target.CenterX, target.CenterY);
                    return new ToolResult(true, $"Switched to tab '{target.Name}' in '{win.Title}'.", $"Tab: {target.Name}");
                }
                return new ToolResult(false, $"Could not find tab '{tabId}' in '{win.Title}'.", "Tab not found");
            }
            return BrowserCdpHelper.CdpUnavailableResult(ex);
        }
    }
}

public sealed class BrowserCloseTabTool : ITool
{
    public string Name => "browser_close_tab";
    public string Description => "Close a browser tab by tab_id, 1-based tab number, or tab title (closes active tab if omitted).";
    public string Group => "web";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["tab_id"] = new JsonObject { ["type"] = "string", ["description"] = "CDP tab ID, 1-based index, or title." } }
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var tabId = arguments["tab_id"]?.ToString()?.Trim() ?? string.Empty;
        try
        {
            if (string.IsNullOrEmpty(tabId))
                throw new InvalidOperationException("No CDP tab_id specified.");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            await http.GetStringAsync($"http://127.0.0.1:9222/json/close/{Uri.EscapeDataString(tabId)}", ct).ConfigureAwait(false);
            return new ToolResult(true, $"Closed tab {tabId}.", $"Closed {tabId}");
        }
        catch (Exception ex)
        {
            var win = BrowserCdpHelper.FindActiveBrowserWindow();
            if (win is not null && win.Handle != nint.Zero)
            {
                if (!Win32Interop.EnsureForegroundWindow(win.Handle))
                    return new ToolResult(false, $"Could not focus '{win.Title}' to close tab.", "Focus failed");

                if (!string.IsNullOrEmpty(tabId))
                {
                    var uiTabs = BrowserCdpHelper.FilterTabElements(UiAutomationInterop.ListElements(win.Handle, maxResults: 120));
                    var target = BrowserCdpHelper.TryParseTabIndex(tabId, out var idx) && idx <= uiTabs.Count
                        ? uiTabs[idx - 1]
                        : uiTabs.FirstOrDefault(t => t.Name.Contains(tabId, StringComparison.OrdinalIgnoreCase));
                    if (target is not null)
                    {
                        Win32Interop.MouseClick(target.CenterX, target.CenterY);
                        await Task.Delay(100, ct).ConfigureAwait(false);
                    }
                }

                Win32Interop.SendHotkey([0x11, (ushort)'W']); // Ctrl+W
                return new ToolResult(true, $"Closed tab in '{win.Title}'.", "Closed tab");
            }
            return BrowserCdpHelper.CdpUnavailableResult(ex);
        }
    }
}

public sealed class BrowserNavigateTool : ITool
{
    public string Name => "browser_navigate";
    public string Description => "Navigate the active browser tab to a URL (uses CDP, or focuses the running browser and types into the address bar, or opens in default browser).";
    public string Group => "web";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["url"] = new JsonObject { ["type"] = "string", ["description"] = "Destination URL." } },
        ["required"] = new JsonArray("url")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var url = arguments["url"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(url))
            return new ToolResult(false, "Missing url.", "Missing url");

        try
        {
            var tabs = await BrowserCdpHelper.GetTabsAsync(ct).ConfigureAwait(false);
            if (tabs.Count == 0)
                throw new InvalidOperationException("No open CDP tabs.");
            var wsUrl = tabs[0]["webSocketDebuggerUrl"]!.ToString();
            await BrowserCdpHelper.SendCdpAsync(wsUrl, "Page.navigate", new JsonObject { ["url"] = url }, ct).ConfigureAwait(false);
            return new ToolResult(true, $"Navigated active tab to {url}.", $"Navigated: {url}");
        }
        catch
        {
            var win = BrowserCdpHelper.FindActiveBrowserWindow();
            if (win is not null && win.Handle != nint.Zero && Win32Interop.EnsureForegroundWindow(win.Handle))
            {
                Win32Interop.SendHotkey([0x11, (ushort)'L']); // Ctrl+L
                await Task.Delay(80, ct).ConfigureAwait(false);
                Win32Interop.TypeUnicodeText(url);
                await Task.Delay(40, ct).ConfigureAwait(false);
                Win32Interop.SendHotkey([0x0D]); // Enter
                return new ToolResult(true, $"Navigated '{win.Title}' to {url}.", $"Navigated: {url}");
            }

            BrowserCdpHelper.OpenInDefaultBrowser(url);
            return new ToolResult(true, $"Opened '{url}' in your Windows default browser.", $"Opened {url}");
        }
    }
}

public sealed class BrowserGetPageTextTool : ITool
{
    public string Name => "browser_get_page_text";
    public string Description => "Extract readable text from the active browser tab via CDP.";
    public string Group => "web";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new() { ["type"] = "object", ["properties"] = new JsonObject() };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        try
        {
            var val = await BrowserCdpHelper.EvaluateActiveTabAsync("document.body ? document.body.innerText.slice(0, 6000) : ''", ct).ConfigureAwait(false);
            var text = val?.ToString() ?? string.Empty;
            return new ToolResult(true, text, $"Read {text.Length} chars");
        }
        catch (Exception ex)
        {
            return BrowserCdpHelper.CdpUnavailableResult(ex);
        }
    }
}

public sealed class BrowserClickElementTool : ITool
{
    public string Name => "browser_click_element";
    public string Description => "Click a link, button, or element in the active browser tab (via CDP or Windows UI Automation fallback for Firefox).";
    public string Group => "web";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["selector_or_text"] = new JsonObject { ["type"] = "string", ["description"] = "CSS selector or visible button/link text." } },
        ["required"] = new JsonArray("selector_or_text")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var query = arguments["selector_or_text"]?.ToString()?.Trim() ?? string.Empty;
        try
        {
            var escaped = JsonSerializer.Serialize(query);
            var js = $"(() => {{ const q = {escaped}; let el = null; try {{ el = document.querySelector(q); }} catch {{}} if (!el) {{ el = Array.from(document.querySelectorAll('a,button,[role=\"button\"],input')).find(e => ((e.innerText || e.getAttribute('aria-label') || e.value || '').toLowerCase().includes(q.toLowerCase()))); }} if (!el) return 'NOT_FOUND'; el.click(); return 'CLICKED'; }})()";
            var res = (await BrowserCdpHelper.EvaluateActiveTabAsync(js, ct).ConfigureAwait(false))?.ToString();
            return res == "CLICKED"
                ? new ToolResult(true, $"Clicked '{query}' in active tab.", $"Clicked '{query}'")
                : new ToolResult(false, $"Element '{query}' not found on page.", "Element not found");
        }
        catch (Exception ex)
        {
            var win = BrowserCdpHelper.FindActiveBrowserWindow();
            if (win is not null && win.Handle != nint.Zero && Win32Interop.EnsureForegroundWindow(win.Handle))
            {
                var (ok, msg, _, _) = UiAutomationInterop.ClickElement(win.Handle, query);
                if (ok)
                    return new ToolResult(true, msg, $"Clicked '{query}'");
                return new ToolResult(false, $"Could not find '{query}' via UI Automation in '{win.Title}'. Try browser_find_elements or take_screenshot(window_title='{win.Title}').", "Element not found");
            }
            return BrowserCdpHelper.CdpUnavailableResult(ex);
        }
    }
}

public sealed class BrowserTypeIntoElementTool : ITool
{
    public string Name => "browser_type_into_element";
    public string Description => "Type text into an input element by CSS selector in the active tab via CDP.";
    public string Group => "web";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["selector"] = new JsonObject { ["type"] = "string", ["description"] = "CSS selector of input element." },
            ["text"] = new JsonObject { ["type"] = "string", ["description"] = "Text to enter." },
            ["press_enter"] = new JsonObject { ["type"] = "boolean", ["description"] = "Submit form after typing." }
        },
        ["required"] = new JsonArray("selector", "text")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var selector = arguments["selector"]?.ToString()?.Trim() ?? string.Empty;
        var text = arguments["text"]?.ToString() ?? string.Empty;
        var pressEnter = arguments["press_enter"]?.GetValue<bool>() ?? false;
        try
        {
            var selJson = JsonSerializer.Serialize(selector);
            var txtJson = JsonSerializer.Serialize(text);
            var enterStr = pressEnter ? "true" : "false";
            var js = $"(() => {{ const el = document.querySelector({selJson}); if (!el) return 'NOT_FOUND'; el.focus(); el.value = {txtJson}; el.dispatchEvent(new Event('input', {{ bubbles: true }})); if ({enterStr} && el.form) el.form.submit(); return 'TYPED'; }})()";
            var res = (await BrowserCdpHelper.EvaluateActiveTabAsync(js, ct).ConfigureAwait(false))?.ToString();
            return res == "TYPED"
                ? new ToolResult(true, $"Typed into '{selector}'.", $"Typed into {selector}")
                : new ToolResult(false, $"Selector '{selector}' not found.", "Selector not found");
        }
        catch (Exception ex)
        {
            return BrowserCdpHelper.CdpUnavailableResult(ex);
        }
    }
}

public sealed class BrowserEvaluateJsTool : ITool
{
    public string Name => "browser_evaluate_js";
    public string Description => "Evaluate JavaScript in the active browser tab via CDP and return its value.";
    public string Group => "web";
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["script"] = new JsonObject { ["type"] = "string", ["description"] = "JavaScript expression to evaluate." } },
        ["required"] = new JsonArray("script")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var script = arguments["script"]?.ToString() ?? string.Empty;
        try
        {
            var res = await BrowserCdpHelper.EvaluateActiveTabAsync(script, ct).ConfigureAwait(false);
            var outText = res?.ToJsonString() ?? "null";
            return new ToolResult(true, outText, "Evaluated JS");
        }
        catch (Exception ex)
        {
            return BrowserCdpHelper.CdpUnavailableResult(ex);
        }
    }
}

public sealed class BrowserLaunchDebugTool : ITool
{
    public string Name => "browser_launch_debug";
    public string Description => "Launch the Windows default browser with --remote-debugging-port=9222 for Chromium CDP, or focus Firefox in native UI Automation mode.";
    public string Group => "web";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["url"] = new JsonObject { ["type"] = "string", ["description"] = "Optional initial URL to open." }
        }
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return new ToolResult(false, "Browser debug launch requires Windows.", "Windows-only");

        var (name, exe, supportsCdp) = BrowserCdpHelper.DetectDefaultBrowser();
        var url = arguments["url"]?.ToString()?.Trim();

        if (!supportsCdp || string.IsNullOrEmpty(exe))
        {
            var win = BrowserCdpHelper.FindActiveBrowserWindow();
            if (win is not null && win.Handle != nint.Zero)
                Win32Interop.EnsureForegroundWindow(win.Handle);
            if (!string.IsNullOrEmpty(url))
                BrowserCdpHelper.OpenInDefaultBrowser(url);
            return new ToolResult(true, $"{name} is ready in native UI Automation mode (use browser_list_tabs, browser_switch_tab, browser_find_elements, browser_click_element, browser_navigate).", $"{name} (UIA mode)");
        }

        var profileDir = Path.Combine(Path.GetTempPath(), "NovaBrowserDebugProfile");
        Directory.CreateDirectory(profileDir);

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = true
        };
        var args = $"--remote-debugging-port=9222 --user-data-dir=\"{profileDir}\"";
        if (!string.IsNullOrEmpty(url))
            args += $" \"{url}\"";
        psi.Arguments = args;

        Process.Start(psi);
        await Task.Delay(900, ct).ConfigureAwait(false);
        return new ToolResult(true, $"Launched {name} with CDP enabled on port 9222.", $"Launched {name} (CDP)");
    }
}

public sealed class BrowserFindElementsTool : ITool
{
    public string Name => "browser_find_elements";
    public string Description => "Search the active browser tab for interactive elements (links, buttons, inputs, videos) matching a query, using CDP or UI Automation fallback for Firefox.";
    public string Group => "web";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["query"] = new JsonObject { ["type"] = "string", ["description"] = "Optional text/aria-label/placeholder substring to filter elements." },
            ["max_results"] = new JsonObject { ["type"] = "integer", ["description"] = "Maximum elements to return (default 25)." }
        }
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var query = arguments["query"]?.ToString()?.Trim() ?? string.Empty;
        var maxResults = Math.Clamp(arguments["max_results"]?.GetValue<int>() ?? 25, 1, 50);

        try
        {
            var qJson = JsonSerializer.Serialize(query.ToLowerInvariant());
            var js = $"(() => {{ const q = {qJson}; const els = Array.from(document.querySelectorAll('a,button,input,select,textarea,[role=\"button\"],[role=\"link\"],ytd-video-renderer a#video-title')); const out = []; for (const el of els) {{ const text = (el.innerText || el.getAttribute('aria-label') || el.placeholder || el.value || el.title || '').trim().replace(/\\s+/g, ' ').slice(0, 80); const id = el.id ? '#' + el.id : ''; const name = el.getAttribute('name') ? '[name=\"' + el.getAttribute('name') + '\"]' : ''; const sel = id || (el.tagName.toLowerCase() + name); if (q && !text.toLowerCase().includes(q) && !sel.toLowerCase().includes(q)) continue; if (!text && !id) continue; out.push({{ tag: el.tagName.toLowerCase(), text, selector: sel }}); if (out.length >= {maxResults}) break; }} return JSON.stringify(out); }})()";
            var val = await BrowserCdpHelper.EvaluateActiveTabAsync(js, ct).ConfigureAwait(false);
            return new ToolResult(true, val?.ToString() ?? "[]", "Found DOM elements");
        }
        catch (Exception ex)
        {
            var win = BrowserCdpHelper.FindActiveBrowserWindow();
            if (win is not null && win.Handle != nint.Zero)
            {
                var els = UiAutomationInterop.ListElements(win.Handle, string.IsNullOrEmpty(query) ? null : query, maxResults);
                var payload = els.Select(e => new { tag = e.ControlType, text = e.Name, selector = e.Name, x = e.CenterX, y = e.CenterY });
                return new ToolResult(true, JsonSerializer.Serialize(payload), $"Found {els.Count} UIA elements");
            }
            return BrowserCdpHelper.CdpUnavailableResult(ex);
        }
    }
}
