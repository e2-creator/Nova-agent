using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nova.Core.Models;

namespace Nova.App.ViewModels;

public sealed partial class ActivityDrawerViewModel : ObservableObject
{
    public ObservableCollection<ActivityStepEntry> Steps { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private int _totalTokens;

    [ObservableProperty]
    private string _latencyLabel = "0 ms";

    [ObservableProperty]
    private string _statusSummary = "Ready";

    [RelayCommand]
    private void Close() => IsOpen = false;
}
