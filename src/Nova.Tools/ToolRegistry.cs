using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;

namespace Nova.Tools;

public sealed class ToolRegistry : IToolRegistry
{
    private readonly Dictionary<string, ITool> _tools;

    public IReadOnlyList<ITool> AllTools { get; }

    public ToolRegistry(IEnumerable<ITool> tools)
    {
        var list = tools.ToList();
        AllTools = list;
        _tools = list.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
    }

    public ITool? Find(string name)
        => _tools.TryGetValue(name, out var tool) ? tool : null;

    public async Task<ToolResult> ExecuteAsync(string toolName, JsonObject arguments, CancellationToken ct = default)
    {
        if (!_tools.TryGetValue(toolName, out var tool))
            return new ToolResult(false, $"Unknown tool '{toolName}'.", $"Unknown tool: {toolName}");

        try
        {
            return await tool.ExecuteAsync(arguments, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new ToolResult(false, $"Tool '{toolName}' failed: {ex.Message}", $"{toolName} error");
        }
    }
}
