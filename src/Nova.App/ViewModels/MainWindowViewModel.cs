using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Core.Planning;

namespace Nova.App.ViewModels;

public sealed partial class SessionItemViewModel : ObservableObject
{
    public SessionState Model { get; }

    [ObservableProperty]
    private string _title;

    [ObservableProperty]
    private bool _isActive;

    public SessionItemViewModel(SessionState model)
    {
        Model = model;
        _title = model.Title;
    }
}

public sealed partial class MainWindowViewModel : ObservableObject, IOrchestratorSink
{
    private readonly AgentOrchestrator _orchestrator;
    private readonly ISessionStore _sessionStore;
    private readonly IConfigStore _configStore;

    private AppConfig _config;
    private int _sessionCounter = 4821;
    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _toastCts;
    private ChatTurnItemViewModel? _activeStreamingTurn;

    public AutopilotViewModel Autopilot { get; }
    public WorkspaceViewModel Workspace { get; }
    public ActivityDrawerViewModel Activity { get; }
    public PreferencesViewModel Preferences { get; }
    public CommandPaletteViewModel CommandPalette { get; }

    public ObservableCollection<SessionItemViewModel> Sessions { get; } = [];

    [ObservableProperty]
    private SessionItemViewModel? _selectedSession;

    [ObservableProperty]
    private bool _isAutopilotMode = true;

    public bool IsWorkspaceMode => !IsAutopilotMode;

    [ObservableProperty]
    private string _activeTitle = "New Session";

    [ObservableProperty]
    private string _statusPillText = "Idle";

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private string _providerModeLabel = "Hybrid";

    [ObservableProperty]
    private string _capsuleModelLabel = "Nova Hybrid";

    [ObservableProperty]
    private bool _isGuardOn = true;

    [ObservableProperty]
    private bool _isToastVisible;

    [ObservableProperty]
    private string _toastMessage = string.Empty;

    public event Action<string>? CopyToClipboardRequested;

    public MainWindowViewModel(
        AgentOrchestrator orchestrator,
        ISessionStore sessionStore,
        IConfigStore configStore,
        AutopilotViewModel autopilot,
        WorkspaceViewModel workspace,
        ActivityDrawerViewModel activity,
        PreferencesViewModel preferences,
        CommandPaletteViewModel commandPalette)
    {
        _orchestrator = orchestrator;
        _sessionStore = sessionStore;
        _configStore = configStore;
        _config = _configStore.Load();

        Autopilot = autopilot;
        Workspace = workspace;
        Activity = activity;
        Preferences = preferences;
        CommandPalette = commandPalette;

        ProviderModeLabel = _config.ProviderMode.ToString();
        CapsuleModelLabel = $"Nova {_config.ProviderMode}";
        IsGuardOn = _config.RequireConfirmationForHighRisk;

        Autopilot.SendRequested += HandleSendAsync;
        Autopilot.ClarificationAnswered += HandleClarificationAsync;
        Autopilot.GuardResolved += HandleGuardAsync;
        Autopilot.OpenSettingsRequested += OpenPreferences;

        Preferences.ConfigSaved += cfg =>
        {
            _config = cfg;
            ProviderModeLabel = cfg.ProviderMode.ToString();
            CapsuleModelLabel = $"Nova {cfg.ProviderMode}";
            IsGuardOn = cfg.RequireConfirmationForHighRisk;
            ShowToast("Preferences saved");
        };

        CommandPalette.RegisterCommands(
        [
            new PaletteCommandItem("New Session", "Ctrl+N", () => _ = NewSessionAsync()),
            new PaletteCommandItem("Switch to Autopilot", "Ctrl+1", SwitchToAutopilot),
            new PaletteCommandItem("Switch to Workspace", "Ctrl+2", SwitchToWorkspace),
            new PaletteCommandItem("Toggle Activity Drawer", "Ctrl+.", ToggleActivity),
            new PaletteCommandItem("Toggle PowerShell Guard", "Ctrl+G", ToggleGuard),
            new PaletteCommandItem("Open Preferences", "Ctrl+,", OpenPreferences)
        ]);

        _ = InitializeSessionsAsync();
    }

