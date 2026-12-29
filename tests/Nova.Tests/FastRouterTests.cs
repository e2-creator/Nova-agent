using Microsoft.Extensions.DependencyInjection;
using Nova.Core.Interfaces;
using Nova.Tools;
using Nova.Core.Planning;
using Xunit;

namespace Nova.Tests;

public sealed class FastRouterTests
{
    [Theory]
    [InlineData("hi", "Hey! How can I help?")]
    [InlineData("Thanks!", "You're welcome!")]
    public void MatchFastReply_MatchesGreetings(string input, string expected)
    {
        Assert.Equal(expected, FastRouter.MatchFastReply(input));
    }

    [Fact]
    public void MatchFastCommand_RoutesSingleStepAndSkipsMultiStep()
    {
        var single = FastRouter.MatchFastCommand("open notepad");
        Assert.NotNull(single);
        Assert.Equal("open_app", single.ToolName);

        var folder = FastRouter.MatchFastCommand("open downloads");
        Assert.NotNull(folder);
        Assert.Equal("open_path", folder.ToolName);

        var list = FastRouter.MatchFastCommand("list downloads");
        Assert.NotNull(list);
        Assert.Equal("list_files", list.ToolName);

        var ip = FastRouter.MatchFastCommand("my ip");
        Assert.NotNull(ip);
        Assert.Equal("run_powershell", ip.ToolName);

        var multi = FastRouter.MatchFastCommand("open downloads and take a screenshot");
        Assert.Null(multi);
    }

    [Fact]
    public void MatchFastMacro_RoutesTargetedScreenshotsWithoutLlm()
    {
        var folderMacro = FastRouter.MatchFastMacro("open downloads and take a screenshot");
        Assert.NotNull(folderMacro);
        Assert.Equal(2, folderMacro.Count);
        Assert.Equal("open_path", folderMacro[0].ToolName);
        Assert.Equal("take_screenshot", folderMacro[1].ToolName);

        var appMacro = FastRouter.MatchFastMacro("screenshot notepad");
        Assert.NotNull(appMacro);
        Assert.Single(appMacro);
        Assert.Equal("take_screenshot", appMacro[0].ToolName);
        Assert.Equal("notepad", appMacro[0].Arguments["window_title"]?.ToString());

        var monitorMacro = FastRouter.MatchFastMacro("screenshot monitor 2");
        Assert.NotNull(monitorMacro);
        Assert.Single(monitorMacro);
        Assert.Equal(2, monitorMacro[0].Arguments["monitor_index"]?.GetValue<int>());
    }

    [Fact]
    public void MatchPrecheckClarification_DetectsBareOpen()
    {
        var check = FastRouter.MatchPrecheckClarification("open");
        Assert.NotNull(check);
        Assert.Equal("missing_app", check.Kind);
        Assert.Contains("Downloads", check.Options);
    }

    [Theory]
    [InlineData("check my ip", false)]
    [InlineData("list downloads", false)]
    [InlineData("open downloads, focus it, and take a screenshot", true)]
    [InlineData("first check disk space then clean up old temp files", true)]
    public void ToolSelector_RequiresPlanning_OnlyForMultiStepOrLongTasks(string input, bool expected)
    {
        Assert.Equal(expected, ToolSelector.RequiresPlanning(input));
    }

    [Fact]
    public void MatchFastMacro_And_FastCommand_CoverCloseKillAndPortChecks()
    {
        var closeCmd = FastRouter.MatchFastCommand("close discord");
        Assert.NotNull(closeCmd);
        Assert.Equal("close_app", closeCmd.ToolName);
        Assert.Equal("discord", closeCmd.Arguments["app_name"]?.ToString());

        var portCmd = FastRouter.MatchFastCommand("check port 8080");
        Assert.NotNull(portCmd);
        Assert.Equal("run_powershell", portCmd.ToolName);
        Assert.Contains("8080", portCmd.Arguments["command"]?.ToString());

        var killCmd = FastRouter.MatchFastCommand("kill notepad");
        Assert.NotNull(killCmd);
        Assert.Equal("run_powershell", killCmd.ToolName);
        Assert.Contains("Stop-Process", killCmd.Arguments["command"]?.ToString());
    }

    [Fact]
    public void MatchFastCommand_And_ToolSelector_RouteResearchToDefaultBrowserWebSearch()
    {
        var cmd = FastRouter.MatchFastCommand("research about space");
        Assert.NotNull(cmd);
        Assert.Equal("web_search", cmd.ToolName);
        Assert.Equal("space", cmd.Arguments["query"]?.ToString());

        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<IToolRegistry>();

        var selected = ToolSelector.SelectTools("find out about black holes", registry);
        Assert.Contains(selected, t => t.Name == "web_search");
        Assert.Contains(selected, t => t.Name == "open_url");
    }

    [Fact]
    public void ToolSelector_IncludesVirtualDesktopAndWebFetchForWorkspaceInternetTasks()
    {
        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<IToolRegistry>();

        var selected = ToolSelector.SelectTools("open a new desktop and go on the internet to retrieve space data", registry);
        Assert.Contains(selected, t => t.Name == "press_hotkey");
        Assert.Contains(selected, t => t.Name == "fetch_web_page");
        Assert.Contains(selected, t => t.Name == "web_search");
    }

    [Fact]
    public void MatchFastCommand_DoesNotSwallowMultiIntentWorkspaceResearch()
    {
        var cmd = FastRouter.MatchFastCommand("research space in a different desktop workspace");
        Assert.Null(cmd);
        Assert.True(ToolSelector.RequiresPlanning("research space in a different desktop workspace"));
    }

    [Fact]
    public void ToolSelector_PrioritizesUiClickAndListToolsForAppUiInteractions()
    {
        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<IToolRegistry>();

        var selected = ToolSelector.SelectTools("click the play button in spotify", registry);
        Assert.Contains(selected, t => t.Name == "click_ui_element");
        Assert.Contains(selected, t => t.Name == "list_ui_elements");
    }

    [Theory]
    [InlineData("pause", "media_play_pause")]
    [InlineData("next", "media_next_track")]
    [InlineData("skip", "media_next_track")]
    [InlineData("prev", "media_prev_track")]
    [InlineData("yt", "open_url")]
    public void MatchFastCommand_RoutesInstantMediaAndYouTubeCommands(string input, string expectedTool)
    {
        var match = FastRouter.MatchFastCommand(input);
        Assert.NotNull(match);
        Assert.Equal(expectedTool, match!.ToolName);
    }

    [Theory]
    [InlineData("dm alex on discord")]
    [InlineData("text mom on whatsapp")]
    [InlineData("send a message")]
    public void ToolSelector_PrioritizesMessagingToolsAndAskUserForMessagingPrompts(string prompt)
    {
        var services = new ServiceCollection();
        services.AddNovaTools();
        using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<IToolRegistry>();

        var selected = ToolSelector.SelectTools(prompt, registry);
        Assert.Contains(selected, t => t.Name == "messaging_open_chat");
        Assert.Contains(selected, t => t.Name == "messaging_read_recent");
        Assert.Contains(selected, t => t.Name == "messaging_send_message");
        Assert.Contains(selected, t => t.Name == "ask_user");
    }
}
