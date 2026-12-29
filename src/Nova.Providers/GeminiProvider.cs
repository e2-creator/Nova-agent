using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Core.Planning;

namespace Nova.Providers;

public sealed class GeminiProvider : ILlmStreamingProvider
{
    private readonly HttpClient _http;

    public string Name => "gemini";

    public GeminiProvider(HttpClient http)
    {
        _http = http;
    }

    public static JsonObject BuildRequestPayload(
        string systemPrompt,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools)
    {
        var contents = new JsonArray();
        foreach (var msg in messages)
        {
            var role = msg.Role == "assistant" ? "model" : "user";
            var parts = new JsonArray();

            if (msg.Role == "tool")
            {
                parts.Add(new JsonObject
                {
                    ["functionResponse"] = new JsonObject
                    {
                        ["name"] = msg.ToolCallId ?? "tool",
                        ["response"] = new JsonObject { ["result"] = msg.Content }
                    }
                });
            }
            else if (msg.ToolCalls is { Count: > 0 })
            {
                if (!string.IsNullOrWhiteSpace(msg.Content))
                    parts.Add(new JsonObject { ["text"] = msg.Content });

                foreach (var tc in msg.ToolCalls)
                {
                    parts.Add(new JsonObject
                    {
                        ["functionCall"] = new JsonObject
                        {
                            ["name"] = tc.ToolName,
                            ["args"] = tc.Arguments.DeepClone()
                        }
                    });
                }
            }
            else
            {
                parts.Add(new JsonObject { ["text"] = msg.Content });
            }

            contents.Add(new JsonObject
            {
                ["role"] = role,
                ["parts"] = parts
            });

            if (!string.IsNullOrEmpty(msg.ImageBase64))
            {
                var mime = string.IsNullOrWhiteSpace(msg.ImageMimeType) ? "image/png" : msg.ImageMimeType;
                contents.Add(new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = new JsonArray
                    {
                        new JsonObject { ["text"] = "Visual screenshot captured by the tool above:" },
                        new JsonObject
                        {
                            ["inlineData"] = new JsonObject
                            {
                                ["mimeType"] = mime,
                                ["data"] = msg.ImageBase64
                            }
                        }
                    }
                });
            }
        }

        var payload = new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray { new JsonObject { ["text"] = systemPrompt } }
            },
            ["contents"] = contents,
            ["generationConfig"] = new JsonObject
            {
                ["temperature"] = 0.2,
                ["maxOutputTokens"] = 2048
            }
        };

        if (tools.Count > 0)
        {
            var decls = new JsonArray();
            foreach (var tool in tools)
            {
                decls.Add(new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = tool.ParametersSchema.DeepClone()
                });
            }

            payload["tools"] = new JsonArray
            {
                new JsonObject { ["functionDeclarations"] = decls }
            };
        }

        return payload;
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
        if (string.IsNullOrWhiteSpace(config.GeminiApiKey))
            throw new InvalidOperationException("Gemini API key is not configured.");

        var model = string.IsNullOrWhiteSpace(config.CloudModel) ? "gemini-2.5-flash" : config.CloudModel.Trim();
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse&key={Uri.EscapeDataString(config.GeminiApiKey.Trim())}";

        var payload = BuildRequestPayload(systemPrompt, messages, tools);

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new HttpRequestException($"Gemini endpoint returned {(int)resp.StatusCode}: {err}");
        }

        var backendLabel = $"{Name}:{model}";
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
        var textBuilder = new StringBuilder();
        var actions = new List<PlannedAction>();
        var inputTokens = 0;
        var outputTokens = 0;

        ExtractChunk(root, textBuilder, actions, ref inputTokens, ref outputTokens, onTextDelta: null);

        var (thinkParts, cleaned) = ThinkTagParser.SplitThinkTags(textBuilder.ToString());
        var thinking = string.Join(Environment.NewLine, thinkParts);
        return new AgentStep(cleaned, actions, inputTokens, outputTokens, thinking, backendLabel);
    }

    private static async Task<AgentStep> ParseStreamingResponseAsync(
        Stream stream,
        string backendLabel,
        Action<string>? onTextDelta,
        CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var textBuilder = new StringBuilder();
        var actions = new List<PlannedAction>();
        var inputTokens = 0;
        var outputTokens = 0;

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
            ExtractChunk(doc.RootElement, textBuilder, actions, ref inputTokens, ref outputTokens, onTextDelta);
        }

        var (thinkParts, cleaned) = ThinkTagParser.SplitThinkTags(textBuilder.ToString());
        var thinking = string.Join(Environment.NewLine, thinkParts);
        return new AgentStep(cleaned, actions, inputTokens, outputTokens, thinking, backendLabel);
    }

    private static void ExtractChunk(
        JsonElement root,
        StringBuilder textBuilder,
        List<PlannedAction> actions,
        ref int inputTokens,
        ref int outputTokens,
        Action<string>? onTextDelta)
    {
        if (root.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array && candidates.GetArrayLength() > 0)
        {
            var candidate = candidates[0];
            if (candidate.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var partsOut))
            {
                foreach (var part in partsOut.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var tEl) && tEl.ValueKind == JsonValueKind.String)
                    {
                        var chunk = tEl.GetString() ?? string.Empty;
                        if (!string.IsNullOrEmpty(chunk))
                        {
                            textBuilder.Append(chunk);
                            onTextDelta?.Invoke(chunk);
                        }
                    }

                    if (part.TryGetProperty("functionCall", out var fcEl))
                    {
                        var name = fcEl.GetProperty("name").GetString() ?? string.Empty;
                        var argsObj = fcEl.TryGetProperty("args", out var argsEl)
                            ? JsonNode.Parse(argsEl.GetRawText())?.AsObject() ?? new JsonObject()
                            : new JsonObject();
                        if (!string.IsNullOrEmpty(name))
                            actions.Add(new PlannedAction(Guid.NewGuid().ToString("N")[..8], name, argsObj));
                    }
                }
            }
        }

        if (root.TryGetProperty("usageMetadata", out var usageEl))
        {
            if (usageEl.TryGetProperty("promptTokenCount", out var pt) && pt.ValueKind == JsonValueKind.Number)
                inputTokens = pt.GetInt32();
            if (usageEl.TryGetProperty("candidatesTokenCount", out var ctEl) && ctEl.ValueKind == JsonValueKind.Number)
                outputTokens = ctEl.GetInt32();
        }
    }
}