    partial void OnIsAutopilotModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsWorkspaceMode));
        ActiveTitle = value ? (SelectedSession?.Title ?? "Autopilot") : "Workspace";
    }

    public void ShowToast(string message)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            _toastCts?.Cancel();
            _toastCts = new CancellationTokenSource();
            var ct = _toastCts.Token;

            ToastMessage = message;
            IsToastVisible = true;
            try
            {
                await Task.Delay(2000, ct);
                IsToastVisible = false;
            }
            catch (OperationCanceledException)
            {
                // Replaced by newer toast
            }
        });
    }

    private ChatTurnItemViewModel CreateTurnViewModel(
        string role,
        string text,
        string? thinkingText,
        double? thoughtSeconds,
        IReadOnlyList<ExecutedActionRecord>? actions,
        bool isStreamingPlaceholder,
        string? promptToRegenerate,
        string? liveContextSummary = null)
    {
        var vm = new ChatTurnItemViewModel(role, text, thinkingText, thoughtSeconds, actions, isStreamingPlaceholder, promptToRegenerate, liveContextSummary);
        vm.CopyRequested += content => CopyToClipboardRequested?.Invoke(content);
        vm.ToastRequested += ShowToast;
        vm.RegenerateRequested += HandleSendAsync;
        return vm;
    }

    private async Task InitializeSessionsAsync()
    {
        var snapshot = await _sessionStore.LoadAsync();
        _sessionCounter = Math.Max(4821, snapshot.SessionCounter);

        Sessions.Clear();
        if (snapshot.Sessions.Count == 0)
        {
            var initial = new SessionState { Id = ++_sessionCounter, Title = "New Session" };
            Sessions.Add(new SessionItemViewModel(initial));
        }
        else
        {
            foreach (var s in snapshot.Sessions)
                Sessions.Add(new SessionItemViewModel(s));
        }

        var target = Sessions.FirstOrDefault(s => s.Model.Id == snapshot.CurrentSessionId) ?? Sessions[0];
        SelectSession(target);
    }

    [RelayCommand]
    private void SwitchToAutopilot() => IsAutopilotMode = true;

    [RelayCommand]
    private void SwitchToWorkspace() => IsAutopilotMode = false;

    [RelayCommand]
    private void ToggleActivity() => Activity.IsOpen = !Activity.IsOpen;

    [RelayCommand]
    private void OpenPreferences()
    {
        Preferences.LoadFromConfig(_config);
        Preferences.IsOpen = true;
    }

    [RelayCommand]
    private void OpenCommandPalette() => CommandPalette.IsOpen = true;

    [RelayCommand]
    private void ToggleGuard()
    {
        IsGuardOn = !IsGuardOn;
        _config.RequireConfirmationForHighRisk = IsGuardOn;
        _configStore.Save(_config);
        Preferences.LoadFromConfig(_config);
        ShowToast(IsGuardOn ? "Guard enabled" : "Guard disabled");
    }

    [RelayCommand]
    private void StopRun()
    {
        _runCts?.Cancel();
    }

    [RelayCommand]
    private async Task NewSessionAsync()
    {
        var state = new SessionState { Id = ++_sessionCounter, Title = "New Session" };
        var vm = new SessionItemViewModel(state);
        Sessions.Insert(0, vm);
        SelectSession(vm);
        IsAutopilotMode = true;
        await PersistSessionsAsync();
    }

    [RelayCommand]
    private void SelectSession(SessionItemViewModel item)
    {
        foreach (var s in Sessions)
            s.IsActive = ReferenceEquals(s, item);

        SelectedSession = item;
        if (IsAutopilotMode)
            ActiveTitle = item.Title;

        Autopilot.Messages.Clear();
        string? lastUserPrompt = null;
        foreach (var msg in item.Model.Messages)
        {
            if (msg.Role == "user")
                lastUserPrompt = msg.Text;
            Autopilot.Messages.Add(CreateTurnViewModel(
                msg.Role,
                msg.Text,
                msg.ThinkingText,
                msg.ThoughtSeconds,
                msg.Actions,
                isStreamingPlaceholder: false,
                promptToRegenerate: msg.Role == "assistant" ? lastUserPrompt : null,
                liveContextSummary: msg.LiveContextSummary));
        }
        Autopilot.IsEmptyState = Autopilot.Messages.Count == 0;

        Activity.Steps.Clear();
        foreach (var step in item.Model.ActivitySteps)
            Activity.Steps.Add(step);
        Activity.TotalTokens = item.Model.TotalTokens;
        Activity.LatencyLabel = item.Model.LatenciesMs.Count > 0
            ? $"{item.Model.LatenciesMs.Average():F0} ms"
            : "0 ms";
    }

    [RelayCommand]
    private async Task DeleteSessionAsync(SessionItemViewModel item)
    {
        if (Sessions.Count <= 1)
        {
            item.Model.Messages.Clear();
            item.Model.ActivitySteps.Clear();
            item.Model.LlmHistory.Clear();
            item.Model.Title = "New Session";
            item.Title = "New Session";
            SelectSession(item);
            await PersistSessionsAsync();
            ShowToast("Session cleared");
            return;
        }

        var wasSelected = ReferenceEquals(SelectedSession, item);
        Sessions.Remove(item);
        if (wasSelected)
            SelectSession(Sessions[0]);

        await PersistSessionsAsync();
        ShowToast("Session deleted");
    }

    private async Task HandleSendAsync(string text)
    {
        if (SelectedSession is null) return;

        if (SelectedSession.Model.Messages.Count == 0)
        {
            var autoTitle = text.Length > 28 ? text[..28].Trim() + "..." : text;
            SelectedSession.Model.Title = autoTitle;
            SelectedSession.Title = autoTitle;
            if (IsAutopilotMode)
                ActiveTitle = autoTitle;
        }

        Autopilot.IsEmptyState = false;
        _activeStreamingTurn = null;
        Autopilot.Messages.Add(CreateTurnViewModel("user", text, null, null, null, false, null));

        _runCts?.Cancel();
        _runCts = new CancellationTokenSource();
        var ct = _runCts.Token;

        await Task.Run(() => _orchestrator.RunTurnAsync(SelectedSession.Model, text, _config, this, ct), ct);
        await PersistSessionsAsync();
    }

    private async Task HandleClarificationAsync(string option)
    {
        if (_runCts is null || _runCts.IsCancellationRequested)
            _runCts = new CancellationTokenSource();

        await Task.Run(() => _orchestrator.ResumeAfterClarificationAsync(option, this, _runCts.Token));
        await PersistSessionsAsync();
    }

    private async Task HandleGuardAsync(bool approved)
    {
        if (_runCts is null || _runCts.IsCancellationRequested)
            _runCts = new CancellationTokenSource();

        await Task.Run(() => _orchestrator.ResumeAfterGuardAsync(approved, this, _runCts.Token));
        await PersistSessionsAsync();
    }

    private Task PersistSessionsAsync()
    {
        var snapshot = new SessionStoreSnapshot
        {
            CurrentSessionId = SelectedSession?.Model.Id ?? 0,
            SessionCounter = _sessionCounter,
            Sessions = Sessions.Select(s => s.Model).ToList()
        };
        return _sessionStore.SaveAsync(snapshot);
    }

    public void OnStateChanged(AgentRunState state) => Dispatcher.UIThread.Post(() =>
    {
        IsRunning = state is AgentRunState.Thinking or AgentRunState.Executing;
        StatusPillText = state switch
        {
            AgentRunState.Idle => "Idle",
            AgentRunState.Thinking => "Thinking",
            AgentRunState.Executing => "Executing",
            AgentRunState.AwaitingGuard => "Guard",
            AgentRunState.AwaitingClarification => "Clarify",
            _ => "Idle"
        };
    });

    public void OnStatusContext(string message) => Dispatcher.UIThread.Post(() =>
    {
        Activity.StatusSummary = message;
    });

    public void OnThinking(string thinkingText, double elapsedSeconds) => Dispatcher.UIThread.Post(() =>
    {
        Activity.StatusSummary = $"Thought ({elapsedSeconds:F1}s)";
    });

    public void OnStepStarted(int step, int maxSteps, string summary) => Dispatcher.UIThread.Post(() =>
    {
        StatusPillText = $"Step {step}/{maxSteps}";
        Activity.StatusSummary = summary;
    });

    public void OnLogEntry(string title, string detail, bool success, int inputTokens = 0, int outputTokens = 0, double latencyMs = 0)
        => Dispatcher.UIThread.Post(() =>
        {
            Activity.Steps.Add(new ActivityStepEntry(title, detail, success, DateTimeOffset.UtcNow));
            if (SelectedSession is not null)
                Activity.TotalTokens = SelectedSession.Model.TotalTokens;
            if (latencyMs > 0 && SelectedSession is { Model.LatenciesMs.Count: > 0 })
                Activity.LatencyLabel = $"{SelectedSession.Model.LatenciesMs.Average():F0} ms";
        });

    public void OnClarificationRequested(string question, IReadOnlyList<string> options)
        => Dispatcher.UIThread.Post(() =>
        {
            Autopilot.ClarifyQuestion = question;
            Autopilot.ClarifyOptions.Clear();
            foreach (var opt in options)
                Autopilot.ClarifyOptions.Add(opt);
            Autopilot.IsClarificationVisible = true;
        });

    public void OnGuardConfirmationRequested(string toolName, string preview)
        => Dispatcher.UIThread.Post(() =>
        {
            Autopilot.GuardToolName = toolName;
            Autopilot.GuardPreview = preview;
            Autopilot.IsGuardVisible = true;
        });

    public void OnWorkspacePreviewRequested(string filePath)
        => Dispatcher.UIThread.Post(() => Workspace.SelectAndPreviewPath(filePath));

    public void OnReplyDelta(string deltaText) => Dispatcher.UIThread.Post(() =>
    {
        if (string.IsNullOrEmpty(deltaText))
            return;

        if (_activeStreamingTurn is null)
        {
            _activeStreamingTurn = CreateTurnViewModel("assistant", string.Empty, null, null, null, isStreamingPlaceholder: true, promptToRegenerate: null);
            Autopilot.Messages.Add(_activeStreamingTurn);
            Autopilot.IsEmptyState = false;
        }

        _activeStreamingTurn.AppendDelta(deltaText);
    });

    public void OnReply(string replyText) => Dispatcher.UIThread.Post(() =>
    {
        var lastTurn = SelectedSession?.Model.Messages.LastOrDefault(m => m.Role == "assistant");
        var lastUser = SelectedSession?.Model.Messages.LastOrDefault(m => m.Role == "user")?.Text;

        if (_activeStreamingTurn is not null)
        {
            _activeStreamingTurn.FinalizeStreaming(
                replyText,
                lastTurn?.ThinkingText,
                lastTurn?.ThoughtSeconds,
                lastTurn?.Actions,
                lastUser,
                lastTurn?.LiveContextSummary);
            _activeStreamingTurn = null;
        }
        else
        {
            Autopilot.Messages.Add(CreateTurnViewModel(
                "assistant",
                replyText,
                lastTurn?.ThinkingText,
                lastTurn?.ThoughtSeconds,
                lastTurn?.Actions,
                isStreamingPlaceholder: false,
                promptToRegenerate: lastUser,
                liveContextSummary: lastTurn?.LiveContextSummary));
        }

        Autopilot.IsEmptyState = false;
    });

    public void OnError(string errorMessage) => Dispatcher.UIThread.Post(() =>
    {
        Autopilot.Messages.Add(CreateTurnViewModel("error", errorMessage, null, null, null, false, null));
        Autopilot.IsEmptyState = false;
    });
}
