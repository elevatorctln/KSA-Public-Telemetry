using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSATelemetryOverlay.Telemetry;

namespace KSATelemetryOverlay.Rendering;

/// Events scroll along a line past a fixed "now" tick. The line starts out flat and bends
/// into an arc as the vehicle climbs.
public sealed class TimelinePanel : IOverlayPanel
{
    private const float HalfLength = 723f;
    private const float PreferredHeight = 76f;

    private const float TrackThickness = 2.4f;
    private const float FadeStart = 0.4f; // fraction of the half length that stays fully lit
    private const float LabelReach = 0.9f; // fraction of the half length where labels run out
    private const float ApexRise = 9f;
    private const float InnerArcOffset = 38f;
    private const float InnerArcAlpha = 0.21f;

    private const float TickWidth = 2.4f;
    private const float TickHeight = 13.8f;

    private const float RingRadius = 7.8f;
    private const float RingThickness = 1.6f;
    private const float RingAlpha = 0.72f;
    private const float DotRadius = 2.4f;
    private const float MinMarkerGap = 19.6f;

    private const float LabelOffset = 21.7f; // track to the middle of the lettering
    private const float MinLabelGap = 9f;

    // Mission seconds
    private const float LightUpSeconds = 0.8f;
    private const float LabelFadeSeconds = 0.4f;
    private const float SpreadSeconds = 1.5f;

    private const float SideSwapSeconds = 0.35f;

    private const float BendSeconds = 1.5f;
    private const double RewindSeconds = 1.0;

    private const uint RingFill = 0x80000000u;

    private struct Entry
    {
        public MissionEvent Event;
        public float Delta;   // seconds from now, negative once passed
        public float MarkerS; // distances along the line from now
        public float LabelS;
        public float LabelWidth;
        public float Side;    // 1 above the line, -1 below; in between while swapping
    }

    private Entry[] _entries = new Entry[16];
    private int _count;
    private float _predictionSide;

    private float _bend = -1f; // negative until first drawn
    private double _peakAltitude;
    private double _bendTime;
    private MissionEventLog? _bendFlight;
    private int _bendGeneration;

    public string Id => "timeline";

    public string DisplayName => "Timeline";

    public bool IsVisible(in PanelContext context)
        => context.Config.ShowTimeline && context.Snapshot.HasVehicle;

    public float2 Measure(in PanelContext context)
    {
        float room = MathF.Max(MathF.Min(context.CentreRoom.X, context.CentreRoom.Y), 0f);
        return new(2f * MathF.Min(HalfLength, room / context.Scale), PreferredHeight);
    }

    public void Reset()
    {
        _count = 0;
        _predictionSide = 0f;
    }

    public void Draw(in PanelContext context, float2 origin, float2 size)
    {
        ImDrawListPtr drawList = context.DrawList;
        float opacity = context.BackdropOpacity;
        float scale = context.Scale;
        float half = size.X * 0.5f;

        if (opacity <= 0f || half <= 1f)
        {
            return;
        }

        double now = context.Snapshot.MissionElapsedSeconds;
        float bend = UpdateBend(context.Snapshot, context.DeltaTime);
        float radius = MathF.Max(Tuning.TimelineRadius, 100f) * scale;

        Curve curve = new(
            new float2(origin.X + half, origin.Y + size.Y * 0.5f - ApexRise * scale * bend),
            bend / radius);

        // The window always spans the full length, so a shortened line shows less time
        // instead of squeezing the events together.
        float pixelsPerSecond = HalfLength * scale / (context.Config.TimelineWindowSeconds * 0.5f);

        Collect(context.Snapshot.Events, now, context.DeltaTime);
        Arrange(pixelsPerSecond, scale);

        float thickness = MathF.Max(1f, TrackThickness * scale);
        float gap = RingRadius * scale;

        if (bend > 0f)
        {
            Strip(drawList, in curve, -half, half, half, -InnerArcOffset * scale, thickness,
                OverlayStyle.TimelinePast, opacity * bend * InnerArcAlpha);
        }

        DrawTrack(drawList, in curve, -half, 0f, half, gap, thickness, OverlayStyle.TimelinePast, opacity);
        DrawTrack(drawList, in curve, 0f, half, half, gap, thickness, OverlayStyle.TimelineFuture, opacity);
        DrawNowTick(drawList, curve.Apex, gap, scale, opacity);

        for (int i = 0; i < _count; i++)
        {
            ref readonly Entry entry = ref _entries[i];
            DrawMarker(drawList, in curve, in entry, half, scale, opacity);
            DrawLabel(drawList, in curve, in entry, half, scale, opacity);
        }
    }

