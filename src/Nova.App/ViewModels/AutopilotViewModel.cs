using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nova.Core.Models;

namespace Nova.App.ViewModels;

public sealed record ActionTraceStepViewModel(
    int Index,
    string ToolName,
    string ArgumentsSummary,
    string ResultPreview,
    bool Success,
    string DurationLabel);

public sealed record SlashCommandItem(string Command, string Description);

public sealed partial class ChatTurnItemViewModel : ObservableObject
{
    public string Role { get; }
    public string FullText { get; private set; }
    public string? PromptToRegenerate { get; private set; }
    public ObservableCollection<ActionTraceStepViewModel> Actions { get; } = [];

    public bool IsUser => Role == "user";
    public bool IsAssistant => Role == "assistant";
    public bool IsError => Role == "error";
    public bool HasThinking => !string.IsNullOrWhiteSpace(ThinkingText);
    public bool HasActions => Actions.Count > 0;
    public bool HasTrace => HasThinking || HasActions;
    public bool HasLiveContext => !string.IsNullOrWhiteSpace(LiveContextSummary);

    [ObservableProperty]
    private string? _thinkingText;

    [ObservableProperty]
    private string _thoughtLabel = "Show thinking";

    [ObservableProperty]
    private string? _liveContextSummary;

    [ObservableProperty]
    private string _displayedText;

    [ObservableProperty]
    private bool _isThinkingExpanded;

    [ObservableProperty]
    private bool _showActionsRow;

    [ObservableProperty]
    private bool _isHelpful;

    [ObservableProperty]
    private bool _isNotHelpful;

    public event Action<string>? CopyRequested;
    public event Action<string>? ToastRequested;
    public event Func<string, Task>? RegenerateRequested;

    partial void OnThinkingTextChanged(string? value)
    {
        OnPropertyChanged(nameof(HasThinking));
        OnPropertyChanged(nameof(HasTrace));
    }

    partial void OnLiveContextSummaryChanged(string? value)
    {
        OnPropertyChanged(nameof(HasLiveContext));
    }

    public ChatTurnItemViewModel(
        string role,
        string text,
        string? thinkingText = null,
        double? thoughtSeconds = null,
        IReadOnlyList<ExecutedActionRecord>? actions = null,
        bool isStreamingPlaceholder = false,
        string? promptToRegenerate = null,
        string? liveContextSummary = null)
    {
        Role = role;
        FullText = text;
        PromptToRegenerate = promptToRegenerate;
        _thinkingText = thinkingText;
        _liveContextSummary = liveContextSummary;

        PopulateActions(actions);
        UpdateThoughtLabel(thoughtSeconds);

        _displayedText = isStreamingPlaceholder ? string.Empty : text;
        _showActionsRow = role == "assistant" && !isStreamingPlaceholder;
    }

    public void AppendDelta(string delta)
    {
        if (string.IsNullOrEmpty(delta))
            return;
        DisplayedText += delta;
    }

    public void FinalizeStreaming(
        string fullText,
        string? thinkingText,
        double? thoughtSeconds,
        IReadOnlyList<ExecutedActionRecord>? actions,
        string? promptToRegenerate,
        string? liveContextSummary)
    {
        FullText = fullText;
        DisplayedText = fullText;
        PromptToRegenerate = promptToRegenerate;
        ThinkingText = thinkingText;
        LiveContextSummary = liveContextSummary;
        PopulateActions(actions);
        UpdateThoughtLabel(thoughtSeconds);
        ShowActionsRow = Role == "assistant";
    }

    private void PopulateActions(IReadOnlyList<ExecutedActionRecord>? actions)
    {
        Actions.Clear();
        if (actions is not null)
        {
            for (var i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                Actions.Add(new ActionTraceStepViewModel(
                    i + 1,
                    a.ToolName,
                    a.ArgumentsSummary,
                    a.ResultPreview,
                    a.Success,
                    $"{a.DurationMs:F0} ms"));
            }
        }
        OnPropertyChanged(nameof(HasActions));
        OnPropertyChanged(nameof(HasTrace));
    }

    private void UpdateThoughtLabel(double? thoughtSeconds)
    {
        ThoughtLabel = (Actions.Count > 0, thoughtSeconds is > 0) switch
        {
            (true, true) => $"Show thinking • {Actions.Count} step(s) ({thoughtSeconds:F1}s)",
            (true, false) => $"Show thinking • {Actions.Count} step(s)",
            (false, true) => $"Show thinking ({thoughtSeconds:F1}s)",
            (false, false) => "Show thinking"
        };
    }

