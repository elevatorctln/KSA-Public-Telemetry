using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSATelemetryOverlay.Telemetry;

namespace KSATelemetryOverlay.Rendering;

public sealed class EngineClusterPanel : IOverlayPanel
{
    // Thin circle around the dots, and the second one a single engine gets for its nozzle.
    private const float RimRadius = 68.7f;
    private const float NozzleRingFraction = 0.74f;

    private float _propellant;
    private bool _initialised;
    private struct DotState
    {
        public bool Active;
        public EngineStatus Shown;
        public EngineStatus Pending;
        public double Delay;
        public uint FromColor;
        public float Fade;
    }

    private DotState[] _dots = [];
    private readonly Random _jitter = new();
    private enum SwapPhase : byte { Idle, Out, In }
    private SwapPhase _swap = SwapPhase.Idle;
    private float _swapT = 1f;
    private float _glow;
    private string _lastVehicleId = string.Empty;

    private sealed class DotSet
    {
        public readonly List<float2> Offsets = [];
        public readonly List<float> SizeFactors = [];
        public readonly List<uint> Colors = [];

        public float Normalised;
        public float MaxSizeFactor;
        public float[] RingStarts = [];
        public float Glow;

        public int Count => Offsets.Count;

        public void Clear()
        {
            Offsets.Clear();
            SizeFactors.Clear();
            Colors.Clear();
        }

        public void CopyFrom(DotSet other)
        {
            Clear();
            Offsets.AddRange(other.Offsets);
            SizeFactors.AddRange(other.SizeFactors);
            Colors.AddRange(other.Colors);
            Normalised = other.Normalised;
            MaxSizeFactor = other.MaxSizeFactor;
            RingStarts = other.RingStarts;
            Glow = other.Glow;
        }
    }

    private readonly DotSet _live = new();
    private readonly DotSet _outgoing = new();

    public string Id => "engine_cluster";

    public string DisplayName => "Engine Cluster";

    public bool IsVisible(in PanelContext context)
        => context.Config.ShowEngineDiagram && context.Snapshot.HasVehicle;

    public float2 Measure(in PanelContext context) => new(GaugeDial.Size, GaugeDial.Size);

    public void Reset()
    {
        _initialised = false;
        _propellant = 0f;
        _dots = [];
        _live.Clear();
        _outgoing.Clear();
        _swap = SwapPhase.Idle;
        _swapT = 1f;
        _glow = 0f;
        _lastVehicleId = string.Empty;
    }

    public void Draw(in PanelContext context, float2 origin, float2 size)
    {
        ImDrawListPtr drawList = context.DrawList;
        TelemetrySnapshot snapshot = context.Snapshot;
        float scale = context.Scale;

        UpdateSmoothing(snapshot, context.DeltaTime, context.Config);
        UpdateCluster(snapshot, context.DeltaTime);

        float2 center = origin + size * 0.5f;

        IntroPhases intro = context.IntroFor(center.X, size.X);
        float gaugeOpacity = context.Opacity * intro.Gauges;
        float dotOpacity = context.Opacity * intro.Readouts;
        float diagramRadius = RimRadius * scale * GaugeDial.IntroScale(in intro);

        GaugeDial.Disc(drawList, center, scale, gaugeOpacity, in intro);

        if (context.Config.ShowPropellants)
        {
            GaugeDial.Arc(drawList, center, scale, gaugeOpacity, in intro, _propellant);
        }

        DrawRim(drawList, center, diagramRadius, scale, gaugeOpacity, intro.Rim);

        DrawEngines(
            drawList, center, diagramRadius, dotOpacity, scale, intro.Readouts,
            context.Config.EngineDiagramRotation);
    }

    private void UpdateSmoothing(TelemetrySnapshot snapshot, double dt, OverlayConfig config)
    {
        float target = snapshot.PropellantFraction;

        if (!_initialised)
        {
            _propellant = target;
            _initialised = true;
            return;
        }

        double tau = Math.Max(config.SmoothingSeconds, 1e-4);
        double alpha = 1.0 - Math.Exp(-dt / tau);
        _propellant += (float)((target - _propellant) * alpha);
    }

