using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Nova.App.ViewModels;

public sealed record PaletteCommandItem(string Title, string Shortcut, Action Execute);

public sealed partial class CommandPaletteViewModel : ObservableObject
{
    private readonly List<PaletteCommandItem> _allCommands = [];

    public ObservableCollection<PaletteCommandItem> FilteredCommands { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    public void RegisterCommands(IEnumerable<PaletteCommandItem> commands)
    {
        _allCommands.Clear();
        _allCommands.AddRange(commands);
        ApplyFilter();
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        FilteredCommands.Clear();
        var q = SearchQuery.Trim();
        var items = string.IsNullOrEmpty(q)
            ? _allCommands
            : _allCommands.Where(c => c.Title.Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var item in items)
            FilteredCommands.Add(item);
    }

    [RelayCommand]
    private void RunItem(PaletteCommandItem item)
    {
        IsOpen = false;
        SearchQuery = string.Empty;
        item.Execute();
    }

    [RelayCommand]
    private void Close()
    {
        IsOpen = false;
        SearchQuery = string.Empty;
    }
}
