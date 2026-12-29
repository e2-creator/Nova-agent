using System.Text.Json.Nodes;
using Nova.Core.Models;
using Nova.Core.Planning;
using Xunit;

namespace Nova.Tests;

public sealed class ThinkTagParserTests
{
    [Fact]
    public void SplitThinkTags_ExtractsClosedAndUnclosedBlocksSafely()
    {
        var raw = "<think>Step 1: open Downloads</think>Opening folder.<think>Truncated tail";
        var (parts, cleaned) = ThinkTagParser.SplitThinkTags(raw);

        Assert.Equal(2, parts.Count);
        Assert.Equal("Step 1: open Downloads", parts[0]);
        Assert.Equal("Truncated tail", parts[1]);
        Assert.Equal("Opening folder.", cleaned);
    }

    [Fact]
    public void SynthesizePlanThinking_FormatsGoalAndNumberedSteps()
    {
        var actions = new List<PlannedAction>
        {
            new("c1", "open_path", new JsonObject { ["path"] = "downloads" }),
            new("c2", "take_screenshot", new JsonObject())
        };

        var plan = ThinkTagParser.SynthesizePlanThinking("Screenshot my Downloads folder", actions, 1);

        Assert.Contains("Goal: Screenshot my Downloads folder", plan);
        Assert.Contains("1. open_path(", plan);
        Assert.Contains("2. take_screenshot(", plan);
    }
}
