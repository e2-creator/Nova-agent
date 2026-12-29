using Microsoft.Extensions.DependencyInjection;
using Nova.Core.Interfaces;
using Nova.Tools.Mcp;
using Nova.Tools.Tools;

namespace Nova.Tools;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddNovaTools(this IServiceCollection services)
    {
        services.AddSingleton<ITool, AskUserTool>();
        services.AddSingleton<ITool, PressHotkeyTool>();
        services.AddSingleton<ITool, PressKeySequenceTool>();
        services.AddSingleton<ITool, TypeIntoActiveWindowTool>();
        services.AddSingleton<ITool, MoveMouseTool>();
        services.AddSingleton<ITool, MouseClickTool>();
        services.AddSingleton<ITool, MouseScrollTool>();
        services.AddSingleton<ITool, ListUiElementsTool>();
        services.AddSingleton<ITool, ClickUiElementTool>();
        services.AddSingleton<ITool, OpenAppTool>();
        services.AddSingleton<ITool, CloseAppTool>();
        services.AddSingleton<ITool, ListMonitorsTool>();
        services.AddSingleton<ITool, ListWindowsTool>();
        services.AddSingleton<ITool, SwitchWindowTool>();
        services.AddSingleton<ITool, OpenUrlTool>();
        services.AddSingleton<ITool, WebSearchTool>();
        services.AddSingleton<ITool, WebFetchTool>();
        services.AddSingleton<ITool, OpenPathTool>();
        services.AddSingleton<ITool, ListFilesTool>();
        services.AddSingleton<ITool, ReadFileTool>();
        services.AddSingleton<ITool, WriteFileTool>();
        services.AddSingleton<ITool, PresentInWorkspaceTool>();
        services.AddSingleton<ITool, SystemSummaryTool>();
        services.AddSingleton<ITool, TakeScreenshotTool>();
        services.AddSingleton<ITool, ShellTool>();
        services.AddSingleton<ITool, BrowserDetectDefaultTool>();
        services.AddSingleton<ITool, BrowserListTabsTool>();
        services.AddSingleton<ITool, BrowserNewTabTool>();
        services.AddSingleton<ITool, BrowserSwitchTabTool>();
        services.AddSingleton<ITool, BrowserCloseTabTool>();
        services.AddSingleton<ITool, BrowserNavigateTool>();
        services.AddSingleton<ITool, BrowserGetPageTextTool>();
        services.AddSingleton<ITool, BrowserClickElementTool>();
        services.AddSingleton<ITool, BrowserTypeIntoElementTool>();
        services.AddSingleton<ITool, BrowserEvaluateJsTool>();
        services.AddSingleton<ITool, BrowserLaunchDebugTool>();
        services.AddSingleton<ITool, BrowserFindElementsTool>();
        services.AddSingleton<ITool, MediaPlayPauseTool>();
        services.AddSingleton<ITool, MediaNextTrackTool>();
        services.AddSingleton<ITool, MediaPrevTrackTool>();
        services.AddSingleton<ITool, SpotifySearchTool>();
        services.AddSingleton<ITool, GetClipboardTool>();
        services.AddSingleton<ITool, SetClipboardTool>();
        services.AddSingleton<ITool, MessagingOpenChatTool>();
        services.AddSingleton<ITool, MessagingReadRecentTool>();
        services.AddSingleton<ITool, MessagingSendMessageTool>();

        foreach (var mcpTool in McpRegistryLoader.DiscoverTools())
            services.AddSingleton<ITool>(mcpTool);

        services.AddSingleton<IToolRegistry, ToolRegistry>();
        return services;
    }
}
