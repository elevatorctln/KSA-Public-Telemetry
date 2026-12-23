using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace KSATelemetryOverlay.Rendering;

public sealed class MissionClockPanel : IOverlayPanel
{
    private const float Padding = 10f;
    private const float PrefixGap = 13f;
    private const float NameOffset = 42f;
    private const float CentreFromTop = 30f;

    /// From the centre of the digits to the bottom of the panel. The overlay uses it to
    /// put the clock on the same line as the gauges.
    public const float CentreFromBottom = 56f;

    public string Id => "mission_clock";

    public string DisplayName => "Mission Clock";

    public bool IsVisible(in PanelContext context)
        => context.Config.ShowMissionClock && context.Snapshot.HasVehicle;

    public float2 Measure(in PanelContext context)
    {
        Span<char> buffer = stackalloc char[16];
        ReadOnlySpan<char> time = Format.MissionTime(buffer, context.Snapshot.MissionElapsedSeconds);
        
        float2 timeSize = Gfx.MeasureTabular(OverlayFonts.Numeric, OverlayFonts.ClockSize, time);
        float prefixWidth = PrefixWidth(OverlayFonts.PrefixSize);

        ReadOnlySpan<char> name = ResolveMissionName(in context);
        float2 nameSize = Gfx.MeasureWithFont(OverlayFonts.Label, OverlayFonts.LabelSize, name);

        float width = prefixWidth + PrefixGap + timeSize.X;
        width = MathF.Max(width, nameSize.X) + Padding * 2f;

        return new float2(width, CentreFromTop + CentreFromBottom);
    }

    // The wider of the two, so the clock does not shift when T- becomes T+.
    private static float PrefixWidth(float size) => MathF.Max(
        Gfx.MeasureWithFont(OverlayFonts.Label, size, "T+".AsSpan()).X,
        Gfx.MeasureWithFont(OverlayFonts.Label, size, "T-".AsSpan()).X);

    public void Draw(in PanelContext context, float2 origin, float2 size)
    {
        ImDrawListPtr drawList = context.DrawList;
        float opacity = context.BackdropOpacity;
        float scale = context.Scale;

        float numericSize = OverlayFonts.ClockSize * scale;
        float prefixSize = OverlayFonts.PrefixSize * scale;
        float labelSize = OverlayFonts.LabelSize * scale;

        Span<char> buffer = stackalloc char[16];
        ReadOnlySpan<char> time = Format.MissionTime(buffer, context.Snapshot.MissionElapsedSeconds);
        bool countingUp = context.Snapshot.MissionElapsedSeconds >= 0.0
            && (context.Snapshot.HasLiftoff || context.Snapshot.CountingDown);

        ReadOnlySpan<char> prefix = countingUp ? "T+".AsSpan() : "T-".AsSpan();

        float2 timeSize = Gfx.MeasureTabular(OverlayFonts.Numeric, numericSize, time);
        float prefixWidth = PrefixWidth(prefixSize);

        float centerX = origin.X + size.X * 0.5f;
        float groupWidth = prefixWidth + PrefixGap * scale + timeSize.X;
        float groupLeft = centerX - groupWidth * 0.5f;

        float clockCentre = origin.Y + CentreFromTop * scale;

        uint timeColor = context.Snapshot.IsFrozen
            ? OverlayStyle.TextMuted
            : OverlayStyle.TextPrimary;

        Gfx.TextFont(
            drawList, OverlayFonts.Label, prefixSize,
            new float2(groupLeft, OverlayFonts.TopForCapCentre(clockCentre, prefixSize)), OverlayStyle.TextMuted, prefix, opacity);

        Gfx.TextTabular(
            drawList, OverlayFonts.Numeric, numericSize,
            new float2(
                groupLeft + prefixWidth + PrefixGap * scale,
                OverlayFonts.TopForCapCentre(clockCentre, numericSize)),
            timeColor, time, opacity);

        ReadOnlySpan<char> name = ResolveMissionName(in context);
        float nameY = OverlayFonts.TopForCapCentre(clockCentre + NameOffset * scale, labelSize);

        Gfx.TextCenteredFont(
            drawList, OverlayFonts.Label, labelSize,
            centerX, nameY, OverlayStyle.TextMuted, name, opacity);
    }

    public void Reset()
    {
    }

    private static ReadOnlySpan<char> ResolveMissionName(in PanelContext context)
    {
        string? configured = context.Config.MissionName;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.AsSpan();
        }

        string vehicle = context.Snapshot.VehicleName;
        return string.IsNullOrWhiteSpace(vehicle) ? "UNNAMED".AsSpan() : vehicle.AsSpan();
    }
}
