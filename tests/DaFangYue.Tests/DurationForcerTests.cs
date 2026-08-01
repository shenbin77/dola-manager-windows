using System.Text.Json.Nodes;
using Xunit;

namespace DaFangYue.Tests;

public class DurationForcerTests
{
    [Fact]
    public void ExplicitTaskTarget_PatchesRequests_WhenLegacyToggleIsOff()
    {
        var forcer = new DurationForcer
        {
            TargetDuration = "10",
            TargetRatio = "16:9"
        };

        Assert.True(forcer.ShouldPatchRequests);

        var patched = forcer.PatchRequestBody(new JsonObject
        {
            ["duration"] = "15",
            ["ratio"] = "9:16"
        }.ToJsonString());
        var root = JsonNode.Parse(patched)!.AsObject();

        Assert.Equal("10", (string?)root["duration"]);
        Assert.Equal("16:9", (string?)root["ratio"]);
    }

    [Theory]
    [InlineData("https://www.dola.com/chat/completion", true)]
    [InlineData("https://www.dola.com/im/chain/single", true)]
    [InlineData("https://www.dola.com/chat/123", false)]
    public void IsGenerationSubmitRequest_RecognizesSupportedSubmitRoutes(string uri, bool expected)
    {
        Assert.Equal(expected, DurationForcer.IsGenerationSubmitRequest(uri, "POST"));
    }

    [Fact]
    public void PatchRequestBody_UsesConfiguredTargetRatio()
    {
        var forcer = new DurationForcer
        {
            IsEnabled = true,
            TargetDuration = "10",
            TargetRatio = "16:9"
        };

        var body = new JsonObject
        {
            ["duration"] = "10",
            ["ratio"] = "9:16",
            ["ability_param"] = new JsonObject
            {
                ["aspect_ratio"] = "9:16"
            },
            ["nested"] = new JsonObject
            {
                ["aspectRatio"] = "9:16"
            }.ToJsonString()
        }.ToJsonString();

        var patched = forcer.PatchRequestBody(body);
        var root = JsonNode.Parse(patched)!.AsObject();
        var abilityParam = root["ability_param"]!.AsObject();
        var nested = JsonNode.Parse((string)root["nested"]!)!.AsObject();

        Assert.Equal("16:9", (string?)root["ratio"]);
        Assert.Equal("16:9", (string?)abilityParam["aspect_ratio"]);
        Assert.Equal("16:9", (string?)nested["aspectRatio"]);
    }

    [Fact]
    public void PatchRequestBody_PreservesVerticalTargetWhenConfigured()
    {
        var forcer = new DurationForcer
        {
            IsEnabled = true,
            TargetDuration = "10",
            TargetRatio = "9:16"
        };

        var body = new JsonObject
        {
            ["duration"] = "10",
            ["ratio"] = "16:9"
        }.ToJsonString();

        var patched = forcer.PatchRequestBody(body);
        var root = JsonNode.Parse(patched)!.AsObject();

        Assert.Equal("9:16", (string?)root["ratio"]);
    }
}
