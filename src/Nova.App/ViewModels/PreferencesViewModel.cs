using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Providers;

namespace Nova.App.ViewModels;

public sealed partial class PreferencesViewModel : ObservableObject
{
    private readonly IConfigStore _configStore;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private ProviderMode _providerMode = ProviderMode.Hybrid;

    [ObservableProperty]
    private CloudBackend _cloudBackend = CloudBackend.Gemini;

    [ObservableProperty]
    private string _localBaseUrl = "http://localhost:11434/v1";

    [ObservableProperty]
    private string _localModel = "qwen3.8:27b";

    [ObservableProperty]
    private int _localContextLength = 32768;

    [ObservableProperty]
    private double _localTemperature = 0.7;

    [ObservableProperty]
    private string _cloudModel = "gemini-2.5-flash";

    [ObservableProperty]
    private string _geminiApiKey = string.Empty;

    [ObservableProperty]
    private string _openAiApiKey = string.Empty;

    [ObservableProperty]
    private bool _goalFirstThinking = true;

    [ObservableProperty]
    private bool _requireConfirmationForHighRisk = true;

    [ObservableProperty]
    private string _newLocalModelName = string.Empty;

    [ObservableProperty]
    private string _localModelStatus = string.Empty;

    [ObservableProperty]
    private bool _isRefreshingModels;

    public ObservableCollection<string> AvailableLocalModels { get; } = new();
    private List<string> _savedLocalModels = [];

    public IReadOnlyList<ProviderMode> ProviderModes { get; } = Enum.GetValues<ProviderMode>();
    public IReadOnlyList<CloudBackend> CloudBackends { get; } = Enum.GetValues<CloudBackend>();

    public event Action<AppConfig>? ConfigSaved;

    public PreferencesViewModel(IConfigStore configStore)
    {
        _configStore = configStore;
        LoadFromConfig(_configStore.Load());
    }

    public void LoadFromConfig(AppConfig cfg)
    {
        ProviderMode = cfg.ProviderMode;
        CloudBackend = cfg.CloudBackend;
        LocalBaseUrl = cfg.LocalBaseUrl;
        LocalModel = cfg.LocalModel;
        LocalContextLength = cfg.LocalContextLength;
        LocalTemperature = cfg.LocalTemperature;
        CloudModel = cfg.CloudModel;
        GeminiApiKey = cfg.GeminiApiKey;
        OpenAiApiKey = cfg.OpenAiApiKey;
        GoalFirstThinking = cfg.GoalFirstThinking;
        RequireConfirmationForHighRisk = cfg.RequireConfirmationForHighRisk;
        _savedLocalModels = [.. cfg.SavedLocalModels];

        UpdateAvailableModels([]);
        _ = RefreshLocalModelsAsync();
    }

    private void UpdateAvailableModels(IReadOnlyList<string> installed)
    {
        var merged = LocalModelCatalogService.MergeModelLists(installed, _savedLocalModels, LocalModel);
        AvailableLocalModels.Clear();
        foreach (var model in merged)
            AvailableLocalModels.Add(model);
    }

    public AppConfig ToConfig() => new()
    {
        ProviderMode = ProviderMode,
        CloudBackend = CloudBackend,
        LocalBaseUrl = LocalBaseUrl.Trim(),
        LocalModel = LocalModel.Trim(),
        SavedLocalModels = [.. _savedLocalModels],
        LocalContextLength = Math.Clamp(LocalContextLength, 2048, 131072),
        LocalTemperature = Math.Clamp(LocalTemperature, 0.0, 2.0),
        CloudModel = CloudModel.Trim(),
        GeminiApiKey = GeminiApiKey.Trim(),
        OpenAiApiKey = OpenAiApiKey.Trim(),
        GoalFirstThinking = GoalFirstThinking,
        RequireConfirmationForHighRisk = RequireConfirmationForHighRisk
    };

    [RelayCommand]
    private async Task RefreshLocalModelsAsync()
    {
        if (IsRefreshingModels)
            return;

        IsRefreshingModels = true;
        LocalModelStatus = "Scanning local models...";
        try
        {
            var installed = await LocalModelCatalogService.FetchInstalledModelsAsync(LocalBaseUrl).ConfigureAwait(true);
            UpdateAvailableModels(installed);
            LocalModelStatus = installed.Count > 0
                ? $"Found {installed.Count} installed Ollama model(s)."
                : "Ollama not reachable or no models listed; showing saved models.";
        }
        finally
        {
            IsRefreshingModels = false;
        }
    }

    [RelayCommand]
    private void AddLocalModel()
    {
        var model = NewLocalModelName.Trim();
        if (string.IsNullOrEmpty(model))
        {
            LocalModelStatus = "Enter a model name first (e.g. qwen3:8b).";
            return;
        }

        if (!_savedLocalModels.Contains(model, StringComparer.OrdinalIgnoreCase))
            _savedLocalModels.Add(model);

        if (!AvailableLocalModels.Contains(model, StringComparer.OrdinalIgnoreCase))
            AvailableLocalModels.Add(model);

        LocalModel = model;
        NewLocalModelName = string.Empty;
        var cfg = ToConfig();
        _configStore.Save(cfg);
        ConfigSaved?.Invoke(cfg);
        LocalModelStatus = $"Added and selected '{model}'.";
    }

    [RelayCommand]
    private async Task PullLocalModelAsync()
    {
        var model = string.IsNullOrWhiteSpace(NewLocalModelName) ? LocalModel.Trim() : NewLocalModelName.Trim();
        if (string.IsNullOrEmpty(model))
        {
            LocalModelStatus = "Enter a model tag to pull (e.g. qwen3:8b).";
            return;
        }

        IsRefreshingModels = true;
        LocalModelStatus = $"Pulling '{model}' from Ollama...";
        try
        {
            var (ok, msg) = await LocalModelCatalogService.PullModelAsync(LocalBaseUrl, model).ConfigureAwait(true);
            LocalModelStatus = msg;
            if (ok)
            {
                if (!_savedLocalModels.Contains(model, StringComparer.OrdinalIgnoreCase))
                    _savedLocalModels.Add(model);
                var installed = await LocalModelCatalogService.FetchInstalledModelsAsync(LocalBaseUrl).ConfigureAwait(true);
                UpdateAvailableModels(installed);
                LocalModel = model;
                NewLocalModelName = string.Empty;
                var cfg = ToConfig();
                _configStore.Save(cfg);
                ConfigSaved?.Invoke(cfg);
            }
        }
        finally
        {
            IsRefreshingModels = false;
        }
    }

    [RelayCommand]
    private void Save()
    {
        var cfg = ToConfig();
        _configStore.Save(cfg);
        IsOpen = false;
        ConfigSaved?.Invoke(cfg);
    }

    [RelayCommand]
    private void Close() => IsOpen = false;
}
