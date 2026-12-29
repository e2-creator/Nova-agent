using Nova.Tools.Tools;
using System.Text.Json.Nodes;
using Nova.Tools.Native;
using Microsoft.Extensions.DependencyInjection;
using Nova.Core.Interfaces;
using Nova.Tools;
using Xunit;

namespace Nova.Tests;

public sealed class ToolRegistryTests
{
    [Fact]
    public void AddNovaTools_RegistersNativeAndShellTools()
    {
        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();

        var registry = sp.GetRequiredService<IToolRegistry>();
        Assert.NotNull(registry.Find("press_hotkey"));
        Assert.NotNull(registry.Find("ask_user"));
        Assert.NotNull(registry.Find("open_path"));
        Assert.NotNull(registry.Find("list_monitors"));
        Assert.NotNull(registry.Find("list_windows"));
        Assert.NotNull(registry.Find("take_screenshot"));

        var shell = registry.Find("run_powershell");
        Assert.NotNull(shell);
        Assert.True(shell.IsHighRisk);
    }

    [Fact]
    public async Task AddNovaTools_RegistersCloseAppTool_AndProtectsWindowsShell()
    {
        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();

        var registry = sp.GetRequiredService<IToolRegistry>();
        var closeApp = registry.Find("close_app");
        Assert.NotNull(closeApp);

        var shellResult = await closeApp.ExecuteAsync(new JsonObject { ["app_name"] = "explorer" });
        Assert.False(shellResult.Success);
        Assert.Contains("protected", shellResult.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AppResolver_ResolvesBuiltInAliases_AndProvidesSuggestionsOnUnknownApp()
    {
        Assert.True(AppResolver.TryGetBuiltInAlias("discord", out var discordAlias));
        Assert.Equal("Discord", discordAlias);

        Assert.True(AppResolver.TryGetBuiltInAlias("vs code", out var codeAlias));
        Assert.Equal("code", codeAlias);

        var suggestions = AppResolver.FindSuggestions("disc", ["Discord", "Display Settings", "Spotify"]);
        Assert.Contains("Discord", suggestions);
    }

    [Theory]
    [InlineData("win+ctrl+d", 3)]
    [InlineData("win+ctrl+left", 3)]
    [InlineData("win+ctrl+right", 3)]
    [InlineData("win+tab", 2)]
    public void PressHotkeyTool_ResolvesVirtualDesktopShortcuts(string hotkey, int expectedCount)
    {
        var ok = PressHotkeyTool.TryResolveHotkeySequence(hotkey, out var vks, out var unknown);
        Assert.True(ok, $"Failed on token: {unknown}");
        Assert.Equal(expectedCount, vks.Count);
    }

    [Fact]
    public void WebFetchTool_IsRegistered_AndStripsHtmlCleanly()
    {
        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();

        var registry = sp.GetRequiredService<IToolRegistry>();
        Assert.NotNull(registry.Find("fetch_web_page"));

        var html = "<html><head><style>body{color:red}</style><script>alert(1);</script></head><body><h1>Space &amp; Stars</h1><p>Mars is the fourth planet.</p></body></html>";
        var text = WebFetchTool.ExtractReadableText(html);
        Assert.Contains("Space & Stars", text);
        Assert.Contains("Mars is the fourth planet.", text);
        Assert.DoesNotContain("alert(1)", text);
        Assert.DoesNotContain("color:red", text);
    }

    [Fact]
    public void AddNovaTools_RegistersMouseAndUiAutomationTools()
    {
        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();

        var registry = sp.GetRequiredService<IToolRegistry>();
        Assert.NotNull(registry.Find("move_mouse"));
        Assert.NotNull(registry.Find("mouse_click"));
        Assert.NotNull(registry.Find("mouse_scroll"));
        Assert.NotNull(registry.Find("list_ui_elements"));
        Assert.NotNull(registry.Find("click_ui_element"));
    }

    [Fact]
    public void MouseClickTool_ResolveCoordinates_ConvertsWindowRelativeOffsets()
    {
        var (absX, absY) = MouseClickTool.ResolveCoordinates(120, 85, windowX: 1920, windowY: 100, relativeToWindow: true);
        Assert.Equal(2040, absX);
        Assert.Equal(185, absY);

        var (screenX, screenY) = MouseClickTool.ResolveCoordinates(500, 300, windowX: 1920, windowY: 100, relativeToWindow: false);
        Assert.Equal(500, screenX);
        Assert.Equal(300, screenY);
    }

    [Fact]
    public void TakeScreenshotTool_FormatWindowNotFoundError_ListsVisibleWindowsInsteadOfFallingBack()
    {
        var msg = TakeScreenshotTool.FormatWindowNotFoundError("Spotify", ["Visual Studio Code", "Discord"]);
        Assert.Contains("Spotify", msg);
        Assert.Contains("Visual Studio Code", msg);
        Assert.Contains("Discord", msg);
        Assert.Contains("instead of capturing unrelated desktop context", msg);
    }

    [Fact]
    public void MouseClickTool_IsWithinWindowBounds_RejectsOutOfBoundsClicks()
    {
        Assert.True(MouseClickTool.IsWithinWindowBounds(100, 100, winX: 100, winY: 100, winWidth: 800, winHeight: 600));
        Assert.True(MouseClickTool.IsWithinWindowBounds(899, 699, winX: 100, winY: 100, winWidth: 800, winHeight: 600));

        Assert.False(MouseClickTool.IsWithinWindowBounds(99, 100, winX: 100, winY: 100, winWidth: 800, winHeight: 600));
        Assert.False(MouseClickTool.IsWithinWindowBounds(900, 300, winX: 100, winY: 100, winWidth: 800, winHeight: 600));
        Assert.False(MouseClickTool.IsWithinWindowBounds(200, 700, winX: 100, winY: 100, winWidth: 800, winHeight: 600));
        Assert.False(MouseClickTool.IsWithinWindowBounds(100, 100, winX: 100, winY: 100, winWidth: 0, winHeight: 600));
    }

    [Theory]
    [InlineData("MSEdgeHTM", "Microsoft Edge", "msedge.exe", true)]
    [InlineData("ChromeHTML", "Google Chrome", "chrome.exe", true)]
    [InlineData("BraveHTML", "Brave", "brave.exe", true)]
    [InlineData("FirefoxURL-308046B0AF4A39CB", "Mozilla Firefox", "firefox.exe", false)]
    public void BrowserCdpHelper_MapsProgIdsAccurately(string progId, string expectedName, string expectedExe, bool expectedCdp)
    {
        var (name, exe, cdp) = BrowserCdpHelper.MapProgIdToBrowser(progId);
        Assert.Equal(expectedName, name);
        Assert.Equal(expectedExe, exe);
        Assert.Equal(expectedCdp, cdp);
    }

    [Fact]
    public void AddNovaTools_RegistersNativeBrowserAndMediaClipboardTools()
    {
        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();

        var registry = sp.GetRequiredService<IToolRegistry>();
        string[] expected =
        [
            "browser_detect_default", "browser_list_tabs", "browser_new_tab",
            "browser_switch_tab", "browser_close_tab", "browser_navigate",
            "browser_get_page_text", "browser_click_element", "browser_type_into_element",
            "browser_evaluate_js", "media_play_pause", "media_next_track",
            "media_prev_track", "spotify_search", "get_clipboard", "set_clipboard"
        ];
        foreach (var name in expected)
            Assert.NotNull(registry.Find(name));
    }

    [Fact]
    public void TypeIntoActiveWindowTool_SplitsNewlinesForEnterKeystrokes()
    {
        var lines = TypeIntoActiveWindowTool.SplitLinesForTyping("hello\r\nworld\n!");
        Assert.Equal(["hello", "world", "!"], lines);
    }

    [Fact]
    public void MouseClickTool_SelectEffectiveBounds_UsesDwmExtendedBoundsWhenValid()
    {
        var dwm = MouseClickTool.SelectEffectiveBounds(0, (108, 50, 908, 650), (100, 50, 916, 658));
        Assert.Equal((108, 50, 908, 650), dwm);

        var fallback = MouseClickTool.SelectEffectiveBounds(-1, (0, 0, 0, 0), (100, 50, 916, 658));
        Assert.Equal((100, 50, 916, 658), fallback);
    }

    [Fact]
    public void ToolSelector_KeepsNonOverlappingPriorityForMediaVsResearchVsTabs()
    {
        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<IToolRegistry>();

        Assert.NotNull(registry.Find("browser_launch_debug"));

        var musicTools = Nova.Core.Planning.ToolSelector.SelectTools("play some music", registry);
        Assert.Equal("media_play_pause", musicTools[0].Name);

        var researchTools = Nova.Core.Planning.ToolSelector.SelectTools("research space", registry);
        Assert.Contains(researchTools, t => t.Name == "fetch_web_page");
        Assert.DoesNotContain(researchTools, t => t.Name == "browser_list_tabs");

        var tabTools = Nova.Core.Planning.ToolSelector.SelectTools("list my open browser tabs", registry);
        Assert.Contains(tabTools, t => t.Name == "browser_list_tabs");
        Assert.Contains(tabTools, t => t.Name == "browser_launch_debug");
    }

    [Fact]
    public void ToolSelector_PrioritizesBrowserAndUiAutomationOverScreenshotsAndGoogleSearch()
    {
        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<IToolRegistry>();

        Assert.NotNull(registry.Find("browser_find_elements"));

        var ytTools = Nova.Core.Planning.ToolSelector.SelectTools("play a video about space on youtube", registry);
        Assert.Contains(ytTools, t => t.Name == "browser_navigate");
        Assert.Contains(ytTools, t => t.Name == "browser_click_element");
        Assert.DoesNotContain(ytTools, t => t.Name == "web_search");

        var findTools = Nova.Core.Planning.ToolSelector.SelectTools("find the search button in discord", registry);
        var listUiIdx = findTools.ToList().FindIndex(t => t.Name == "list_ui_elements");
        var clickUiIdx = findTools.ToList().FindIndex(t => t.Name == "click_ui_element");
        var shotIdx = findTools.ToList().FindIndex(t => t.Name == "take_screenshot");
        Assert.True(listUiIdx >= 0 && clickUiIdx >= 0);
        Assert.True(shotIdx == -1 || (listUiIdx < shotIdx && clickUiIdx < shotIdx));
    }

    [Fact]
    public void BrowserCdpHelper_FiltersFirefoxTabItemsAndParsesTabIndex()
    {
        var elements = new List<UiElementSnapshot>
        {
            new("YouTube", "TabItem", "", 100, 20, 180, 32, false),
            new("GitHub", "TabItem", "", 290, 20, 180, 32, false),
            new("Open a new tab", "TabItem", "", 480, 20, 32, 32, false),
            new("New Tab", "Button", "", 510, 20, 32, 32, false),
            new("Search with Google", "Edit", "", 400, 60, 500, 30, false)
        };

        var tabs = BrowserCdpHelper.FilterTabElements(elements);
        Assert.Equal(2, tabs.Count);
        Assert.Equal("YouTube", tabs[0].Name);
        Assert.Equal("GitHub", tabs[1].Name);

        Assert.True(BrowserCdpHelper.TryParseTabIndex("2", out var idx1) && idx1 == 2);
        Assert.True(BrowserCdpHelper.TryParseTabIndex("Tab 1", out var idx2) && idx2 == 1);
        Assert.False(BrowserCdpHelper.TryParseTabIndex("YouTube", out _));
    }

    [Fact]
    public void AppResolver_ResolvesWhatsAppAndDiscordAliases()
    {
        Assert.True(AppResolver.TryGetBuiltInAlias("whatsapp", out var wa));
        Assert.Equal("WhatsApp", wa);

        Assert.True(AppResolver.TryGetBuiltInAlias("discord", out var dc));
        Assert.Equal("Discord", dc);

        var waTarget = AppResolver.ResolveMessagingTarget("whatsapp");
        Assert.True(waTarget.Found);

        var dcTarget = AppResolver.ResolveMessagingTarget("discord");
        Assert.True(dcTarget.Found);
    }

    [Fact]
    public void AddNovaTools_RegistersWhatsAppAndDiscordMessagingTools()
    {
        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();

        var registry = sp.GetRequiredService<IToolRegistry>();
        Assert.NotNull(registry.Find("messaging_open_chat"));
        Assert.NotNull(registry.Find("messaging_read_recent"));
        Assert.NotNull(registry.Find("messaging_send_message"));
        Assert.NotNull(registry.Find("ask_user"));
    }
}
