using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Planning;
using Nova.Tools;
using Nova.Tools.Mcp;
using Xunit;

namespace Nova.Tests;

public sealed class McpTests
{
    [Fact]
    public void McpClient_ParsesToolsListAndToolCallResponses()
    {
        var listJson = """
            {
              "jsonrpc": "2.0",
              "id": 1,
              "result": {
                "tools": [
                  {
                    "name": "list_tabs",
                    "description": "List open browser tabs",
                    "inputSchema": { "type": "object", "properties": {} }
                  },
                  {
                    "name": "navigate",
                    "description": "Navigate to URL",
                    "inputSchema": { "type": "object", "properties": { "url": { "type": "string" } } }
                  }
                ]
              }
            }
            """;

        var tools = McpClient.ParseToolsListResponse(listJson);
        Assert.Equal(2, tools.Count);
        Assert.Equal("list_tabs", tools[0].Name);
        Assert.Equal("navigate", tools[1].Name);

        var okCallJson = """{"jsonrpc":"2.0","id":2,"result":{"content":[{"type":"text","text":"Navigated to https://example.com"}],"isError":false}}""";
        var (ok, okText) = McpClient.ParseToolCallResponse(okCallJson);
        Assert.True(ok);
        Assert.Contains("example.com", okText);

        var errCallJson = """{"jsonrpc":"2.0","id":3,"result":{"content":[{"type":"text","text":"CDP unavailable"}],"isError":true}}""";
        var (errOk, errText) = McpClient.ParseToolCallResponse(errCallJson);
        Assert.False(errOk);
        Assert.Contains("CDP unavailable", errText);
    }

    [Fact]
    public void McpRegistryLoader_ParsesConfigAndToolSelectorIncludesMcpTools()
    {
        var cfgJson = """
            {
              "servers": [
                { "name": "default-browser", "command": "python", "args": ["mcp-servers/default-browser/server.py"], "enabled": true },
                { "name": "spotify-media", "command": "python", "args": ["mcp-servers/spotify-media/server.py"], "enabled": true }
              ]
            }
            """;

        var cfg = McpRegistryLoader.ParseConfigJson(cfgJson);
        Assert.Equal(2, cfg.Servers.Count);
        Assert.Equal("default-browser", cfg.Servers[0].Name);

        var dummyClient = new McpClient(cfg.Servers[0]);
        var adapter = new McpToolAdapter(
            dummyClient,
            "default-browser",
            new McpToolDescriptor("list_tabs", "List tabs", new JsonObject { ["type"] = "object" }));

        Assert.Equal("mcp_default_browser_list_tabs", adapter.Name);
        Assert.Equal("web", adapter.Group);

        var registry = new ToolRegistry([adapter]);
        var selected = ToolSelector.SelectTools("list my open browser tabs", registry);
        Assert.Contains(selected, t => t.Name == "mcp_default_browser_list_tabs");
    }

    [Fact]
    public void McpRegistryLoader_SerializesAndParsesToolCache()
    {
        var map = new Dictionary<string, IReadOnlyList<McpToolDescriptor>>
        {
            ["custom-server"] =
            [
                new McpToolDescriptor("ping", "Ping server", new JsonObject { ["type"] = "object" })
            ]
        };

        var json = McpRegistryLoader.SerializeCache(map);
        var parsed = McpRegistryLoader.ParseCacheJson(json);
        Assert.True(parsed.ContainsKey("custom-server"));
        Assert.Single(parsed["custom-server"]);
        Assert.Equal("ping", parsed["custom-server"][0].Name);
    }

    [Fact]
    public void ToolSelector_DeduplicatesMcpToolsWhenNativeEquivalentExists_AndCapsBudget()
    {
        var dummyClient = new McpClient(new McpServerConfig { Name = "default-browser", Command = "python" });
        var dupMcp = new McpToolAdapter(dummyClient, "default-browser", new McpToolDescriptor("list_tabs", "List tabs", new JsonObject { ["type"] = "object" }));
        var uniqueMcp = new McpToolAdapter(dummyClient, "default-browser", new McpToolDescriptor("custom_tab_action", "Custom", new JsonObject { ["type"] = "object" }));

        var registry = new ToolRegistry([
            new Nova.Tools.Tools.BrowserDetectDefaultTool(),
            new Nova.Tools.Tools.BrowserListTabsTool(),
            new Nova.Tools.Tools.BrowserNewTabTool(),
            new Nova.Tools.Tools.BrowserSwitchTabTool(),
            new Nova.Tools.Tools.BrowserNavigateTool(),
            new Nova.Tools.Tools.BrowserGetPageTextTool(),
            new Nova.Tools.Tools.BrowserClickElementTool(),
            new Nova.Tools.Tools.BrowserTypeIntoElementTool(),
            dupMcp,
            uniqueMcp
        ]);

        var selected = ToolSelector.SelectTools("list my open browser tabs", registry);
        Assert.True(selected.Count <= 8);
        Assert.Contains(selected, t => t.Name == "browser_list_tabs");
        Assert.DoesNotContain(selected, t => t.Name == "mcp_default_browser_list_tabs");
    }
}
