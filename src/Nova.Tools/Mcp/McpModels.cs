using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Nova.Tools.Mcp;

public sealed class McpServerConfig
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("command")]
    public string Command { get; set; } = string.Empty;

    [JsonPropertyName("args")]
    public List<string> Args { get; set; } = [];

    [JsonPropertyName("workingDirectory")]
    public string? WorkingDirectory { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("env")]
    public Dictionary<string, string>? Env { get; set; }
}

public sealed class McpConfigFile
{
    [JsonPropertyName("servers")]
    public List<McpServerConfig> Servers { get; set; } = [];
}

public sealed record McpToolDescriptor(
    string Name,
    string Description,
    JsonObject InputSchema);
