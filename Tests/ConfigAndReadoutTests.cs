using System.Text.Json.Nodes;
using Brutal.ImGuiApi;
using KSATelemetryOverlay.Config;
using KSATelemetryOverlay.Rendering;
using Xunit;

namespace KSATelemetryOverlay.Tests;

public class ConfigAndReadoutTests
{
    [Fact]
    public void OneBadSettingCostsOnlyItself()
    {
        JsonObject json = JsonNode.Parse("""
            { "Scale": "big", "Opacity": 0.5, "ToggleKey": "F7", "SettingsKey": "NotAKey",
              "RightSlots": ["Thrust", "Nonsense"], "LeftSlots": ["Apoapsis"], "MissionName": "Demo" }
            """)!.AsObject();
        List<string> dropped = [];

        OverlayConfig config = ConfigStore.ReadSettings(json, dropped);

        Assert.Equal(["Scale", "SettingsKey", "RightSlots"], dropped);
        Assert.Equal(new OverlayConfig().Scale, config.Scale);
        Assert.Equal(0.5f, config.Opacity);
        Assert.Equal(ImGuiKey.F7, config.ToggleKey);
        Assert.Equal([ReadoutKind.Apoapsis], config.LeftSlots);
        Assert.Equal("Demo", config.MissionName);
    }

    [Fact]
    public void ReadoutsRecoverFromMissingValues()
    {
        float shown = ReadoutPanel.Smooth(100f, float.NaN, 0.1);
        Assert.False(float.IsFinite(shown));
        Assert.Equal(250f, ReadoutPanel.Smooth(shown, 250f, 0.1));
        Assert.Equal(110f, ReadoutPanel.Smooth(100f, 200f, 0.1), 3);
    }

    [Fact]
    public void AStageThatAlwaysFailsRunsOutDespiteAnotherSucceeding()
    {
        FailureGuard sampling = new(10), drawing = new(10);
        int logged = 0;

        for (int frame = 0; frame < 10; frame++)
        {
            sampling.Failed();
            logged += sampling.IsFirst ? 1 : 0;
            drawing.Succeeded();
        }

        Assert.True(sampling.Exhausted);
        Assert.False(drawing.Exhausted);
        Assert.Equal(1, logged);
    }
}
