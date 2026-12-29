using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Core.Planning;

namespace Nova.Providers;

public enum HybridRouteTarget
{
    LocalFast,
    LocalPrimary,
    Cloud
}

public sealed class HybridRouterProvider : ILlmStreamingProvider
{
    private readonly OpenAiCompatibleProvider _local;
    private readonly OpenAiCompatibleProvider _openAiCloud;
    private readonly GeminiProvider _geminiCloud;

    private readonly object _healthLock = new();
    private int _localFailures;
    private DateTime _localCooldownUntilUtc = DateTime.MinValue;
    private int _cloudFailures;
    private DateTime _cloudCooldownUntilUtc = DateTime.MinValue;

    public string Name => "hybrid";

    public HybridRouterProvider(
        OpenAiCompatibleProvider local,
        OpenAiCompatibleProvider openAiCloud,
        GeminiProvider geminiCloud)
    {
        _local = local;
        _openAiCloud = openAiCloud;
        _geminiCloud = geminiCloud;
    }

    public static bool HasCloudKey(AppConfig config) =>
        config.CloudBackend == CloudBackend.OpenAi
            ? !string.IsNullOrWhiteSpace(config.OpenAiApiKey)
            : !string.IsNullOrWhiteSpace(config.GeminiApiKey);

    public static HybridRouteTarget SelectRoute(IReadOnlyList<ChatMessage> messages, AppConfig config)
    {
        var lastUserRaw = messages.LastOrDefault(m => m.Role == "user")?.Content ?? string.Empty;
        var cleanUser = ToolSelector.StripBackendContext(lastUserRaw);
        var needsPlanning = config.GoalFirstThinking && ToolSelector.RequiresPlanning(cleanUser);

        if (config.ProviderMode == ProviderMode.Local)
        {
            return !needsPlanning && !string.IsNullOrWhiteSpace(config.LocalFastModel)
                ? HybridRouteTarget.LocalFast
                : HybridRouteTarget.LocalPrimary;
        }

        if (config.ProviderMode == ProviderMode.Cloud)
            return HybridRouteTarget.Cloud;

        if (HasCloudKey(config) && (messages.Any(m => !string.IsNullOrEmpty(m.ImageBase64)) || ToolSelector.ShouldUseCloud(cleanUser)))
            return HybridRouteTarget.Cloud;

        if (!needsPlanning && !string.IsNullOrWhiteSpace(config.LocalFastModel))
            return HybridRouteTarget.LocalFast;

        return HybridRouteTarget.LocalPrimary;
    }

    public static AppConfig ResolveLocalConfig(AppConfig config, string lastUserMessage)
    {
        if (string.IsNullOrWhiteSpace(config.LocalFastModel))
            return config;

        var clean = ToolSelector.StripBackendContext(lastUserMessage);
        var needsPlanning = config.GoalFirstThinking && ToolSelector.RequiresPlanning(clean);
        if (needsPlanning)
            return config;

        var fastModel = config.LocalFastModel.Trim();
        if (string.Equals(fastModel, config.LocalModel.Trim(), StringComparison.OrdinalIgnoreCase))
            return config;

        return new AppConfig
        {
            ProviderMode = config.ProviderMode,
            CloudBackend = config.CloudBackend,
            LocalBaseUrl = config.LocalBaseUrl,
            LocalModel = fastModel,
            LocalFastModel = config.LocalFastModel,
            SavedLocalModels = [.. config.SavedLocalModels],
            LocalContextLength = config.LocalContextLength,
            LocalTemperature = config.LocalTemperature,
            CloudModel = config.CloudModel,
            OpenAiApiKey = config.OpenAiApiKey,
            GeminiApiKey = config.GeminiApiKey,
            GoalFirstThinking = config.GoalFirstThinking,
            RequireConfirmationForHighRisk = config.RequireConfirmationForHighRisk,
            MaxStepsPerCommand = config.MaxStepsPerCommand,
            MaxHistoryTurns = config.MaxHistoryTurns,
            DataDirectory = config.DataDirectory
        };
    }

