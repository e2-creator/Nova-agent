using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Core.Planning;
using Nova.Core.Storage;
using Nova.Tools;
using Nova.Tools.Tools;
using Xunit;

namespace Nova.Tests;

public sealed class OrchestratorTests
{
    private sealed class SequenceProvider : ILlmProvider
    {
        private readonly Queue<AgentStep> _steps;
        public string Name => "fake";
        public string LastSystemPrompt { get; private set; } = string.Empty;
        public int CallCount { get; private set; }

        public SequenceProvider(params AgentStep[] steps) => _steps = new Queue<AgentStep>(steps);

        public Task<AgentStep> GenerateAsync(
            string systemPrompt,
            IReadOnlyList<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools,
            AppConfig config,
            CancellationToken ct = default)
        {
            CallCount++;
            LastSystemPrompt = systemPrompt;
            return Task.FromResult(_steps.Count > 0 ? _steps.Dequeue() : new AgentStep("Done.", []));
        }
    }

    private sealed class RecordingSink : IOrchestratorSink
    {
        public List<string> Replies { get; } = [];
        public List<string> Errors { get; } = [];
        public List<string> Thoughts { get; } = [];
        public string? GuardTool { get; private set; }
        public string? ClarifyQuestion { get; private set; }
        public AgentRunState LastState { get; private set; }

        public void OnStateChanged(AgentRunState state) => LastState = state;
        public void OnStatusContext(string message) { }
        public void OnThinking(string thinkingText, double elapsedSeconds) => Thoughts.Add(thinkingText);
        public void OnStepStarted(int step, int maxSteps, string summary) { }
        public void OnLogEntry(string title, string detail, bool success, int inputTokens = 0, int outputTokens = 0, double latencyMs = 0) { }
        public void OnClarificationRequested(string question, IReadOnlyList<string> options) => ClarifyQuestion = question;
        public void OnGuardConfirmationRequested(string toolName, string preview) => GuardTool = toolName;
        public void OnWorkspacePreviewRequested(string filePath) { }
        public void OnReply(string replyText) => Replies.Add(replyText);
        public void OnError(string errorMessage) => Errors.Add(errorMessage);
    }

    [Fact]
    public async Task RunTurnAsync_NudgesLocalModelWhenOnlyThinkingReturned()
    {
        var provider = new SequenceProvider(
            new AgentStep("", [], ThinkingText: "Goal: check summary"),
            new AgentStep("System looks healthy.", [], ThinkingText: "Replying now."));
        var registry = new ToolRegistry([new SystemSummaryTool()]);
        var tempFile = Path.Combine(Path.GetTempPath(), $"nova_test_{Guid.NewGuid():N}.json");
        var orchestrator = new AgentOrchestrator(provider, registry, new JsonSessionStore(tempFile));
        var sink = new RecordingSink();

        await orchestrator.RunTurnAsync(new SessionState(), "please analyze my system health and report back", new AppConfig(), sink);

        Assert.Contains("System looks healthy.", sink.Replies);
        Assert.Equal(AgentRunState.Idle, sink.LastState);
    }

    [Fact]
    public async Task RunTurnAsync_PausesForDestructivePowerShellAndResumesOnDeny()
    {
        var provider = new SequenceProvider(
            new AgentStep("", [new PlannedAction("c1", "run_powershell", new JsonObject { ["command"] = "Remove-Item C:\\temp\\foo.txt" })]),
            new AgentStep("Cancelled PowerShell execution as requested.", []));
        var registry = new ToolRegistry([new ShellTool()]);
        var tempFile = Path.Combine(Path.GetTempPath(), $"nova_test_{Guid.NewGuid():N}.json");
        var orchestrator = new AgentOrchestrator(provider, registry, new JsonSessionStore(tempFile));
        var sink = new RecordingSink();

        await orchestrator.RunTurnAsync(new SessionState(), "delete temp foo.txt with powershell", new AppConfig { RequireConfirmationForHighRisk = true }, sink);

        Assert.Equal("run_powershell", sink.GuardTool);
        Assert.Equal(AgentRunState.AwaitingGuard, sink.LastState);

        await orchestrator.ResumeAfterGuardAsync(false, sink);
        Assert.Contains("Cancelled PowerShell execution as requested.", sink.Replies);
        Assert.Equal(AgentRunState.Idle, sink.LastState);
    }