    // Traced clockwise from the top.
    private static void DrawRim(
        ImDrawListPtr drawList, float2 center, float radius, float scale, float opacity, float phase)
        => Gfx.Arc(drawList, center, radius, 0f, MathF.Tau * Math.Clamp(phase, 0f, 1f),
            OverlayStyle.GaugeRim, MathF.Max(1f, 1.2f * scale), opacity);

    private void UpdateDotStates(List<EngineSample> engines, double dt)
    {
        for (int i = 0; i < engines.Count; i++)
        {
            EngineStatus status = engines[i].Status;
            ref DotState dot = ref _dots[i];

            if (!dot.Active)
            {
                dot.Active = true;
                dot.Shown = status;
                dot.Pending = status;
                dot.Delay = 0.0;
                dot.FromColor = OverlayStyle.ColorFor(status);
                dot.Fade = 1f;
                continue;
            }

            if (status != dot.Pending)
            {
                dot.Pending = status;
                dot.Delay = _jitter.NextDouble() * Tuning.StateJitterSeconds;
            }

            if (dot.Pending != dot.Shown)
            {
                dot.Delay -= dt;

                if (dot.Delay <= 0.0)
                {
                    dot.FromColor = CurrentColor(in dot);
                    dot.Shown = dot.Pending;
                    dot.Fade = 0f;
                }
            }

            if (dot.Fade < 1f)
            {
                dot.Fade = Math.Clamp(dot.Fade + (float)(dt / Tuning.StateFadeSeconds), 0f, 1f);
            }
        }
    }

    private static uint CurrentColor(ref readonly DotState dot)
        => OverlayStyle.Lerp(dot.FromColor, OverlayStyle.ColorFor(dot.Shown), dot.Fade);

    private void UpdateCluster(TelemetrySnapshot snapshot, double dt)
    {
        List<EngineSample> engines = snapshot.Engines;

        if (engines.Count != _dots.Length || !string.Equals(_lastVehicleId, snapshot.VehicleName, StringComparison.Ordinal))
        {
            _lastVehicleId = snapshot.VehicleName;
            if (_live.Count > 0)
            {
                _outgoing.CopyFrom(_live);
                _swap = SwapPhase.Out;
                _swapT = 0f;
            }

            _dots = new DotState[engines.Count];
            _glow = 0f;

            float maxSizeFactor = 0f;
            for (int i = 0; i < engines.Count; i++)
            {
                maxSizeFactor = MathF.Max(maxSizeFactor, SizeFactorOf(engines[i]));
            }

            _live.Normalised = engines.Count > 0 ? ComputeNormalisedDotRadius(engines) : 0f;
            _live.MaxSizeFactor = maxSizeFactor;
            _live.RingStarts = ComputeRingStarts(engines, _live.Normalised);
        }

        AdvanceSwap(dt);
        UpdateDotStates(engines, dt);
        UpdateGlow(dt);
        BuildLiveSet(engines);
    }

    // A lone engine lights up in two steps: the dot first, then a glow that fills its nozzle ring.
    private void UpdateGlow(double dt)
    {
        if (_dots.Length != 1 || _swap == SwapPhase.Out)
        {
            _glow = 0f;
            return;
        }

        ref readonly DotState dot = ref _dots[0];
        bool burning = dot.Shown is EngineStatus.Nominal or EngineStatus.Throttled;

        if (!burning)
        {
            _glow = MathF.Max(_glow - (float)dt / MathF.Max(Tuning.GlowOutSeconds, 0.01f), 0f);
        }
        else if (dot.Fade >= 1f)
        {
            _glow = MathF.Min(_glow + (float)dt / MathF.Max(Tuning.GlowInSeconds, 0.01f), 1f);
        }
    }

