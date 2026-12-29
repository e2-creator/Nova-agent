using System.Text.Json.Nodes;
using Nova.Core.Models;
using Nova.Providers;
using Xunit;

namespace Nova.Tests;

public sealed class ProviderPayloadTests
{
    [Fact]
    public void BuildRequestPayload_IncludesOllamaNumCtxKeepAliveAndTemperatureForLocal()
    {
        var config = new AppConfig
        {
            LocalBaseUrl = "http://localhost:11434/v1",
            LocalModel = "qwen3.8:27b",
            LocalContextLength = 32768,
            LocalTemperature = 0.7
        };

        var tools = new[]
        {
            new ToolDefinition("list_windows", "List windows", "apps_windows", new JsonObject { ["type"] = "object" })
        };
        var payload = OpenAiCompatibleProvider.BuildRequestPayload(
            "You are Nova.",
            [new ChatMessage("user", "list my windows")],
            tools,
            config,
            isCloudOpenAi: false);

        Assert.Equal(0.7, payload["temperature"]!.GetValue<double>(), precision: 2);
        Assert.Equal("10m", payload["keep_alive"]!.GetValue<string>());
        Assert.Equal(32768, payload["options"]!["num_ctx"]!.GetValue<int>());
        Assert.Equal(0.7, payload["options"]!["temperature"]!.GetValue<double>(), precision: 2);
    }

    [Fact]
    public void BuildRequestPayload_LeavesCloudOpenAiPayloadStandard()
    {
        var config = new AppConfig
        {
            CloudModel = "gpt-4o",
            LocalContextLength = 65536,
            LocalTemperature = 0.9
        };

        var payload = OpenAiCompatibleProvider.BuildRequestPayload(
            "You are Nova.",
            [new ChatMessage("user", "hello")],
            [],
            config,
            isCloudOpenAi: true);

        Assert.Equal(0.2, payload["temperature"]!.GetValue<double>(), precision: 2);
        Assert.Null(payload["keep_alive"]);
        Assert.Null(payload["options"]);
    }

    [Fact]
    public void BuildRequestPayload_SetsThinkFalseAndLowerMaxTokensInDirectMode()
    {
        var config = new AppConfig
        {
            LocalBaseUrl = "http://localhost:11434/v1",
            LocalModel = "qwen3.8:27b"
        };

        var payload = OpenAiCompatibleProvider.BuildRequestPayload(
            "You are Nova.\n\nDIRECT EXECUTION MODE (SIMPLE TASK):\nExecute immediately.",
            [new ChatMessage("user", "check my ip")],
            [],
            config,
            isCloudOpenAi: false);

        Assert.False(payload["think"]!.GetValue<bool>());
        Assert.Equal(450, payload["max_tokens"]!.GetValue<int>());
    }

    [Fact]
    public void ResolveLocalConfig_UsesLocalFastModelOnlyWhenPlanningIsNotRequired()
    {
        var config = new AppConfig
        {
            LocalModel = "qwen3.8:27b",
            LocalFastModel = "qwen3:8b",
            GoalFirstThinking = true
        };

        var simple = HybridRouterProvider.ResolveLocalConfig(config, "check my ip");
        Assert.Equal("qwen3:8b", simple.LocalModel);

        var complex = HybridRouterProvider.ResolveLocalConfig(config, "open downloads, focus it, and take a screenshot");
        Assert.Equal("qwen3.8:27b", complex.LocalModel);
    }

    [Fact]
    public void HybridRouter_SelectRoute_RoutesWebResearchToCloudAndDesktopTasksLocally()
    {
        var configWithCloud = new AppConfig
        {
            ProviderMode = ProviderMode.Hybrid,
            CloudBackend = CloudBackend.Gemini,
            GeminiApiKey = "test-gemini-key",
            LocalModel = "qwen3.8:27b",
            LocalFastModel = "qwen3:8b",
            GoalFirstThinking = true
        };

        var researchRoute = HybridRouterProvider.SelectRoute(
            [new ChatMessage("user", "research space in a different desktop workspace\n[Backend Context] Intent: Research")],
            configWithCloud);
        Assert.Equal(HybridRouteTarget.Cloud, researchRoute);

        var desktopRoute = HybridRouterProvider.SelectRoute(
            [new ChatMessage("user", "check my ip\n[Backend Context] Intent: Query live Windows network state")],
            configWithCloud);
        Assert.Equal(HybridRouteTarget.LocalFast, desktopRoute);

        var offlineConfig = new AppConfig
        {
            ProviderMode = ProviderMode.Hybrid,
            GeminiApiKey = "",
            OpenAiApiKey = "",
            LocalModel = "qwen3.8:27b",
            LocalFastModel = "qwen3:8b",
            GoalFirstThinking = true
        };
        var offlineResearchRoute = HybridRouterProvider.SelectRoute(
            [new ChatMessage("user", "research space in a different desktop workspace")],
            offlineConfig);
        Assert.Equal(HybridRouteTarget.LocalPrimary, offlineResearchRoute);
    }

