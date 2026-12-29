using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Nova.Core.Interfaces;

namespace Nova.Tools.Mcp;

public sealed class McpToolsCacheEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("inputSchema")]
    public JsonObject InputSchema { get; set; } = new() { ["type"] = "object", ["properties"] = new JsonObject() };
}

public sealed class McpToolsCacheFile
{
    [JsonPropertyName("servers")]
    public Dictionary<string, List<McpToolsCacheEntry>> Servers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class McpRegistryLoader
{
    public static McpConfigFile ParseConfigJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new McpConfigFile();

        return JsonSerializer.Deserialize<McpConfigFile>(json) ?? new McpConfigFile();
    }

    public static string SerializeCache(IReadOnlyDictionary<string, IReadOnlyList<McpToolDescriptor>> serverTools)
    {
        var cache = new McpToolsCacheFile();
        foreach (var kv in serverTools)
        {
            cache.Servers[kv.Key] = kv.Value
                .Select(t => new McpToolsCacheEntry
                {
                    Name = t.Name,
                    Description = t.Description,
                    InputSchema = t.InputSchema.DeepClone().AsObject()
                })
                .ToList();
        }
        return JsonSerializer.Serialize(cache, new JsonSerializerOptions { WriteIndented = true });
    }

    public static Dictionary<string, IReadOnlyList<McpToolDescriptor>> ParseCacheJson(string json)
    {
        var result = new Dictionary<string, IReadOnlyList<McpToolDescriptor>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
            return result;

        try
        {
            var cache = JsonSerializer.Deserialize<McpToolsCacheFile>(json);
            if (cache?.Servers is null)
                return result;

            foreach (var kv in cache.Servers)
            {
                result[kv.Key] = kv.Value
                    .Select(e => new McpToolDescriptor(
                        e.Name,
                        e.Description,
                        e.InputSchema.DeepClone().AsObject()))
                    .ToList();
            }
        }
        catch
        {
            // Ignore corrupt cache
        }
        return result;
    }

    public static string? ResolveConfigPath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
            return explicitPath;

        var appDataPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Nova",
            "mcp_servers.json");
        if (File.Exists(appDataPath))
            return appDataPath;

        var baseDirPath = Path.Combine(AppContext.BaseDirectory, "mcp_servers.json");
        if (File.Exists(baseDirPath))
            return baseDirPath;

        var cwdPath = Path.Combine(Directory.GetCurrentDirectory(), "mcp_servers.json");
        if (File.Exists(cwdPath))
            return cwdPath;

        return null;
    }

    public static IReadOnlyList<ITool> DiscoverTools(string? explicitConfigPath = null, int perServerTimeoutMs = 1500) =>
        DiscoverToolsAsync(explicitConfigPath, perServerTimeoutMs).GetAwaiter().GetResult();

    public static async Task<IReadOnlyList<ITool>> DiscoverToolsAsync(
        string? explicitConfigPath = null,
        int perServerTimeoutMs = 1500,
        CancellationToken ct = default)
    {
        var path = ResolveConfigPath(explicitConfigPath);
        if (path is null)
            return [];

        McpConfigFile cfg;
        try
        {
            cfg = ParseConfigJson(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false));
        }
        catch
        {
            return [];
        }

        var enabledServers = cfg.Servers
            .Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.Name) && !string.IsNullOrWhiteSpace(s.Command))
            .ToList();

        if (enabledServers.Count == 0)
            return [];

        var baseDir = Path.GetDirectoryName(path) ?? AppContext.BaseDirectory;
        var cachePath = Path.Combine(baseDir, "mcp_tools_cache.json");
        var cachedMap = File.Exists(cachePath) && File.GetLastWriteTimeUtc(cachePath) >= File.GetLastWriteTimeUtc(path)
            ? ParseCacheJson(await File.ReadAllTextAsync(cachePath, ct).ConfigureAwait(false))
            : new Dictionary<string, IReadOnlyList<McpToolDescriptor>>(StringComparer.OrdinalIgnoreCase);

        var tools = new List<ITool>();
        var discoveredForCache = new Dictionary<string, IReadOnlyList<McpToolDescriptor>>(StringComparer.OrdinalIgnoreCase);
        var toProbe = new List<(McpServerConfig Config, McpClient Client)>();

        foreach (var server in enabledServers)
        {
            var normalized = new McpServerConfig
            {
                Name = server.Name,
                Command = server.Command,
                Args = [.. server.Args],
                WorkingDirectory = string.IsNullOrWhiteSpace(server.WorkingDirectory)
                    ? baseDir
                    : Path.IsPathRooted(server.WorkingDirectory)
                        ? server.WorkingDirectory
                        : Path.GetFullPath(Path.Combine(baseDir, server.WorkingDirectory)),
                Enabled = server.Enabled,
                Env = server.Env
            };

            var client = new McpClient(normalized);
            if (cachedMap.TryGetValue(normalized.Name, out var cachedTools) && cachedTools.Count > 0)
            {
                // Register lazily from cache — zero startup subprocess spawn
                discoveredForCache[normalized.Name] = cachedTools;
                foreach (var desc in cachedTools)
                    tools.Add(new McpToolAdapter(client, normalized.Name, desc));
            }
            else
            {
                toProbe.Add((normalized, client));
            }
        }

        if (toProbe.Count > 0)
        {
            var tasks = toProbe.Select(async item =>
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(perServerTimeoutMs);
                    var list = await item.Client.ListToolsAsync(cts.Token).ConfigureAwait(false);
                    return (item.Config.Name, item.Client, Tools: list);
                }
                catch
                {
                    item.Client.Dispose();
                    return (item.Config.Name, item.Client, Tools: (IReadOnlyList<McpToolDescriptor>)[]);
                }
            });

            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            foreach (var r in results)
            {
                if (r.Tools.Count == 0)
                    continue;
                discoveredForCache[r.Name] = r.Tools;
                foreach (var desc in r.Tools)
                    tools.Add(new McpToolAdapter(r.Client, r.Name, desc));
            }

            if (discoveredForCache.Count > 0)
            {
                try
                {
                    await File.WriteAllTextAsync(cachePath, SerializeCache(discoveredForCache), ct).ConfigureAwait(false);
                }
                catch
                {
                    // Cache write is best-effort
                }
            }
        }

        return tools;
    }
}
