using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nova.Tools.Mcp;

public sealed class McpClient : IDisposable
{
    private readonly McpServerConfig _config;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly ConcurrentQueue<string> _recentStderr = new();
    private Process? _process;
    private int _nextId = 1;
    private bool _initialized;

    public string ServerName => _config.Name;

    public McpClient(McpServerConfig config)
    {
        _config = config;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized && _process is { HasExited: false })
            return;

        StartProcess();

        var initParams = new JsonObject
        {
            ["protocolVersion"] = "2024-11-05",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject
            {
                ["name"] = "Nova",
                ["version"] = "1.0.0"
            }
        };

        await SendRequestAsync("initialize", initParams, ct).ConfigureAwait(false);
        await SendNotificationAsync("notifications/initialized", new JsonObject(), ct).ConfigureAwait(false);
        _initialized = true;
    }

    public async Task<IReadOnlyList<McpToolDescriptor>> ListToolsAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        var responseJson = await SendRequestAsync("tools/list", new JsonObject(), ct).ConfigureAwait(false);
        return ParseToolsListResponse(responseJson);
    }

    public async Task<(bool Success, string Text)> CallToolAsync(string toolName, JsonObject arguments, CancellationToken ct = default)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await InitializeAsync(ct).ConfigureAwait(false);
                var callParams = new JsonObject
                {
                    ["name"] = toolName,
                    ["arguments"] = arguments.DeepClone()
                };

                var responseJson = await SendRequestAsync("tools/call", callParams, ct).ConfigureAwait(false);
                return ParseToolCallResponse(responseJson);
            }
            catch (Exception ex) when (attempt == 0 && ex is IOException or InvalidOperationException or EndOfStreamException)
            {
                ResetProcess();
            }
        }

        return (false, $"MCP server '{_config.Name}' failed after restart. {GetRecentStderrSummary()}".Trim());
    }

    public static IReadOnlyList<McpToolDescriptor> ParseToolsListResponse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        var root = JsonNode.Parse(json);
        var tools = root?["result"]?["tools"] as JsonArray;
        if (tools is null)
            return [];

        var list = new List<McpToolDescriptor>();
        foreach (var item in tools)
        {
            var name = item?["name"]?.ToString()?.Trim();
            if (string.IsNullOrEmpty(name))
                continue;

            var desc = item?["description"]?.ToString()?.Trim() ?? string.Empty;
            var schema = item?["inputSchema"]?.AsObject().DeepClone().AsObject()
                ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };

            list.Add(new McpToolDescriptor(name, desc, schema));
        }

        return list;
    }

    public static (bool Success, string Text) ParseToolCallResponse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (false, "Empty MCP tool response.");

        var root = JsonNode.Parse(json);
        if (root?["error"] is JsonObject errObj)
        {
            var msg = errObj["message"]?.ToString() ?? "Unknown MCP error.";
            return (false, msg);
        }

        var result = root?["result"];
        if (result is null)
            return (false, "Missing MCP result payload.");

        var isError = result["isError"]?.GetValue<bool>() ?? false;
        var content = result["content"] as JsonArray;
        if (content is null || content.Count == 0)
            return (!isError, isError ? "MCP tool returned an error." : "Done.");

        var parts = new List<string>();
        foreach (var item in content)
        {
            var text = item?["text"]?.ToString();
            if (!string.IsNullOrEmpty(text))
                parts.Add(text);
        }

        var combined = parts.Count > 0 ? string.Join(Environment.NewLine, parts) : result.ToJsonString();
        return (!isError, combined);
    }

    private string GetRecentStderrSummary() =>
        _recentStderr.IsEmpty ? string.Empty : $"Stderr: {string.Join(" | ", _recentStderr)}";

    private void StartProcess()
    {
        if (_process is { HasExited: false })
            return;

        var psi = new ProcessStartInfo
        {
            FileName = _config.Command,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8
        };

        if (!string.IsNullOrWhiteSpace(_config.WorkingDirectory) && Directory.Exists(_config.WorkingDirectory))
            psi.WorkingDirectory = _config.WorkingDirectory;

        foreach (var arg in _config.Args)
        {
            var resolved = arg;
            if (!Path.IsPathRooted(resolved) && !string.IsNullOrWhiteSpace(psi.WorkingDirectory))
            {
                var candidate = Path.Combine(psi.WorkingDirectory, resolved);
                if (File.Exists(candidate))
                    resolved = candidate;
            }
            psi.ArgumentList.Add(resolved);
        }

        if (_config.Env is not null)
        {
            foreach (var kv in _config.Env)
                psi.Environment[kv.Key] = kv.Value;
        }

        var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start MCP server '{_config.Name}'.");
        proc.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data))
                return;
            _recentStderr.Enqueue(e.Data.Trim());
            while (_recentStderr.Count > 5)
                _recentStderr.TryDequeue(out string? _);
        };
        proc.BeginErrorReadLine();
        _process = proc;
    }

    private void ResetProcess()
    {
        _initialized = false;
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ignore cleanup errors
        }
        finally
        {
            _process?.Dispose();
            _process = null;
        }
    }

    private async Task<string> SendRequestAsync(string method, JsonObject @params, CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_process is null || _process.HasExited)
                throw new InvalidOperationException($"MCP server '{_config.Name}' is not running. {GetRecentStderrSummary()}".Trim());

            var id = Interlocked.Increment(ref _nextId);
            var req = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = @params
            };

            await _process.StandardInput.WriteLineAsync(req.ToJsonString().AsMemory(), ct).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);

            while (true)
            {
                var line = await _process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    throw new EndOfStreamException($"MCP server '{_config.Name}' closed stdout. {GetRecentStderrSummary()}".Trim());

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var node = JsonNode.Parse(line);
                if (node?["id"]?.GetValue<int>() == id)
                    return line;
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task SendNotificationAsync(string method, JsonObject @params, CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_process is null || _process.HasExited)
                return;

            var note = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = @params
            };

            await _process.StandardInput.WriteLineAsync(note.ToJsonString().AsMemory(), ct).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public void Dispose()
    {
        ResetProcess();
        _ioLock.Dispose();
    }
}