    private void AdvanceSwap(double dt)
    {
        switch (_swap)
        {
            case SwapPhase.Out:
                _swapT += (float)(dt / Tuning.SwapOutSeconds);
                if (_swapT >= 1f)
                {
                    _swap = SwapPhase.In;
                    _swapT = 0f;
                }
                break;

            case SwapPhase.In:
                _swapT += (float)(dt / Tuning.SwapInSeconds);
                if (_swapT >= 1f)
                {
                    _swap = SwapPhase.Idle;
                    _swapT = 1f;
                }
                break;
        }
    }

    private void BuildLiveSet(List<EngineSample> engines)
    {
        _live.Clear();
        _live.Glow = _glow;

        for (int i = 0; i < engines.Count; i++)
        {
            EngineSample engine = engines[i];
            ref readonly DotState dot = ref _dots[i];

            _live.Offsets.Add(new float2(engine.DiagramX, engine.DiagramY));
            _live.SizeFactors.Add(SizeFactorOf(engine));
            _live.Colors.Add(CurrentColor(in dot));
        }
    }

    private void DrawEngines(
        ImDrawListPtr drawList,
        float2 center,
        float radius,
        float opacity,
        float scale,
        float introPhase,
        float rotationDegrees)
    {
        bool retracting = _swap == SwapPhase.Out;
        DotSet set = retracting ? _outgoing : _live;

        if (set.Count == 0)
        {
            float labelSize = OverlayFonts.LabelSize * scale;
            float2 extent = Gfx.MeasureWithFont(OverlayFonts.Label, labelSize, "NO ENGINES".AsSpan());
            Gfx.TextCenteredFont(
                drawList, OverlayFonts.Label, labelSize,
                center.X, center.Y - extent.Y * 0.5f,
                OverlayStyle.TextDim, "NO ENGINES".AsSpan(), opacity);
            return;
        }

        float swapPhase = _swap switch
        {
            SwapPhase.Out => 1f - EaseOut(_swapT),
            SwapPhase.In => EaseOut(_swapT),
            _ => 1f,
        };

        float phase = MathF.Min(introPhase, swapPhase);

        if (opacity <= 0f || phase <= 0f)
        {
            return;
        }

        if (set.Count == 1)
        {
            float nozzleRadius = radius * NozzleRingFraction;

            Gfx.SoftDisc(
                drawList, center, nozzleRadius, set.Colors[0], 0f,
                opacity * phase * set.Glow * Tuning.GlowStrength);
            DrawRim(drawList, center, nozzleRadius, scale, opacity, phase);
        }

        float margin = Tuning.EnvelopeMargin * scale;
        float maxExtent = 0f;
        float minSizeFactor = float.MaxValue;
        for (int i = 0; i < set.Count; i++)
        {
            float2 off = set.Offsets[i];
            float len = MathF.Sqrt(off.X * off.X + off.Y * off.Y);
            float extent = len + set.Normalised * set.SizeFactors[i];
            if (extent > maxExtent)
            {
                maxExtent = extent;
            }
            if (set.SizeFactors[i] < minSizeFactor)
            {
                minSizeFactor = set.SizeFactors[i];
            }
        }

        if (minSizeFactor == float.MaxValue || minSizeFactor <= 0f)
        {
            minSizeFactor = 1f;
        }

        float diagramExtent = MathF.Max(maxExtent, 1f);
        float plotRadius = MathF.Max((radius - margin) / diagramExtent, 1f);
        plotRadius *= Tuning.ClusterFillFraction;

        float baseDotRadius = MathF.Max(set.Normalised * plotRadius, Tuning.MinDotRadius * scale);
        // Ensure even the smallest engine dot remains cleanly visible without breaking relative scale
        float minRequiredBase = (2.5f * scale) / minSizeFactor;
        baseDotRadius = MathF.Max(baseDotRadius, minRequiredBase);

        // Diagram space has +Y upwards - it is negated on the way to the screen - so a
        // positive angle reads anticlockwise to the player. Solved once for the frame
        // rather than per dot.
        float rotation = rotationDegrees * (MathF.PI / 180f);
        float rotationSin = MathF.Sin(rotation);
        float rotationCos = MathF.Cos(rotation);

        for (int i = 0; i < set.Count; i++)
        {
            float local = Math.Clamp(
                (phase - set.RingStarts[i]) / (1f - Tuning.RingStaggerSpan), 0f, 1f);

            if (local <= 0f)
            {
                continue;
            }

            float alpha = opacity * local;
            float popScale = Tuning.IntroDotStartScale + (1f - Tuning.IntroDotStartScale) * local;

            float2 offset = set.Offsets[i];

            // Rotated at draw time rather than baked into the set, so the slider
            // turns the dots on the spot and a swap's outgoing set turns with them
            // instead of hanging at the angle it was adopted at.
            float rotatedX = offset.X * rotationCos - offset.Y * rotationSin;
            float rotatedY = offset.X * rotationSin + offset.Y * rotationCos;

            float2 pos = new(
                center.X + rotatedX * plotRadius,
                center.Y - rotatedY * plotRadius);

            uint color = set.Colors[i];

            float dotRadius = (baseDotRadius * set.SizeFactors[i]) * popScale;

            drawList.AddCircleFilled(in pos, dotRadius, OverlayStyle.WithOpacity(color, alpha));
        }
    }

