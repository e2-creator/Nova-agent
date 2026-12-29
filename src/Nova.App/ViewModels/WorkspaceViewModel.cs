using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Nova.App.ViewModels;

public sealed record WorkspaceFileItem(string Name, string FullPath, string SizeLabel, DateTime ModifiedAt);

public sealed partial class WorkspaceViewModel : ObservableObject
{
    public ObservableCollection<WorkspaceFileItem> Files { get; } = [];

    [ObservableProperty]
    private string _currentFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    [ObservableProperty]
    private WorkspaceFileItem? _selectedFile;

    [ObservableProperty]
    private string _previewText = "Select a file or capture a screenshot to inspect it here.";

    [ObservableProperty]
    private Bitmap? _previewBitmap;

    [ObservableProperty]
    private bool _hasImagePreview;

    public WorkspaceViewModel()
    {
        Refresh();
    }

    partial void OnSelectedFileChanged(WorkspaceFileItem? value)
    {
        if (value is null) return;
        LoadPreview(value.FullPath);
    }

    [RelayCommand]
    public void Refresh()
    {
        Files.Clear();
        if (!Directory.Exists(CurrentFolder))
            return;

        try
        {
            foreach (var file in new DirectoryInfo(CurrentFolder).EnumerateFiles().OrderByDescending(f => f.LastWriteTimeUtc).Take(60))
            {
                var sizeLabel = file.Length >= 1024 * 1024
                    ? $"{file.Length / (1024.0 * 1024):F1} MB"
                    : $"{file.Length / 1024.0:F1} KB";
                Files.Add(new WorkspaceFileItem(file.Name, file.FullName, sizeLabel, file.LastWriteTime));
            }
        }
        catch (Exception ex)
        {
            PreviewText = $"Unable to list folder '{CurrentFolder}': {ex.Message}";
        }
    }

    public void SelectAndPreviewPath(string path)
    {
        if (!File.Exists(path)) return;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !string.Equals(dir, CurrentFolder, StringComparison.OrdinalIgnoreCase))
        {
            CurrentFolder = dir;
            Refresh();
        }
        SelectedFile = Files.FirstOrDefault(f => string.Equals(f.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (SelectedFile is null)
            LoadPreview(path);
    }

    private void LoadPreview(string path)
    {
        PreviewBitmap?.Dispose();
        PreviewBitmap = null;
        HasImagePreview = false;

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp")
        {
            try
            {
                PreviewBitmap = new Bitmap(path);
                HasImagePreview = true;
                PreviewText = Path.GetFileName(path);
                return;
            }
            catch
            {
                // Fall back to text preview metadata
            }
        }

        try
        {
            var text = File.ReadAllText(path);
            PreviewText = text.Length > 12_000 ? text[..12_000] + "\n... [truncated]" : text;
        }
        catch (Exception ex)
        {
            PreviewText = $"Unable to preview '{Path.GetFileName(path)}': {ex.Message}";
        }
    }
}
