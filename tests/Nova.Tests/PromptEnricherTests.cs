using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Core.Planning;
using Nova.Core.Storage;
using Nova.Tools;
using Nova.Tools.Tools;
using Xunit;

namespace Nova.Tests;

public sealed class PromptEnricherTests
{
    private sealed class CapturingProvider : ILlmProvider
    {
        public string Name => "capturing";
        public string? CapturedUserPrompt { get; private set; }

        public Task<AgentStep> GenerateAsync(
            string systemPrompt,
            IReadOnlyList<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools,
            AppConfig config,
            CancellationToken ct = default)
        {
            CapturedUserPrompt = messages.LastOrDefault(m => m.Role == "user")?.Content;
            return Task.FromResult(new AgentStep("Closed Discord.", []));
        }
    }

    private sealed class NullSink : IOrchestratorSink
    {
        public void OnStateChanged(AgentRunState state) { }
        public void OnStatusContext(string message) { }
        public void OnThinking(string thinkingText, double elapsedSeconds) { }
        public void OnStepStarted(int step, int maxSteps, string summary) { }
        public void OnLogEntry(string title, string detail, bool success, int inputTokens = 0, int outputTokens = 0, double latencyMs = 0) { }
        public void OnClarificationRequested(string question, IReadOnlyList<string> options) { }
        public void OnGuardConfirmationRequested(string toolName, string preview) { }
        public void OnWorkspacePreviewRequested(string filePath) { }
        public void OnReply(string replyText) { }
        public void OnError(string errorMessage) { }
    }