    [Fact]
    public void BuildRequestPayload_OmitsToolsAndDisablesThinkForPureTextQueries()
    {
        var config = new AppConfig
        {
            LocalBaseUrl = "http://localhost:11434/v1",
            LocalModel = "qwen3.8:27b"
        };

        var payload = OpenAiCompatibleProvider.BuildRequestPayload(
            "You are Nova.",
            [new ChatMessage("user", "what is photosynthesis?")],
            [],
            config,
            isCloudOpenAi: false);

        Assert.Null(payload["tools"]);
        Assert.False(payload["think"]!.GetValue<bool>());
    }

    [Fact]
    public void BuildRequestPayload_Uses8kCtxAndNoThinkForPureLocalText_AndRoutesPureTextToCloudInHybrid()
    {
        var config = new AppConfig
        {
            ProviderMode = ProviderMode.Hybrid,
            CloudBackend = CloudBackend.Gemini,
            GeminiApiKey = "test-key",
            LocalBaseUrl = "http://localhost:11434/v1",
            LocalModel = "qwen3.8:27b",
            LocalContextLength = 32768
        };

        var payload = OpenAiCompatibleProvider.BuildRequestPayload(
            "You are Nova.",
            [new ChatMessage("user", "why is the sky blue?")],
            [],
            config,
            isCloudOpenAi: false);

        Assert.Equal(8192, payload["options"]!["num_ctx"]!.GetValue<int>());
        Assert.Contains("/no_think", payload["messages"]![0]!["content"]!.GetValue<string>());
        Assert.False(payload["think"]!.GetValue<bool>());

        var route = HybridRouterProvider.SelectRoute([new ChatMessage("user", "why is the sky blue?")], config);
        Assert.Equal(HybridRouteTarget.Cloud, route);
    }

    [Fact]
    public void BuildRequestPayload_IncludesVisionAttachmentsForOpenAiAndGemini_AndRoutesVisionToCloud()
    {
        var config = new AppConfig
        {
            ProviderMode = ProviderMode.Hybrid,
            CloudBackend = CloudBackend.Gemini,
            GeminiApiKey = "test-key",
            CloudModel = "gpt-4o",
        };

        var fakePngBase64 = Convert.ToBase64String(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        var messages = new List<ChatMessage>
        {
            new("user", "click play in Spotify"),
            new("tool", "Captured 'Spotify' (bounds: X=100, Y=50, Width=1200, Height=800)", ToolCallId: "call_1", ImageBase64: fakePngBase64, ImageMimeType: "image/png")
        };

        var openAiPayload = OpenAiCompatibleProvider.BuildRequestPayload(
            "You are Nova.",
            messages,
            [],
            config,
            isCloudOpenAi: true);
        var openAiMessages = openAiPayload["messages"]!.AsArray();
        var visionUserMsg = openAiMessages.Last()!;
        Assert.Equal("user", visionUserMsg["role"]!.GetValue<string>());
        var imageUrl = visionUserMsg["content"]![1]!["image_url"]!["url"]!.GetValue<string>();
        Assert.StartsWith("data:image/png;base64,", imageUrl);

        var geminiPayload = GeminiProvider.BuildRequestPayload("You are Nova.", messages, []);
        var contents = geminiPayload["contents"]!.AsArray();
        var geminiVisionMsg = contents.Last()!;
        Assert.Equal("user", geminiVisionMsg["role"]!.GetValue<string>());
        Assert.Equal("image/png", geminiVisionMsg["parts"]![1]!["inlineData"]!["mimeType"]!.GetValue<string>());

        var route = HybridRouterProvider.SelectRoute(messages, config);
        Assert.Equal(HybridRouteTarget.Cloud, route);
    }

    [Fact]
    public void LocalModelCatalogService_ParsesOllamaTagsAndMergesSavedModels()
    {
        var json = """
            {
              "models": [
                { "name": "qwen3.8:27b" },
                { "name": "qwen3:8b" }
              ]
            }
            """;

        var installed = LocalModelCatalogService.ParseOllamaTagsJson(json);
        Assert.Equal(2, installed.Count);

        var merged = LocalModelCatalogService.MergeModelLists(
            installed,
            ["qwen3:8b", "llama3.2:latest"],
            activeModel: "qwen3.8:27b");

        Assert.Equal(["qwen3.8:27b", "qwen3:8b", "llama3.2:latest"], merged);
        Assert.Equal(
            "http://localhost:11434/api/tags",
            LocalModelCatalogService.BuildOllamaApiUri("http://localhost:11434/v1", "api/tags").ToString());
    }

    [Fact]
    public void AppConfig_PreservesSavedLocalModels()
    {
        var cfg = new AppConfig
        {
            LocalModel = "qwen3:8b",
            SavedLocalModels = ["qwen3:8b", "llama3.2:latest"]
        };

        var json = System.Text.Json.JsonSerializer.Serialize(cfg);
        var roundTrip = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(json);
        Assert.NotNull(roundTrip);
        Assert.Equal("qwen3:8b", roundTrip!.LocalModel);
        Assert.Equal(["qwen3:8b", "llama3.2:latest"], roundTrip.SavedLocalModels);
    }
}
