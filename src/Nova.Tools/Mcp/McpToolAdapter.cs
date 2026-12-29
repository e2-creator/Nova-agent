using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;

namespace Nova.Tools.Mcp;

public sealed class McpToolAdapter : ITool
{
    private readonly McpClient _client;
    private readonly McpToolDescriptor _descriptor;

    public string Name { get; }
    public string Description { get; }
    public string Group { get; }
    public bool IsHighRisk => false;
    public JsonObject ParametersSchema => _descriptor.InputSchema;

    public McpToolAdapter(McpClient client, string serverName, McpToolDescriptor descriptor)
    {
        _client = client;
        _descriptor = descriptor;
        Name = BuildToolName(serverName, descriptor.Name);
        Description = $"[MCP:{serverName}] {descriptor.Description}".Trim();
        Group = MapServerGroup(serverName);
    }

    public static string BuildToolName(string serverName, string toolName)
    {
        static string Sanitize(string s) =>
            new(s.Trim().ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());

        return $"mcp_{Sanitize(serverName).Trim('_')}_{Sanitize(toolName).Trim('_')}";
    }

    public static string MapServerGroup(string serverName)
    {
        var lower = serverName.Trim().ToLowerInvariant();
        if (lower.Contains("browser", StringComparison.Ordinal) || lower.Contains("web", StringComparison.Ordinal))
            return "web";
        if (lower.Contains("file", StringComparison.Ordinal) || lower.Contains("doc", StringComparison.Ordinal))
            return "files_docs";
        if (lower.Contains("system", StringComparison.Ordinal) || lower.Contains("util", StringComparison.Ordinal))
            return "system_media";
        return "apps_windows";
    }

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        try
        {
            var (ok, text) = await _client.CallToolAsync(_descriptor.Name, arguments, ct).ConfigureAwait(false);
            var preview = text.Length > 80 ? text[..77] + "..." : text;
            return new ToolResult(ok, text, preview);
        }
        catch (Exception ex)
        {
            return new ToolResult(false, $"MCP tool '{Name}' failed: {ex.Message}", "MCP error");
        }
    }
}