    [Fact]
    public async Task RunTurnAsync_AutoRunsSafeReadOnlyPowerShellWithoutGuardPause()
    {
        var provider = new SequenceProvider(
            new AgentStep("", [new PlannedAction("c1", "run_powershell", new JsonObject { ["command"] = "whoami" })]),
            new AgentStep("Current user checked.", []));
        var registry = new ToolRegistry([new ShellTool()]);
        var tempFile = Path.Combine(Path.GetTempPath(), $"nova_test_{Guid.NewGuid():N}.json");
        var orchestrator = new AgentOrchestrator(provider, registry, new JsonSessionStore(tempFile));
        var sink = new RecordingSink();

        await orchestrator.RunTurnAsync(new SessionState(), "check whoami", new AppConfig { RequireConfirmationForHighRisk = true }, sink);

        Assert.Null(sink.GuardTool);
        Assert.Contains("Current user checked.", sink.Replies);
        Assert.Contains("DIRECT EXECUTION MODE", provider.LastSystemPrompt);
        Assert.Equal(AgentRunState.Idle, sink.LastState);
    }

    [Theory]
    [InlineData("Get-Process | Select-Object -First 5", false)]
    [InlineData("ipconfig", false)]
    [InlineData("dir C:\\Users", false)]
    [InlineData("Remove-Item C:\\temp\\test.txt", true)]
    [InlineData("Stop-Process -Name notepad", true)]
    [InlineData("Get-Date > C:\\temp\\out.txt", true)]
    public void PowerShellGuardPolicy_DistinguishesSafeReadOnlyFromDestructive(string command, bool expectedHighRisk)
    {
        Assert.Equal(expectedHighRisk, PowerShellGuardPolicy.IsDestructiveOrHighRisk(command));
    }