    [RelayCommand]
    private void ToggleThinking() => IsThinkingExpanded = !IsThinkingExpanded;

    [RelayCommand]
    private void CopyResponse()
    {
        CopyRequested?.Invoke(FullText);
        ToastRequested?.Invoke("Copied response");
    }

    [RelayCommand]
    private void MarkHelpful()
    {
        IsHelpful = !IsHelpful;
        if (IsHelpful) IsNotHelpful = false;
        ToastRequested?.Invoke("Feedback noted");
    }

    [RelayCommand]
    private void MarkNotHelpful()
    {
        IsNotHelpful = !IsNotHelpful;
        if (IsNotHelpful) IsHelpful = false;
        ToastRequested?.Invoke("Feedback noted");
    }

    [RelayCommand]
    private async Task RegenerateAsync()
    {
        if (string.IsNullOrWhiteSpace(PromptToRegenerate))
        {
            ToastRequested?.Invoke("Nothing to regenerate");
            return;
        }

        ToastRequested?.Invoke("Regenerating response...");
        if (RegenerateRequested is not null)
            await RegenerateRequested(PromptToRegenerate);
    }
}

public sealed record StarterPromptItem(string Title, string Subtitle, string Prompt);

public sealed partial class AutopilotViewModel : ObservableObject
{
    public ObservableCollection<ChatTurnItemViewModel> Messages { get; } = [];
    public ObservableCollection<string> ClarifyOptions { get; } = [];

    public IReadOnlyList<StarterPromptItem> StarterPrompts { get; } =
    [
        new("Downloads Audit", "Inspect recent files and sizes", "List the most recent files in my Downloads folder and summarize large items."),
        new("Screenshot Folder", "Open Downloads & capture it", "Open my Downloads folder and take a screenshot"),
        new("System Health", "CPU, memory, and disk free", "Check my system summary and disk space."),
        new("Window Switch", "See open apps and focus one", "List my currently open windows.")
    ];

    public IReadOnlyList<SlashCommandItem> SlashCommands { get; } =
    [
        new("/screenshot", "Capture and preview"),
        new("/summary", "System health check"),
        new("/find", "Search local files"),
        new("/settings", "Open preferences")
    ];

    [ObservableProperty]
    private string _inputText = string.Empty;

    [ObservableProperty]
    private bool _isEmptyState = true;

    [ObservableProperty]
    private bool _isSlashMenuVisible;

    [ObservableProperty]
    private bool _isClarificationVisible;

    [ObservableProperty]
    private string _clarifyQuestion = string.Empty;

    [ObservableProperty]
    private bool _isGuardVisible;

    [ObservableProperty]
    private string _guardToolName = string.Empty;

    [ObservableProperty]
    private string _guardPreview = string.Empty;

    public event Func<string, Task>? SendRequested;
    public event Func<string, Task>? ClarificationAnswered;
    public event Func<bool, Task>? GuardResolved;
    public event Action? OpenSettingsRequested;

    partial void OnInputTextChanged(string value)
    {
        IsSlashMenuVisible = value.StartsWith('/');
    }

    [RelayCommand]
    private void ToggleSlashMenu()
    {
        IsSlashMenuVisible = !IsSlashMenuVisible;
    }

    [RelayCommand]
    private void SelectSlashCommand(SlashCommandItem item)
    {
        IsSlashMenuVisible = false;
        if (item.Command == "/settings")
        {
            InputText = string.Empty;
            OpenSettingsRequested?.Invoke();
            return;
        }

        InputText = item.Command + " ";
    }

    [RelayCommand]
    private async Task SendAsync()
    {
        var text = InputText.Trim();
        if (string.IsNullOrEmpty(text)) return;
        InputText = string.Empty;
        IsSlashMenuVisible = false;
        if (SendRequested is not null)
            await SendRequested(text);
    }

    [RelayCommand]
    private async Task SelectStarterAsync(StarterPromptItem item)
    {
        if (SendRequested is not null)
            await SendRequested(item.Prompt);
    }

    [RelayCommand]
    private async Task AnswerClarificationAsync(string option)
    {
        IsClarificationVisible = false;
        if (ClarificationAnswered is not null)
            await ClarificationAnswered(option);
    }

    [RelayCommand]
    private async Task ApproveGuardAsync()
    {
        IsGuardVisible = false;
        if (GuardResolved is not null)
            await GuardResolved(true);
    }

    [RelayCommand]
    private async Task DenyGuardAsync()
    {
        IsGuardVisible = false;
        if (GuardResolved is not null)
            await GuardResolved(false);
    }
}