    // Follows the highest point of the flight, so the arc stays put on the way back down and
    // when the camera moves to a spent stage.
    private float UpdateBend(TelemetrySnapshot snapshot, double dt)
    {
        double now = snapshot.MissionElapsedSeconds;
        int generation = snapshot.Events?.Generation ?? 0;

        if (!snapshot.HasLiftoff
            || !ReferenceEquals(snapshot.Events, _bendFlight)
            || generation != _bendGeneration
            || now < _bendTime - RewindSeconds)
        {
            _peakAltitude = 0.0;
        }

        _bendFlight = snapshot.Events;
        _bendGeneration = generation;
        _bendTime = now;

        // Written as a comparison so an invalid reading is ignored.
        if (snapshot.HasLiftoff && snapshot.Altitude > _peakAltitude)
        {
            _peakAltitude = snapshot.Altitude;
        }

        double span = Math.Max(Tuning.TimelineBendEndKm - Tuning.TimelineBendStartKm, 0.1);
        float t = (float)Math.Clamp((_peakAltitude * 0.001 - Tuning.TimelineBendStartKm) / span, 0.0, 1.0);
        float target = t * t * (3f - 2f * t) * Math.Clamp(Tuning.TimelineBend, 0f, 1f);

        // Climbing never gets near this limit; it is for sudden changes, like switching flights.
        float step = (float)dt / BendSeconds;
        _bend = _bend < 0f ? target : _bend + Math.Clamp(target - _bend, -step, step);

        return _bend;
    }

    /// A line of constant curvature whose highest point is at now. Positions are given as a
    /// distance along it and a height above it, and zero curvature is a plain flat line.
    private readonly struct Curve(float2 apex, float curvature)
    {
        public readonly float2 Apex = apex;

        public float AngleAt(float s) => s * curvature;

        public float2 At(float s, float above)
        {
            float angle = s * curvature;
            float across = s;
            float drop = 0f;

            if (MathF.Abs(angle) > 1e-5f)
            {
                float halfSine = MathF.Sin(angle * 0.5f);
                across = s * MathF.Sin(angle) / angle;
                drop = s * 2f * halfSine * halfSine / angle;
            }

            return new float2(
                Apex.X + across + above * MathF.Sin(angle),
                Apex.Y + drop - above * MathF.Cos(angle));
        }
    }

