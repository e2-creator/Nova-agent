using System.Diagnostics;
using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;

namespace Nova.Tools.Tools;

internal static class PathResolver
{
    public static string ResolveUserPath(string rawPath)
    {
        var trimmed = rawPath.Trim();
        var lower = trimmed.ToLowerInvariant();
        return lower switch
        {
            "downloads" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            _ => Environment.ExpandEnvironmentVariables(trimmed)
        };
    }
}

public sealed class OpenPathTool : ITool
{
    public string Name => "open_path";
    public string Description => "Open a local folder or file in File Explorer or its default application (supports aliases like 'Downloads', 'Desktop', 'Documents').";
    public string Group => "files_docs";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["path"] = new JsonObject { ["type"] = "string", ["description"] = "Folder or file path to open." }
        },
        ["required"] = new JsonArray("path")
    };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var raw = arguments["path"]?.ToString() ?? string.Empty;
        var resolved = PathResolver.ResolveUserPath(raw);
        if (!Directory.Exists(resolved) && !File.Exists(resolved))
            return Task.FromResult(new ToolResult(false, $"Path not found: {resolved}", $"Missing: {resolved}"));

        Process.Start(new ProcessStartInfo(resolved) { UseShellExecute = true });
        return Task.FromResult(new ToolResult(true, $"Opened '{resolved}'.", $"Opened {Path.GetFileName(resolved)}", LastFilePath: resolved));
    }
}

public sealed class ListFilesTool : ITool
{
    public string Name => "list_files";
    public string Description => "List files and folders inside a directory, sorted by most recently modified.";
    public string Group => "files_docs";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["path"] = new JsonObject { ["type"] = "string", ["description"] = "Directory path (default: Downloads)." },
            ["limit"] = new JsonObject { ["type"] = "integer", ["description"] = "Maximum entries to return (default: 25)." }
        }
    };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var raw = arguments["path"]?.ToString() ?? "downloads";
        var dir = PathResolver.ResolveUserPath(raw);
        var limit = arguments["limit"]?.GetValue<int>() ?? 25;

        if (!Directory.Exists(dir))
            return Task.FromResult(new ToolResult(false, $"Directory not found: {dir}", "Missing directory"));

        var entries = new DirectoryInfo(dir)
            .EnumerateFileSystemInfos()
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(Math.Clamp(limit, 1, 100))
            .Select(f =>
            {
                var size = f is FileInfo fi ? $"{fi.Length / 1024.0:F1} KB" : "<DIR>";
                return $"{f.Name} | {size} | {f.LastWriteTime:yyyy-MM-dd HH:mm}";
            })
            .ToList();

        var summary = entries.Count == 0 ? "Directory is empty." : string.Join(Environment.NewLine, entries);
        return Task.FromResult(new ToolResult(true, summary, $"{entries.Count} item(s) in {Path.GetFileName(dir)}"));
    }
}

public sealed class ReadFileTool : ITool
{
    public string Name => "read_file";
    public string Description => "Read the text contents of a local file (truncated safely to 16 KB).";
    public string Group => "files_docs";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["path"] = new JsonObject { ["type"] = "string", ["description"] = "File path to read." }
        },
        ["required"] = new JsonArray("path")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var raw = arguments["path"]?.ToString() ?? string.Empty;
        var path = PathResolver.ResolveUserPath(raw);
        if (!File.Exists(path))
            return new ToolResult(false, $"File not found: {path}", "Missing file");

        var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        if (text.Length > 16_000)
            text = text[..16_000] + "\n... [truncated]";

        return new ToolResult(true, text, $"Read {Path.GetFileName(path)}", LastFilePath: path);
    }
}

public sealed class WriteFileTool : ITool
{
    public string Name => "write_file";
    public string Description => "Write text content to a local file, creating parent directories if needed.";
    public string Group => "files_docs";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["path"] = new JsonObject { ["type"] = "string", ["description"] = "Target file path." },
            ["content"] = new JsonObject { ["type"] = "string", ["description"] = "Text content to write." }
        },
        ["required"] = new JsonArray("path", "content")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var raw = arguments["path"]?.ToString() ?? string.Empty;
        var content = arguments["content"]?.ToString() ?? string.Empty;
        var path = PathResolver.ResolveUserPath(raw);

        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        await File.WriteAllTextAsync(path, content, ct).ConfigureAwait(false);
        return new ToolResult(true, $"Saved file to '{path}'.", $"Saved {Path.GetFileName(path)}", LastFilePath: path, WorkspacePreviewPath: path);
    }
}

public sealed class PresentInWorkspaceTool : ITool
{
    public string Name => "present_in_workspace";
    public string Description => "Select and preview a local file or screenshot inside Nova's Workspace pane.";
    public string Group => "files_docs";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["path"] = new JsonObject { ["type"] = "string", ["description"] = "Path to the file or image to preview." }
        },
        ["required"] = new JsonArray("path")
    };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var raw = arguments["path"]?.ToString() ?? string.Empty;
        var path = PathResolver.ResolveUserPath(raw);
        if (!File.Exists(path))
            return Task.FromResult(new ToolResult(false, $"File not found: {path}", "Missing preview file"));

        return Task.FromResult(new ToolResult(
            true,
            $"Presented '{Path.GetFileName(path)}' in Workspace.",
            $"Workspace: {Path.GetFileName(path)}",
            LastFilePath: path,
            WorkspacePreviewPath: path));
    }
}