    private static float EaseOut(float t)
    {
        float inv = 1f - Math.Clamp(t, 0f, 1f);
        return 1f - inv * inv * inv;
    }

    private static float ComputeNormalisedDotRadius(List<EngineSample> engines)
    {
        int count = engines.Count;

        if (count == 1)
        {
            return Tuning.SingleEngineRadius;
        }

        float minScaledSeparation = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            float sfA = SizeFactorOf(engines[i]);
            for (int j = i + 1; j < count; j++)
            {
                float sfB = SizeFactorOf(engines[j]);
                float dx = engines[i].DiagramX - engines[j].DiagramX;
                float dy = engines[i].DiagramY - engines[j].DiagramY;
                float d = MathF.Sqrt(dx * dx + dy * dy);
                if (d > 1e-4f)
                {
                    // Scale separation by relative engine sizes so larger engines get more space
                    // and different-sized engines maintain correct relative scale:
                    // dotRadius * sfA + dotRadius * sfB <= d => dotRadius <= d / (sfA + sfB)
                    float pairScale = (sfA + sfB) * 0.5f;
                    float scaledD = d / MathF.Max(pairScale, 0.01f);
                    if (scaledD < minScaledSeparation)
                    {
                        minScaledSeparation = scaledD;
                    }
                }
            }
        }

        if (minScaledSeparation == float.MaxValue)
        {
            return MathF.Min(Tuning.MaxDotRadius, 1f / MathF.Sqrt(count));
        }

        return MathF.Min(minScaledSeparation * 0.5f * Tuning.NeighbourFillFraction, Tuning.MaxDotRadius);
    }

    private static float[] ComputeRingStarts(List<EngineSample> engines, float dotRadius)
    {
        int count = engines.Count;
        float[] starts = new float[count];

        if (count < 2)
        {
            return starts;
        }

        float[] radii = new float[count];
        int[] order = new int[count];

        for (int i = 0; i < count; i++)
        {
            float x = engines[i].DiagramX;
            float y = engines[i].DiagramY;
            radii[i] = MathF.Sqrt(x * x + y * y);
            order[i] = i;
        }

        Array.Sort(radii, order);

        float tolerance = MathF.Max(dotRadius * Tuning.RingMergeTolerance, 0.01f);
        int[] ring = new int[count];
        int rings = 1;
        float bandBase = radii[0];

        for (int i = 1; i < count; i++)
        {
            if (radii[i] - bandBase > tolerance)
            {
                rings++;
                bandBase = radii[i];
            }

            ring[order[i]] = rings - 1;
        }

        if (rings < 2)
        {
            return starts;
        }

        for (int i = 0; i < count; i++)
        {
            starts[i] = Tuning.RingStaggerSpan * ring[i] / (float)(rings - 1);
        }

        return starts;
    }

    private static float SizeFactorOf(EngineSample engine)
        => engine.SizeFactor > 0f ? engine.SizeFactor : 1f;
}