    [Fact]
    public async Task JsonSessionStore_RoundTripsSessionSnapshot()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"nova_sessions_{Guid.NewGuid():N}.json");
        var store = new JsonSessionStore(tempFile);
        var snapshot = new SessionStoreSnapshot
        {
            CurrentSessionId = 4822,
            SessionCounter = 4822,
            Sessions = [new SessionState { Id = 4822, Title = "Downloads Audit" }]
        };

        await store.SaveAsync(snapshot);
        var loaded = await store.LoadAsync();

        Assert.Equal(4822, loaded.CurrentSessionId);
        Assert.Single(loaded.Sessions);
        Assert.Equal("Downloads Audit", loaded.Sessions[0].Title);
    }

    private sealed class StubSwitchWindowTool : ITool
    {
        public string Name => "switch_window";
        public string Description => "Focus a window";
        public string Group => "windows";
        public bool IsHighRisk => false;
        public JsonObject ParametersSchema { get; } = new() { ["type"] = "object" };

        public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default) =>
            Task.FromResult(new ToolResult(true, "Switched to Discord.", "Focused Discord"));
    }

    [Fact]
    public async Task RunTurnAsync_SkipsSecondLlmRoundTripAfterSelfConfirmingSingleStepTool()
    {
        var provider = new SequenceProvider(
            new AgentStep("", [new PlannedAction("c1", "switch_window", new JsonObject { ["title_contains"] = "Discord" })]),
            new AgentStep("Should not be called", []));
        var registry = new ToolRegistry([new StubSwitchWindowTool()]);
        var tempFile = Path.Combine(Path.GetTempPath(), $"nova_test_{Guid.NewGuid():N}.json");
        var orchestrator = new AgentOrchestrator(provider, registry, new JsonSessionStore(tempFile));
        var sink = new RecordingSink();

        await orchestrator.RunTurnAsync(new SessionState(), "bring discord window to front", new AppConfig(), sink);

        Assert.Equal(1, provider.CallCount);
        Assert.Contains("Switched to Discord.", sink.Replies);
        Assert.Equal(AgentRunState.Idle, sink.LastState);
    }

    [Fact]
    public async Task RunTurnAsync_DoesNotStopEarlyAfterAppToolWhenPromptRequestsResearch()
    {
        var provider = new SequenceProvider(
            new AgentStep("", [new PlannedAction("c1", "switch_window", new JsonObject { ["title_query"] = "Browser" })]),
            new AgentStep("Space research complete.", []));
        var registry = new ToolRegistry([new StubSwitchWindowTool()]);
        var tempFile = Path.Combine(Path.GetTempPath(), $"nova_test_{Guid.NewGuid():N}.json");
        var orchestrator = new AgentOrchestrator(provider, registry, new JsonSessionStore(tempFile));
        var sink = new RecordingSink();

        await orchestrator.RunTurnAsync(new SessionState(), "find out about space", new AppConfig(), sink);

        Assert.Equal(2, provider.CallCount);
        Assert.Contains("Space research complete.", sink.Replies);
    }

    private sealed class StreamingFakeProvider : ILlmStreamingProvider
    {
        public string Name => "local";

        public Task<AgentStep> GenerateAsync(
            string systemPrompt,
            IReadOnlyList<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools,
            AppConfig config,
            CancellationToken ct = default) =>
            GenerateStreamingAsync(systemPrompt, messages, tools, config, null, ct);

        public Task<AgentStep> GenerateStreamingAsync(
            string systemPrompt,
            IReadOnlyList<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools,
            AppConfig config,
            Action<string>? onTextDelta,
            CancellationToken ct = default)
        {
            onTextDelta?.Invoke("Hello ");
            onTextDelta?.Invoke("world!");
            return Task.FromResult(new AgentStep("Hello world!", [], InputTokens: 10, OutputTokens: 5, BackendUsed: "local:qwen3:8b"));
        }
    }

    private sealed class DeltaRecordingSink : IOrchestratorSink
    {
        public List<string> Deltas { get; } = [];
        public List<string> Replies { get; } = [];
        public void OnStateChanged(AgentRunState state) { }
        public void OnStatusContext(string message) { }
        public void OnThinking(string thinkingText, double elapsedSeconds) { }
        public void OnStepStarted(int step, int maxSteps, string summary) { }
        public void OnLogEntry(string title, string detail, bool success, int inputTokens = 0, int outputTokens = 0, double latencyMs = 0) { }
        public void OnClarificationRequested(string question, IReadOnlyList<string> options) { }
        public void OnGuardConfirmationRequested(string toolName, string preview) { }
        public void OnWorkspacePreviewRequested(string filePath) { }
        public void OnReplyDelta(string deltaText) => Deltas.Add(deltaText);
        public void OnReply(string replyText) => Replies.Add(replyText);
        public void OnError(string errorMessage) { }
    }

    [Fact]
    public async Task RunTurnAsync_StreamsDeltas_AndAttachesLiveContextSummary()
    {
        var provider = new StreamingFakeProvider();
        var registry = new ToolRegistry([]);
        var tempFile = Path.Combine(Path.GetTempPath(), $"nova_stream_{Guid.NewGuid():N}.json");
        var orchestrator = new AgentOrchestrator(provider, registry, new JsonSessionStore(tempFile));
        var session = new SessionState();
        var sink = new DeltaRecordingSink();

        await orchestrator.RunTurnAsync(session, "what is gravity?", new AppConfig(), sink);

        Assert.Equal(["Hello ", "world!"], sink.Deltas);
        Assert.Contains("Hello world!", sink.Replies);
        var assistantTurn = session.Messages.Last(m => m.Role == "assistant");
        Assert.NotNull(assistantTurn.LiveContextSummary);
        Assert.Contains("local:qwen3:8b", assistantTurn.LiveContextSummary);
        Assert.Contains("15 tok", assistantTurn.LiveContextSummary);
    }
}
