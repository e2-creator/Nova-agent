using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Core.Planning;

namespace Nova.Providers;

public sealed class OpenAiCompatibleProvider : ILlmStreamingProvider
{
    private readonly HttpClient _http;
    private readonly bool _isCloudOpenAi;

    public string Name => _isCloudOpenAi ? "openai" : "local";

    public OpenAiCompatibleProvider(HttpClient http, bool isCloudOpenAi = false)
    {
        _http = http;
        _isCloudOpenAi = isCloudOpenAi;
    }

    public static JsonObject BuildRequestPayload(
        string systemPrompt,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        AppConfig config,
        bool isCloudOpenAi)
    {
        var baseUrl = (isCloudOpenAi ? "https://api.openai.com/v1" : config.LocalBaseUrl).TrimEnd('/');
        var model = isCloudOpenAi ? config.CloudModel : config.LocalModel;
        var isDirectMode = !isCloudOpenAi && systemPrompt.Contains("DIRECT EXECUTION MODE", StringComparison.Ordinal);
        var isPureText = tools.Count == 0 && !systemPrompt.Contains("GOAL-FIRST PLANNING", StringComparison.Ordinal);

        var effectiveSystemPrompt = (!isCloudOpenAi && baseUrl.Contains("11434", StringComparison.OrdinalIgnoreCase) && (isDirectMode || isPureText))
            ? systemPrompt + "\n/no_think"
            : systemPrompt;

        var msgArray = new JsonArray
        {
            new JsonObject
            {
                ["role"] = "system",
                ["content"] = effectiveSystemPrompt
            }
        };

        foreach (var msg in messages)
        {
            var obj = new JsonObject { ["role"] = msg.Role };
            if (msg.Role == "tool" && !string.IsNullOrEmpty(msg.ToolCallId))
            {
                obj["tool_call_id"] = msg.ToolCallId;
                obj["content"] = msg.Content;
            }
            else if (msg.ToolCalls is { Count: > 0 })
            {
                obj["content"] = string.IsNullOrEmpty(msg.Content) ? null : msg.Content;
                var tcArray = new JsonArray();
                foreach (var tc in msg.ToolCalls)
                {
                    tcArray.Add(new JsonObject
                    {
                        ["id"] = tc.CallId,
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = tc.ToolName,
                            ["arguments"] = tc.Arguments.ToJsonString()
                        }
                    });
                }
                obj["tool_calls"] = tcArray;
            }
            else
            {
                obj["content"] = msg.Content;
            }
            msgArray.Add(obj);

            if (!string.IsNullOrEmpty(msg.ImageBase64))
            {
                var mime = string.IsNullOrWhiteSpace(msg.ImageMimeType) ? "image/png" : msg.ImageMimeType;
                msgArray.Add(new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = "Visual screenshot captured by the tool above:" },
                        new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject
                            {
                                ["url"] = $"data:{mime};base64,{msg.ImageBase64}"
                            }
                        }
                    }
                });
            }
        }

        var localTemp = Math.Clamp(config.LocalTemperature, 0.0, 2.0);
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = msgArray,
            ["temperature"] = isCloudOpenAi ? 0.2 : localTemp,
            ["max_tokens"] = isCloudOpenAi ? 2048 : (isDirectMode ? 450 : 1600)
        };

        if (!isCloudOpenAi && baseUrl.Contains("11434", StringComparison.OrdinalIgnoreCase))
        {
            var maxCtx = isPureText ? Math.Min(config.LocalContextLength, 8192) : config.LocalContextLength;
            var numCtx = Math.Clamp(maxCtx, 2048, 131072);
            payload["keep_alive"] = "10m";
            if (isDirectMode || isPureText)
                payload["think"] = false;
            payload["options"] = new JsonObject
            {
                ["num_ctx"] = numCtx,
                ["temperature"] = localTemp
            };
        }

        if (tools.Count > 0)
        {
            var toolArray = new JsonArray();
            foreach (var tool in tools)
            {
                toolArray.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = tool.ParametersSchema.DeepClone()
                    }
                });
            }
            payload["tools"] = toolArray;
            payload["tool_choice"] = "auto";
        }

        return payload;
    }

    public static async Task WarmUpLocalModelAsync(HttpClient http, AppConfig config, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(config.LocalBaseUrl) || string.IsNullOrWhiteSpace(config.LocalModel))
            return;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));

            var baseUrl = config.LocalBaseUrl.TrimEnd('/');
            var url = $"{baseUrl}/chat/completions";
            var payload = new JsonObject
            {
                ["model"] = config.LocalModel,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "user", ["content"] = "hi" }
                },
                ["max_tokens"] = 1,
                ["stream"] = false
            };

            if (baseUrl.Contains("11434", StringComparison.OrdinalIgnoreCase))
            {
                payload["keep_alive"] = "10m";
                payload["think"] = false;
                payload["options"] = new JsonObject
                {
                    ["num_ctx"] = Math.Clamp(config.LocalContextLength, 2048, 131072)
                };
            }

            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            using var _ = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Warmup is best-effort; ignore if local server is offline at app startup.
        }
    }

    public Task<AgentStep> GenerateAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        AppConfig config,
        CancellationToken ct = default) =>
        GenerateStreamingAsync(systemPrompt, messages, tools, config, onTextDelta: null, ct);

    public async Task<AgentStep> GenerateStreamingAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        AppConfig config,
        Action<string>? onTextDelta,
        CancellationToken ct = default)
    {
        var baseUrl = (_isCloudOpenAi ? "https://api.openai.com/v1" : config.LocalBaseUrl).TrimEnd('/');
        var model = _isCloudOpenAi ? config.CloudModel : config.LocalModel;
        var backendLabel = $"{Name}:{model}";
        var url = $"{baseUrl}/chat/completions";
        var payload = BuildRequestPayload(systemPrompt, messages, tools, config, _isCloudOpenAi);
        payload["stream"] = true;

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };

        if (_isCloudOpenAi && !string.IsNullOrWhiteSpace(config.OpenAiApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.OpenAiApiKey.Trim());

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new HttpRequestException($"OpenAI-compatible endpoint returned {(int)resp.StatusCode}: {errBody}");
        }

        var mediaType = resp.Content.Headers.ContentType?.MediaType;
        if (string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            return await ParseStreamingResponseAsync(stream, backendLabel, onTextDelta, ct).ConfigureAwait(false);
        }

        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseNonStreamingResponse(raw, backendLabel);
    }

    private static AgentStep ParseNonStreamingResponse(string raw, string backendLabel)
    {
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        var choice = root.GetProperty("choices")[0];
        var messageEl = choice.GetProperty("message");

        var rawContent = messageEl.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String
            ? cEl.GetString() ?? string.Empty
            : string.Empty;

        var reasoningContent = messageEl.TryGetProperty("reasoning_content", out var rEl) && rEl.ValueKind == JsonValueKind.String
            ? rEl.GetString() ?? string.Empty
            : string.Empty;

        var (thinkParts, cleanedContent) = ThinkTagParser.SplitThinkTags(rawContent);
        var combinedThinking = string.Join(
            Environment.NewLine,
            new[] { reasoningContent }.Concat(thinkParts).Where(s => !string.IsNullOrWhiteSpace(s)));

        var actions = new List<PlannedAction>();
        if (messageEl.TryGetProperty("tool_calls", out var tcEl) && tcEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in tcEl.EnumerateArray())
            {
                var callId = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? Guid.NewGuid().ToString("N")[..8] : Guid.NewGuid().ToString("N")[..8];
                var fn = item.GetProperty("function");
                var name = fn.GetProperty("name").GetString() ?? string.Empty;
                var argsRaw = fn.TryGetProperty("arguments", out var aEl) ? aEl.GetString() : "{}";
                var argsObj = ParseArguments(argsRaw);
                if (!string.IsNullOrEmpty(name))
                    actions.Add(new PlannedAction(callId, name, argsObj));
            }
        }

        var inputTokens = 0;
        var outputTokens = 0;
        if (root.TryGetProperty("usage", out var usageEl))
        {
            if (usageEl.TryGetProperty("prompt_tokens", out var pt)) inputTokens = pt.GetInt32();
            if (usageEl.TryGetProperty("completion_tokens", out var ctEl)) outputTokens = ctEl.GetInt32();
        }

        return new AgentStep(
            cleanedContent,
            actions,
            inputTokens,
            outputTokens,
            combinedThinking,
            backendLabel);
    }

    private static async Task<AgentStep> ParseStreamingResponseAsync(
        Stream stream,
        string backendLabel,
        Action<string>? onTextDelta,
        CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var contentSb = new StringBuilder();
        var reasoningSb = new StringBuilder();
        var toolCalls = new SortedDictionary<int, (string Id, StringBuilder Name, StringBuilder Args)>();
        var inputTokens = 0;
        var outputTokens = 0;
        var insideThink = false;

        while (!reader.EndOfStream)
        {
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
                break;

            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;

            var data = line["data:".Length..].Trim();
            if (string.IsNullOrEmpty(data) || data == "[DONE]")
                break;

            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;

            if (root.TryGetProperty("usage", out var usageEl) && usageEl.ValueKind == JsonValueKind.Object)
            {
                if (usageEl.TryGetProperty("prompt_tokens", out var pt) && pt.ValueKind == JsonValueKind.Number)
                    inputTokens = pt.GetInt32();
                if (usageEl.TryGetProperty("completion_tokens", out var ctEl) && ctEl.ValueKind == JsonValueKind.Number)
                    outputTokens = ctEl.GetInt32();
            }

            if (!root.TryGetProperty("choices", out var choicesEl) || choicesEl.ValueKind != JsonValueKind.Array || choicesEl.GetArrayLength() == 0)
                continue;

            var choice = choicesEl[0];
            if (!choice.TryGetProperty("delta", out var deltaEl) || deltaEl.ValueKind != JsonValueKind.Object)
                continue;

            if (deltaEl.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String)
            {
                var chunk = cEl.GetString() ?? string.Empty;
                contentSb.Append(chunk);

                if (onTextDelta is not null && !string.IsNullOrEmpty(chunk))
                {
                    if (chunk.Contains("<think>", StringComparison.OrdinalIgnoreCase))
                        insideThink = true;
                    if (!insideThink)
                        onTextDelta(chunk);
                    if (chunk.Contains("</think>", StringComparison.OrdinalIgnoreCase))
                        insideThink = false;
                }
            }

            if (deltaEl.TryGetProperty("reasoning_content", out var rEl) && rEl.ValueKind == JsonValueKind.String)
                reasoningSb.Append(rEl.GetString());
            else if (deltaEl.TryGetProperty("reasoning", out var rAltEl) && rAltEl.ValueKind == JsonValueKind.String)
                reasoningSb.Append(rAltEl.GetString());

            if (deltaEl.TryGetProperty("tool_calls", out var tcEl) && tcEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in tcEl.EnumerateArray())
                {
                    var index = item.TryGetProperty("index", out var idxEl) && idxEl.ValueKind == JsonValueKind.Number
                        ? idxEl.GetInt32()
                        : 0;

                    if (!toolCalls.TryGetValue(index, out var entry))
                    {
                        entry = (Guid.NewGuid().ToString("N")[..8], new StringBuilder(), new StringBuilder());
                        toolCalls[index] = entry;
                    }

                    if (item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                    {
                        var idStr = idEl.GetString();
                        if (!string.IsNullOrEmpty(idStr))
                            entry = (idStr, entry.Name, entry.Args);
                        toolCalls[index] = entry;
                    }

                    if (item.TryGetProperty("function", out var fnEl) && fnEl.ValueKind == JsonValueKind.Object)
                    {
                        if (fnEl.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                            entry.Name.Append(nameEl.GetString());
                        if (fnEl.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind == JsonValueKind.String)
                            entry.Args.Append(argsEl.GetString());
                    }
                }
            }
        }

        var rawContent = contentSb.ToString();
        var reasoningContent = reasoningSb.ToString();
        var (thinkParts, cleanedContent) = ThinkTagParser.SplitThinkTags(rawContent);
        var combinedThinking = string.Join(
            Environment.NewLine,
            new[] { reasoningContent }.Concat(thinkParts).Where(s => !string.IsNullOrWhiteSpace(s)));

        var actions = new List<PlannedAction>();
        foreach (var (_, entry) in toolCalls)
        {
            var name = entry.Name.ToString();
            if (!string.IsNullOrEmpty(name))
                actions.Add(new PlannedAction(entry.Id, name, ParseArguments(entry.Args.ToString())));
        }

        return new AgentStep(
            cleanedContent,
            actions,
            inputTokens,
            outputTokens,
            combinedThinking,
            backendLabel);
    }

    private static JsonObject ParseArguments(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new JsonObject();
        try
        {
            return JsonNode.Parse(raw)?.AsObject() ?? new JsonObject();
        }
        catch
        {
            return new JsonObject();
        }
    }
}