    public Task<AgentStep> GenerateAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        AppConfig config,
        CancellationToken ct = default) =>
        GenerateStreamingAsync(systemPrompt, messages, tools, config, onTextDelta: null, ct);

    public async Task<AgentStep> GenerateStreamingAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        AppConfig config,
        Action<string>? onTextDelta,
        CancellationToken ct = default)
    {
        var cloud = config.CloudBackend == CloudBackend.OpenAi ? (ILlmProvider)_openAiCloud : _geminiCloud;
        var lastUser = messages.LastOrDefault(m => m.Role == "user")?.Content ?? string.Empty;
        var route = SelectRoute(messages, config);
        var localConfig = route == HybridRouteTarget.LocalFast
            ? ResolveLocalConfig(config, lastUser)
            : config;
        var hasCloudKey = HasCloudKey(config);

        if (config.ProviderMode == ProviderMode.Local)
            return await InvokeProviderAsync(_local, systemPrompt, messages, tools, localConfig, onTextDelta, ct).ConfigureAwait(false);

        if (config.ProviderMode == ProviderMode.Cloud)
            return await InvokeProviderAsync(cloud, systemPrompt, messages, tools, config, onTextDelta, ct).ConfigureAwait(false);

        var (localInCooldown, cloudInCooldown) = GetCooldownState();

        // Circuit breaker: skip dead endpoint if another healthy backend is available.
        if (route == HybridRouteTarget.Cloud && cloudInCooldown && !localInCooldown)
            route = HybridRouteTarget.LocalPrimary;
        else if (route != HybridRouteTarget.Cloud && localInCooldown && hasCloudKey && !cloudInCooldown)
            route = HybridRouteTarget.Cloud;

        if (route == HybridRouteTarget.Cloud)
        {
            try
            {
                var step = await InvokeProviderAsync(cloud, systemPrompt, messages, tools, config, onTextDelta, ct).ConfigureAwait(false);
                RecordSuccess(isCloud: true);
                return step;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                RecordFailure(isCloud: true);
                var localStep = await InvokeProviderAsync(_local, systemPrompt, messages, tools, config, onTextDelta, ct).ConfigureAwait(false);
                RecordSuccess(isCloud: false);
                return localStep;
            }
        }

        try
        {
            var localStep = await InvokeProviderAsync(_local, systemPrompt, messages, tools, localConfig, onTextDelta, ct).ConfigureAwait(false);
            RecordSuccess(isCloud: false);
            if (localStep.Actions.Count == 0 && string.IsNullOrWhiteSpace(localStep.ReplyText) && hasCloudKey && !cloudInCooldown)
                return await InvokeProviderAsync(cloud, systemPrompt, messages, tools, config, onTextDelta, ct).ConfigureAwait(false);
            return localStep;
        }
        catch when (hasCloudKey)
        {
            RecordFailure(isCloud: false);
            var cloudStep = await InvokeProviderAsync(cloud, systemPrompt, messages, tools, config, onTextDelta, ct).ConfigureAwait(false);
            RecordSuccess(isCloud: true);
            return cloudStep;
        }
    }

    private static Task<AgentStep> InvokeProviderAsync(
        ILlmProvider provider,
        string systemPrompt,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        AppConfig config,
        Action<string>? onTextDelta,
        CancellationToken ct)
    {
        if (provider is ILlmStreamingProvider streaming)
            return streaming.GenerateStreamingAsync(systemPrompt, messages, tools, config, onTextDelta, ct);
        return provider.GenerateAsync(systemPrompt, messages, tools, config, ct);
    }

    private (bool LocalInCooldown, bool CloudInCooldown) GetCooldownState()
    {
        lock (_healthLock)
        {
            var now = DateTime.UtcNow;
            return (now < _localCooldownUntilUtc, now < _cloudCooldownUntilUtc);
        }
    }

    private void RecordSuccess(bool isCloud)
    {
        lock (_healthLock)
        {
            if (isCloud)
            {
                _cloudFailures = 0;
                _cloudCooldownUntilUtc = DateTime.MinValue;
            }
            else
            {
                _localFailures = 0;
                _localCooldownUntilUtc = DateTime.MinValue;
            }
        }
    }

    private void RecordFailure(bool isCloud)
    {
        lock (_healthLock)
        {
            if (isCloud)
            {
                _cloudFailures++;
                if (_cloudFailures >= 2)
                    _cloudCooldownUntilUtc = DateTime.UtcNow.AddSeconds(30);
            }
            else
            {
                _localFailures++;
                if (_localFailures >= 2)
                    _localCooldownUntilUtc = DateTime.UtcNow.AddSeconds(30);
            }
        }
    }
}
