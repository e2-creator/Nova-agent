using System.Text.Json.Nodes;
using Nova.Core.Models;

namespace Nova.Core.Interfaces;

public interface ITool
{
    string Name { get; }
    string Description { get; }
    string Group { get; }
    bool IsHighRisk { get; }
    JsonObject ParametersSchema { get; }
    Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default);
}

public interface IToolRegistry
{
    IReadOnlyList<ITool> AllTools { get; }
    ITool? Find(string name);
    Task<ToolResult> ExecuteAsync(string toolName, JsonObject arguments, CancellationToken ct = default);
}

public interface ILlmProvider
{
    string Name { get; }
    Task<AgentStep> GenerateAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        AppConfig config,
        CancellationToken ct = default);
}

public interface ILlmStreamingProvider : ILlmProvider
{
    Task<AgentStep> GenerateStreamingAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        AppConfig config,
        Action<string>? onTextDelta,
        CancellationToken ct = default);
}

public interface ISessionStore
{
    Task<SessionStoreSnapshot> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(SessionStoreSnapshot snapshot, CancellationToken ct = default);
}

public interface IConfigStore
{
    AppConfig Load();
    void Save(AppConfig config);
}

public interface IOrchestratorSink
{
    void OnStateChanged(AgentRunState state);
    void OnStatusContext(string message);
    void OnThinking(string thinkingText, double elapsedSeconds);
    void OnStepStarted(int step, int maxSteps, string summary);
    void OnLogEntry(string title, string detail, bool success, int inputTokens = 0, int outputTokens = 0, double latencyMs = 0);
    void OnClarificationRequested(string question, IReadOnlyList<string> options);
    void OnGuardConfirmationRequested(string toolName, string preview);
    void OnWorkspacePreviewRequested(string filePath);
    void OnReplyDelta(string deltaText) { }
    void OnReply(string replyText);
    void OnError(string errorMessage);
}
