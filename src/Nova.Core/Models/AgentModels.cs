using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nova.Core.Models;

public enum ProviderMode
{
    Hybrid,
    Local,
    Cloud
}

public enum CloudBackend
{
    Gemini,
    OpenAi
}

public enum AgentRunState
{
    Idle,
    Thinking,
    Executing,
    AwaitingGuard,
    AwaitingClarification
}

public sealed record ToolDefinition(
    string Name,
    string Description,
    string Group,
    JsonObject ParametersSchema,
    bool IsHighRisk = false
);

public sealed record PlannedAction(
    string CallId,
    string ToolName,
    JsonObject Arguments
);

public sealed record ExecutedActionRecord(
    string ToolName,
    string ArgumentsSummary,
    string ResultPreview,
    bool Success,
    double DurationMs
);

public sealed record ToolResult(
    bool Success,
    string Message,
    string Preview,
    bool StopTurn = false,
    string? ClarifyQuestion = null,
    IReadOnlyList<string>? ClarifyOptions = null,
    string? LastFilePath = null,
    string? WorkspacePreviewPath = null,
    string? ImageBase64 = null,
    string? ImageMimeType = null
);

public sealed record AgentStep(
    string ReplyText,
    IReadOnlyList<PlannedAction> Actions,
    int InputTokens = 0,
    int OutputTokens = 0,
    string ThinkingText = "",
    string BackendUsed = "local"
);

public sealed record ChatMessage(
    string Role, // "user" | "assistant" | "tool" | "system"
    string Content,
    string? ToolCallId = null,
    IReadOnlyList<PlannedAction>? ToolCalls = null,
    string? ImageBase64 = null,
    string? ImageMimeType = null
);

public sealed record ChatTurnEntry(
    string Role, // "user" | "assistant" | "error"
    string Text,
    string? ThinkingText = null,
    double? ThoughtSeconds = null,
    DateTimeOffset Timestamp = default,
    IReadOnlyList<ExecutedActionRecord>? Actions = null,
    string? LiveContextSummary = null
);

public sealed record ActivityStepEntry(
    string Title,
    string Detail,
    bool Success,
    DateTimeOffset Timestamp
);

public sealed class SessionState
{
    public int Id { get; set; }
    public string Title { get; set; } = "New Session";
    public List<ChatTurnEntry> Messages { get; set; } = [];
    public List<ActivityStepEntry> ActivitySteps { get; set; } = [];
    public List<ChatMessage> LlmHistory { get; set; } = [];
    public int TotalTokens { get; set; }
    public List<double> LatenciesMs { get; set; } = [];
    public string StepBadge { get; set; } = "Idle";
}

public sealed class SessionStoreSnapshot
{
    public int CurrentSessionId { get; set; } = 4821;
    public int SessionCounter { get; set; } = 4821;
    public List<SessionState> Sessions { get; set; } = [];
}

public sealed class AppConfig
{
    public ProviderMode ProviderMode { get; set; } = ProviderMode.Hybrid;
    public CloudBackend CloudBackend { get; set; } = CloudBackend.Gemini;
    public string LocalBaseUrl { get; set; } = "http://localhost:11434/v1";
    public string LocalModel { get; set; } = "qwen3.8:27b";
    public string LocalFastModel { get; set; } = "";
    public List<string> SavedLocalModels { get; set; } = [];
    public int LocalContextLength { get; set; } = 32768;
    public double LocalTemperature { get; set; } = 0.7;
    public string CloudModel { get; set; } = "gemini-2.5-flash";
    public string OpenAiApiKey { get; set; } = "";
    public string GeminiApiKey { get; set; } = "";
    public bool GoalFirstThinking { get; set; } = true;
    public bool RequireConfirmationForHighRisk { get; set; } = true;
    public int MaxStepsPerCommand { get; set; } = 8;
    public int MaxHistoryTurns { get; set; } = 12;
    public string DataDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Nova", "data");
}