    private static float EndFade(float s, float half)
    {
        float t = Math.Clamp((half - MathF.Abs(s)) / (half * (1f - FadeStart)), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    // Every event is kept, not just those in view, so a label never changes sides because
    // an older one scrolled off the end.
    private void Collect(MissionEventLog? log, double now, double dt)
    {
        _count = 0;

        if (log is null)
        {
            return;
        }

        for (int i = 0; i < log.Recorded.Count; i++)
        {
            Insert(log.Recorded[i], now);
        }

        int recorded = _count;

        for (int i = 0; i < recorded; i++)
        {
            _entries[i].Side = i % 2 == 0 ? 1f : -1f;
        }

        for (int i = 0; i < log.Predicted.Count; i++)
        {
            Insert(log.Predicted[i], now);
        }

        // A new event moves the upcoming ones to the other side, so they fade across.
        float target = recorded % 2 == 0 ? 1f : -1f;
        float step = (float)dt * 2f / SideSwapSeconds;

        _predictionSide = _count == recorded || _predictionSide == 0f
            ? target
            : _predictionSide + Math.Clamp(target - _predictionSide, -step, step);

        float side = _predictionSide;

        for (int i = 0; i < _count; i++)
        {
            if (_entries[i].Event.IsPrediction)
            {
                _entries[i].Side = side;
                side = -side;
            }
        }
    }

    // Keeps events with equal times in the order they came, so they never trade places.
    private void Insert(in MissionEvent e, double now)
    {
        if (_count == _entries.Length)
        {
            Array.Resize(ref _entries, _count * 2);
        }

        int at = _count++;

        while (at > 0 && _entries[at - 1].Event.MissionTime > e.MissionTime)
        {
            _entries[at] = _entries[at - 1];
            at--;
        }

        _entries[at] = new Entry { Event = e, Delta = (float)(e.MissionTime - now) };
    }

    // Spreads out events that happened too close together to draw. Everything is pushed away
    // from now, and each push eases in with time so nothing jumps when a new event lands.
    private void Arrange(float pixelsPerSecond, float scale)
    {
        float labelSize = OverlayFonts.LabelSize * scale;
        int firstAhead = _count;

        for (int i = _count - 1; i >= 0; i--)
        {
            ref Entry entry = ref _entries[i];
            entry.MarkerS = entry.Delta * pixelsPerSecond;

            // Anything well past the ends is never drawn, so its width doesn't matter.
            entry.LabelWidth = MathF.Abs(entry.MarkerS) < HalfLength * scale * 1.5f
                ? Gfx.MeasureWithFont(OverlayFonts.Label, labelSize, entry.Event.Label).X
                : 0f;

            if (entry.Delta > 0f)
            {
                firstAhead = i;
            }
        }

        for (int i = firstAhead - 1; i >= 0; i--)
        {
            Push(i, i + 1, firstAhead, -1f, scale);
        }

        for (int i = firstAhead; i < _count; i++)
        {
            Push(i, i - 1, firstAhead, 1f, scale);
        }
    }

    private void Push(int index, int nearer, int firstAhead, float direction, float scale)
    {
        ref Entry entry = ref _entries[index];
        bool sameHalf = direction < 0f ? nearer < firstAhead : nearer >= firstAhead;

        if (sameHalf)
        {
            ref readonly Entry other = ref _entries[nearer];
            float limit = other.MarkerS * direction + MinMarkerGap * scale * Settle(other.Delta);
            entry.MarkerS = direction * MathF.Max(entry.MarkerS * direction, limit);
        }

        entry.LabelS = entry.MarkerS;

        // The closest label on the same side of the line, looking back towards now.
        int towardsNow = direction < 0f ? 1 : -1;
        for (int i = nearer; i >= 0 && i < _count; i += towardsNow)
        {
            ref readonly Entry other = ref _entries[i];

            if (other.Side * entry.Side <= 0f)
            {
                continue;
            }

            bool crossesNow = direction < 0f ? i >= firstAhead : i < firstAhead;

            if (crossesNow && direction < 0f)
            {
                break;
            }

            float needed = (other.LabelWidth + entry.LabelWidth) * 0.5f + MinLabelGap * scale;
            float ease = Settle(other.Delta) * (crossesNow ? Settle(entry.Delta) : 1f);
            float limit = other.LabelS * direction + needed * ease;
            entry.LabelS = direction * MathF.Max(entry.LabelS * direction, limit);
            break;
        }
    }

    private static float Settle(float delta) => Math.Clamp(MathF.Abs(delta) / SpreadSeconds, 0f, 1f);

    // Leaves a hole for each marker, so the line never shows through a ring.
    private void DrawTrack(
        ImDrawListPtr drawList, in Curve curve, float from, float to, float half,
        float gap, float thickness, uint color, float opacity)
    {
        float cursor = from;

        for (int i = 0; i < _count; i++)
        {
            float s = _entries[i].MarkerS;

            if (s + gap <= cursor || s - gap >= to)
            {
                continue;
            }

            Strip(drawList, in curve, cursor, s - gap, half, 0f, thickness, color, opacity);
            cursor = s + gap;
        }

        Strip(drawList, in curve, cursor, to, half, 0f, thickness, color, opacity);
    }

    private const float StripStep = 10f;

    private static void Strip(
        ImDrawListPtr drawList, in Curve curve, float from, float to, float half,
        float above, float thickness, uint color, float opacity)
    {
        if (to - from <= 0.01f || opacity <= 0f)
        {
            return;
        }

        int steps = Math.Clamp((int)MathF.Ceiling((to - from) / StripStep), 1, 400);
        float2 uv = ImGui.GetFontTexUvWhitePixel();

        // Four vertices across: a solid core with a one pixel feather on both edges.
        Span<float> rows =
        [
            above + thickness * 0.5f + 0.5f,
            above + thickness * 0.5f - 0.5f,
            above - thickness * 0.5f + 0.5f,
            above - thickness * 0.5f - 0.5f,
        ];

        drawList.PrimReserve(steps * 18, (steps + 1) * 4);
        uint first = drawList._VtxCurrentIdx;

        for (int i = 0; i < steps; i++)
        {
            for (int row = 0; row < 3; row++)
            {
                uint a = first + (uint)(i * 4 + row);

                drawList.PrimWriteIdx((ushort)a);
                drawList.PrimWriteIdx((ushort)(a + 4));
                drawList.PrimWriteIdx((ushort)(a + 5));
                drawList.PrimWriteIdx((ushort)a);
                drawList.PrimWriteIdx((ushort)(a + 5));
                drawList.PrimWriteIdx((ushort)(a + 1));
            }
        }

        for (int i = 0; i <= steps; i++)
        {
            float s = from + (to - from) * i / steps;
            uint solid = OverlayStyle.WithOpacity(color, opacity * EndFade(s, half));
            uint clear = color & 0x00FFFFFFu;

            for (int row = 0; row < 4; row++)
            {
                float2 point = curve.At(s, rows[row]);
                drawList.PrimWriteVtx(in point, in uv, row is 1 or 2 ? solid : clear);
            }
        }
    }

    private void DrawNowTick(ImDrawListPtr drawList, float2 at, float gap, float scale, float opacity)
    {
        // Gives way to a marker sitting on now.
        float nearest = float.MaxValue;
        for (int i = 0; i < _count; i++)
        {
            nearest = MathF.Min(nearest, MathF.Abs(_entries[i].MarkerS));
        }

        float alpha = opacity * Math.Clamp(nearest / gap * 2f - 1f, 0f, 1f);
        if (alpha <= 0f)
        {
            return;
        }

        float width = MathF.Max(1f, MathF.Round(TickWidth * scale));
        float height = MathF.Max(3f, TickHeight * scale);
        float2 min = new(MathF.Round(at.X - width * 0.5f), at.Y - height * 0.5f);
        float2 max = new(min.X + width, at.Y + height * 0.5f);

        drawList.AddRectFilled(in min, in max, OverlayStyle.WithOpacity(OverlayStyle.TextPrimary, alpha));
    }

    private static void DrawMarker(
        ImDrawListPtr drawList, in Curve curve, in Entry entry, float half, float scale, float opacity)
    {
        float alpha = opacity * EndFade(entry.MarkerS, half);
        if (alpha <= 0.004f)
        {
            return;
        }

        float2 center = curve.At(entry.MarkerS, 0f);
        float radius = RingRadius * scale;
        float lit = Math.Clamp(-entry.Delta / LightUpSeconds, 0f, 1f);

        drawList.AddCircleFilled(in center, radius, OverlayStyle.WithOpacity(RingFill, alpha), 32);

        float thickness = MathF.Max(1f, RingThickness * scale);
        drawList.AddCircle(in center, radius,
            OverlayStyle.WithOpacity(OverlayStyle.TimelineFuture, alpha * (1f - lit)), 32, thickness);

        if (lit > 0f)
        {
            drawList.AddCircle(in center, radius,
                OverlayStyle.WithOpacity(OverlayStyle.TimelinePast, alpha * lit * RingAlpha), 32, thickness);
            drawList.AddCircleFilled(in center, MathF.Max(1.5f, DotRadius * scale),
                OverlayStyle.WithOpacity(OverlayStyle.TextPrimary, alpha * lit), 16);
        }
    }

    private static void DrawLabel(
        ImDrawListPtr drawList, in Curve curve, in Entry entry, float half, float scale, float opacity)
    {
        float alpha = opacity
            * Math.Clamp(1f - MathF.Abs(entry.LabelS) / (half * LabelReach), 0f, 1f)
            * MathF.Abs(entry.Side);

        if (!entry.Event.IsPrediction)
        {
            alpha *= Math.Clamp(-entry.Delta / LabelFadeSeconds, 0f, 1f);
        }

        if (alpha <= 0.01f)
        {
            return;
        }

        float side = entry.Side < 0f ? -1f : 1f;
        float labelSize = OverlayFonts.LabelSize * scale;
        float offset = LabelOffset * scale;
        float shift = entry.MarkerS - entry.LabelS;

        // Points a label back at its marker once it no longer sits over it.
        if (MathF.Abs(shift) > entry.LabelWidth * 0.5f)
        {
            float2 from = curve.At(entry.MarkerS, side * (RingRadius + 2f) * scale);
            float2 to = curve.At(
                entry.LabelS + MathF.Sign(shift) * (entry.LabelWidth * 0.5f + 2f * scale), side * offset);

            drawList.AddLine(in from, in to,
                OverlayStyle.WithOpacity(OverlayStyle.Hairline, alpha), MathF.Max(1f, scale));
        }

        Gfx.TextRotated(
            drawList, OverlayFonts.Label, labelSize, curve.At(entry.LabelS, side * offset),
            curve.AngleAt(entry.LabelS), OverlayStyle.TextPrimary, entry.Event.Label, alpha);
    }
}