    [Fact]
    public void EnrichForLlm_ExpandsCloseAppIntentWithoutChangingPrefix()
    {
        var enriched = PromptEnricher.EnrichForLlm("close discord");
        Assert.StartsWith("close discord\n[Backend Context]", enriched);
        Assert.Contains("Discord", enriched, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("close_app", enriched);
    }

    [Fact]
    public async Task RunTurnAsync_KeepsUiMessageRawWhileSendingEnrichedPromptToLlm()
    {
        var provider = new CapturingProvider();
        var registry = new ToolRegistry([new ShellTool()]);
        var tempFile = Path.Combine(Path.GetTempPath(), $"nova_enrich_{Guid.NewGuid():N}.json");
        var orchestrator = new AgentOrchestrator(provider, registry, new JsonSessionStore(tempFile));
        var session = new SessionState();

        await orchestrator.RunTurnAsync(session, "close discord", new AppConfig(), new NullSink());

        Assert.Equal("close discord", session.Messages[0].Text);
        Assert.Contains("[Backend Context]", provider.CapturedUserPrompt);
    }

    [Fact]
    public void EnrichForLlm_DirectsResearchQueriesToDefaultBrowserWebTools()
    {
        var enriched = PromptEnricher.EnrichForLlm("find out about space");
        Assert.Contains("web_search", enriched);
        Assert.Contains("default browser", enriched, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnrichForLlm_CombinesVirtualDesktopWithWebRetrieval()
    {
        var enriched = PromptEnricher.EnrichForLlm("open a new desktop workspace and go on the internet to retrieve data about space");
        Assert.Contains("win+ctrl+d", enriched);
        Assert.Contains("fetch_web_page", enriched);
    }

    [Fact]
    public void EnrichForLlm_SkipsDesktopBackendContextForPureTextQuestions()
    {
        var enriched = PromptEnricher.EnrichForLlm("why is the sky blue?");
        Assert.Equal("why is the sky blue?", enriched);
    }

    [Fact]
    public void EnrichForLlm_AddsUiElementGuidanceForClickIntents()
    {
        var enriched = PromptEnricher.EnrichForLlm("click play in spotify");
        Assert.Contains("click_ui_element", enriched);
        Assert.Contains("list_ui_elements", enriched);
    }

    [Fact]
    public void EnrichForLlm_InterpretsImplicitMusicIntentToSpotifyPlan()
    {
        var enriched = PromptEnricher.EnrichForLlm("play some music");
        Assert.Contains("TargetApp: Spotify", enriched);
        Assert.Contains("InterpretedGoal:", enriched);
        Assert.Contains("ActionPlan:", enriched);
        Assert.Contains("open_app('Spotify')", enriched);
        Assert.Contains("switch_window('Spotify')", enriched);
        Assert.Contains("take_screenshot(window_title='Spotify')", enriched);
    }

    [Fact]
    public void EnrichForLlm_InterpretsSearchInAppIntentWithTargetAppAndQuery()
    {
        var enriched = PromptEnricher.EnrichForLlm("search for lo-fi beats in Spotify");
        Assert.Contains("TargetApp: Spotify", enriched);
        Assert.Contains("lo-fi beats", enriched);
        Assert.Contains("relative_to_window=true", enriched);
    }

    [Fact]
    public void BuildSystemPrompt_EnforcesPromptedWindowScreenshotAndGroundedInput()
    {
        var prompt = AgentOrchestrator.BuildSystemPrompt(goalFirstThinking: true);
        Assert.Contains("TargetApp", prompt);
        Assert.Contains("InterpretedGoal", prompt);
        Assert.Contains("take_screenshot(window_title=...)", prompt);
        Assert.Contains("relative_to_window=true", prompt);
    }

    [Fact]
    public void PromptEnricherAndSystemPrompt_EnforceDiscoveryFallbackAndFocusGuardrails()
    {
        var enriched = PromptEnricher.EnrichForLlm("play some music");
        Assert.Contains("list_ui_elements('Spotify')", enriched);
        Assert.Contains("take_screenshot(window_title='Spotify')", enriched);
        Assert.Contains("never click outside window bounds", enriched, StringComparison.OrdinalIgnoreCase);

        var sysPrompt = AgentOrchestrator.BuildSystemPrompt(goalFirstThinking: true);
        Assert.Contains("list_ui_elements(window_title=...)", sysPrompt);
        Assert.Contains("never click outside window bounds", sysPrompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("alt+tab", sysPrompt, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("music", "TargetApp: Spotify")]
    [InlineData("pause", "active media/browser window")]
    [InlineData("ss", "take_screenshot")]
    [InlineData("tabs", "mcp_default_browser")]
    [InlineData("yt", "youtube.com")]
    [InlineData("ip", "get_system_summary")]
    public void EnrichForLlm_ExpandsTerseShortPrompts(string prompt, string expectedFragment)
    {
        var enriched = PromptEnricher.EnrichForLlm(prompt);
        Assert.Contains(expectedFragment, enriched, StringComparison.OrdinalIgnoreCase);

        var tools = ToolSelector.SelectTools(prompt, new ToolRegistry([
            new OpenAppTool(), new SwitchWindowTool(), new TakeScreenshotTool(),
            new WebSearchTool(), new OpenUrlTool(), new SystemSummaryTool(),
            new ClickUiElementTool(), new ShellTool()
        ]));
        Assert.NotEmpty(tools);
    }

    [Fact]
    public void EnrichForLlm_ResolvesPronounItFromRecentHistory()
    {
        var history = new List<ChatMessage>
        {
            new("user", "open discord"),
            new("assistant", "Opened Discord.")
        };

        var enriched = PromptEnricher.EnrichForLlm("close it", history);
        Assert.Contains("close_app(app_name='Discord')", enriched);
    }

    [Fact]
    public void EnrichForLlm_ResolvesYouTubeVideoGoalDirectlyWithoutGoogleSearch()
    {
        var enriched = PromptEnricher.EnrichForLlm("play a video about space on youtube");
        Assert.Contains("https://www.youtube.com/results?search_query=space", enriched);
        Assert.Contains("NEVER run a generic Google web_search", enriched);
        Assert.Contains("browser_new_tab", enriched);
    }

    [Fact]
    public void EnrichForLlm_ResolvesSpotifyPlaybackProactively()
    {
        var enriched = PromptEnricher.EnrichForLlm("play bohemian rhapsody on spotify");
        Assert.Contains("TargetApp: Spotify", enriched);
        Assert.Contains("spotify_search(query='bohemian rhapsody')", enriched);
        Assert.Contains("last resort", enriched, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InterpretIntent_HandlesWhatsAppAndDiscordMessagingAndFlagsMissingDetails()
    {
        var complete = PromptEnricher.InterpretIntent("message Mom on whatsapp saying I am on my way");
        Assert.NotNull(complete);
        Assert.Equal("WhatsApp", complete!.TargetApp);
        Assert.Contains("messaging_send_message", complete.ActionPlan);

        var missingMsg = PromptEnricher.InterpretIntent("dm alex on discord");
        Assert.NotNull(missingMsg);
        Assert.Equal("Discord", missingMsg!.TargetApp);
        Assert.Contains("ask_user", missingMsg.ActionPlan);
        Assert.Contains("message text", missingMsg.ActionPlan);

        var missingAll = PromptEnricher.InterpretIntent("send a message");
        Assert.NotNull(missingAll);
        Assert.Contains("clarify", missingAll!.TargetApp, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ask_user", missingAll.ActionPlan);

        var readWa = PromptEnricher.InterpretIntent("check my whatsapp messages");
        Assert.NotNull(readWa);
        Assert.Equal("WhatsApp", readWa!.TargetApp);
        Assert.Contains("messaging_read_recent", readWa.ActionPlan);
    }
}
