using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;

namespace Nova.Tools.Tools;

public sealed class AskUserTool : ITool
{
    public string Name => "ask_user";
    public string Description => "Ask the user a concise clarifying question with optional quick-reply choices when essential information is missing.";
    public string Group => "apps_windows";
    public bool IsHighRisk => false;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["question"] = new JsonObject { ["type"] = "string", ["description"] = "Clarifying question to show the user." },
            ["options"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["type"] = "string" },
                ["description"] = "2 to 4 concise quick-reply options."
            }
        },
        ["required"] = new JsonArray("question")
    };

    public Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var question = arguments["question"]?.ToString() ?? "Could you clarify what you'd like me to do?";
        var options = new List<string>();
        if (arguments["options"] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                var val = item?.ToString();
                if (!string.IsNullOrWhiteSpace(val))
                    options.Add(val);
            }
        }

        return Task.FromResult(new ToolResult(
            true,
            question,
            $"Clarification: {question}",
            ClarifyQuestion: question,
            ClarifyOptions: options));
    }
}
