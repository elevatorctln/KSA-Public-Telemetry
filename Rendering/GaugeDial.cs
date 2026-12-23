using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace KSATelemetryOverlay.Rendering;

/// The dial every gauge is built on, so the readouts and the engine diagram always match.
/// Dimensions are in overlay units.
public static class GaugeDial
{
    /// Space one dial takes up in a row, including the gap its soft disc needs.
    public const float Size = 191f;

    /// Radius of the middle of the arc.
    public const float Radius = 80.7f;

    private const float DiscRadius = 90.4f;
    private const float ArcThickness = 4.8f;
    private const float TickLength = 6.6f;
    private const float TickThickness = 2.6f;
    private const float HalfSweep = MathF.PI * 2f / 3f;
    private const float DiscEdgeFade = 0.38f;
    private const float IntroStartScale = 0.72f;

    public static float IntroScale(in IntroPhases intro)
        => IntroStartScale + (1f - IntroStartScale) * intro.Gauges;

    public static void Disc(
        ImDrawListPtr drawList, float2 center, float scale, float opacity, in IntroPhases intro)
        => Gfx.SoftDisc(
            drawList, center, DiscRadius * scale * IntroScale(in intro),
            OverlayStyle.GaugePlate, DiscEdgeFade, opacity);

    /// level is how far round the arc is lit, or null for a readout with no full-scale value.
    public static void Arc(
        ImDrawListPtr drawList, float2 center, float scale, float opacity, in IntroPhases intro, float? level)
    {
        if (intro.ArcSweep <= 0f || opacity <= 0f)
        {
            return;
        }

        float radius = Radius * scale * IntroScale(in intro);
        float thickness = MathF.Max(1.5f, ArcThickness * scale);

        const float sweep = HalfSweep * 2f;
        float drawnEnd = -HalfSweep + sweep * intro.ArcSweep;
        float litEnd = -HalfSweep;

        if (level is { } fraction)
        {
            // Even at zero the arc shows a foot under the start tick.
            float foot = thickness * 0.5f / radius;
            float lit = sweep * Math.Clamp(fraction, 0f, 1f) * intro.ArcSweep;

            litEnd = MathF.Min(-HalfSweep + MathF.Max(lit, foot), drawnEnd);
            Gfx.Arc(drawList, center, radius, -HalfSweep, litEnd, OverlayStyle.ArcFill, thickness, opacity);
        }

        // Only the unlit part, so a translucent track never tints the lit arc.
        if (drawnEnd > litEnd)
        {
            Gfx.Arc(drawList, center, radius, litEnd, drawnEnd, OverlayStyle.ArcTrack, thickness, opacity);
        }

        Tick(drawList, center, radius, thickness, scale, opacity, -1f,
            level.HasValue ? OverlayStyle.ArcFill : OverlayStyle.ArcTrack);

        // Fades in as the sweep arrives, since the easing takes a long time to reach exactly 1.
        float arrival = Math.Clamp((intro.ArcSweep - 0.94f) / 0.05f, 0f, 1f);
        if (arrival > 0f)
        {
            Tick(drawList, center, radius, thickness, scale, opacity * arrival, 1f,
                level >= 0.999f ? OverlayStyle.ArcFill : OverlayStyle.ArcTrack);
        }
    }

    private static void Tick(
        ImDrawListPtr drawList, float2 center, float radius, float arcThickness,
        float scale, float opacity, float side, uint color)
    {
        float thickness = MathF.Max(1f, TickThickness * scale);
        float outer = radius - arcThickness * 0.5f;
        float inner = outer - TickLength * scale;

        // Pulled in by half its width so its outside edge is flush with the end of the arc.
        float angle = side * (HalfSweep - thickness * 0.5f / outer);
        float2 direction = new(MathF.Sin(angle), -MathF.Cos(angle));

        float2 from = center + direction * outer;
        float2 to = center + direction * inner;
        drawList.AddLine(in from, in to, OverlayStyle.WithOpacity(color, opacity), thickness);
    }
}
