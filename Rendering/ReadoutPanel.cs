using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSATelemetryOverlay.Telemetry;

namespace KSATelemetryOverlay.Rendering;
public enum SpeedReference : byte
{
    Surface,
    Orbital,
    Auto,
}

public enum ReadoutKind : byte
{
    Speed,
    Altitude,
    GForce,
    VerticalSpeed,
    Thrust,
    ThrustToWeight,
    DynamicPressure,
    Apoapsis,
    Periapsis,
    Downrange,
}

public sealed class ReadoutPanel : IOverlayPanel
{
    private const float IntroTextStartScale = 0.82f;
    private readonly float[] _smoothed;
    private bool _initialised;

    public ReadoutPanel(string id, params ReadoutKind[] kinds)
    {
        Id = id;
        Kinds = kinds;
        _smoothed = new float[kinds.Length];
    }

    public string Id { get; }
    public string DisplayName => "Readouts";
    public ReadoutKind[] Kinds { get; }
    public bool IsVisible(in PanelContext context)
        => context.Config.ShowTelemetryBar && context.Snapshot.HasVehicle;

    public float2 Measure(in PanelContext context)
    {
        int n = Kinds.Length;
        if (n == 0)
        {
            return default;
        }

        return new float2(n * GaugeDial.Size + (n - 1) * Tuning.PanelGap, GaugeDial.Size);
    }

    public void Reset() => _initialised = false;

    public void Draw(in PanelContext context, float2 origin, float2 size)
    {
        UpdateSmoothing(in context);

        float scale = context.Scale;
        float capsule = GaugeDial.Size * scale;
        float gap = Tuning.PanelGap * scale;
        float radius = GaugeDial.Radius * scale;

        Span<char> buffer = stackalloc char[64];

        for (int i = 0; i < Kinds.Length; i++)
        {
            float2 center = new(
                origin.X + capsule * 0.5f + i * (capsule + gap),
                origin.Y + size.Y * 0.5f);

            IntroPhases intro = context.IntroFor(center.X, capsule);

            float ringOpacity = context.Opacity * intro.Gauges;
            float textOpacity = context.Opacity * intro.Readouts;

            ReadoutKind kind = Kinds[i];

            bool available = float.IsFinite(_smoothed[i]);

            ReadOnlySpan<char> value = available
                ? ValueFor(kind, _smoothed[i], buffer)
                : "--".AsSpan();

            if (ringOpacity > 0f)
            {
                float fullScale = FullScaleFor(kind, context.Config);

                GaugeDial.Disc(context.DrawList, center, scale, ringOpacity, in intro);
                GaugeDial.Arc(context.DrawList, center, scale, ringOpacity, in intro,
                    available && fullScale > 0f ? _smoothed[i] / fullScale : null);
            }

            if (textOpacity > 0f)
            {
                Gfx.ReadoutText(
                    context.DrawList, center, radius,
                    LabelFor(kind), value, UnitFor(kind),
                    ColorFor(kind, _smoothed[i], context.Snapshot),
                    textOpacity,
                    IntroTextStartScale + (1f - IntroTextStartScale) * intro.Readouts);
            }
        }
    }

    private void UpdateSmoothing(in PanelContext context)
    {
        double tau = Math.Max(context.Config.SmoothingSeconds, 1e-4);
        double alpha = _initialised ? 1.0 - Math.Exp(-context.DeltaTime / tau) : 1.0;

        for (int i = 0; i < Kinds.Length; i++)
        {
            float target = RawValue(Kinds[i], context.Snapshot, context.Config);
            _smoothed[i] = Smooth(_smoothed[i], target, alpha);
        }

        _initialised = true;
    }

    /// A value can be missing: there is no apoapsis on an escape trajectory and no downrange before
    /// liftoff. Averaging with "not a number" never recovers, so those pass straight through.
    public static float Smooth(float current, float target, double alpha)
        => float.IsFinite(current) && float.IsFinite(target)
            ? current + (float)((target - current) * alpha)
            : target;

    private static float RawValue(ReadoutKind kind, TelemetrySnapshot s, OverlayConfig config) => kind switch
    {
        ReadoutKind.Speed           => (float)SpeedFor(s, config),
        ReadoutKind.Altitude        => (float)(config.TerrainRelativeAltitude ? s.RadarAltitude : s.Altitude),
        ReadoutKind.GForce          => (float)s.GLoad,
        ReadoutKind.VerticalSpeed   => (float)s.VerticalSpeed,
        ReadoutKind.Thrust          => s.Thrust,
        ReadoutKind.ThrustToWeight  => s.ThrustToWeight,
        ReadoutKind.DynamicPressure => s.DynamicPressure,
        ReadoutKind.Apoapsis        => (float)s.Apoapsis,
        ReadoutKind.Periapsis       => (float)s.Periapsis,
        ReadoutKind.Downrange       => (float)s.Downrange,
        _                           => 0f,
    };

    private static double SpeedFor(TelemetrySnapshot s, OverlayConfig config)
        => config.SpeedReference switch
        {
            SpeedReference.Orbital => s.OrbitalSpeed,
            SpeedReference.Auto    => s.AboveAtmosphere ? s.OrbitalSpeed : s.SurfaceSpeed,
            _                      => s.SurfaceSpeed,
        };

    public static ReadOnlySpan<char> LabelFor(ReadoutKind kind) => kind switch
    {
        ReadoutKind.Speed           => "SPEED".AsSpan(),
        ReadoutKind.Altitude        => "ALTITUDE".AsSpan(),
        ReadoutKind.GForce          => "G-FORCE".AsSpan(),
        ReadoutKind.VerticalSpeed   => "V/S".AsSpan(),
        ReadoutKind.Thrust          => "THRUST".AsSpan(),
        ReadoutKind.ThrustToWeight  => "T/W".AsSpan(),
        ReadoutKind.DynamicPressure => "DYN PRESS".AsSpan(),
        ReadoutKind.Apoapsis        => "APOAPSIS".AsSpan(),
        ReadoutKind.Periapsis       => "PERIAPSIS".AsSpan(),
        ReadoutKind.Downrange       => "DOWNRANGE".AsSpan(),
        _                           => "--".AsSpan(),
    };

    private static ReadOnlySpan<char> ValueFor(
        ReadoutKind kind, float value, Span<char> buffer) => kind switch
    {
        ReadoutKind.Speed           => Format.Number(buffer, value * 3.6, "F0"),
        ReadoutKind.Altitude        => Kilometres(buffer, value),
        ReadoutKind.GForce          => Format.Number(buffer, value, "N1"),
        ReadoutKind.VerticalSpeed   => Format.Number(buffer, value, "F0"),
        ReadoutKind.Thrust          => Format.Force(buffer, value),
        ReadoutKind.ThrustToWeight  => Format.Number(buffer, value, "N2"),
        ReadoutKind.DynamicPressure => Format.Pressure(buffer, value),
        ReadoutKind.Apoapsis        => Format.Distance(buffer, value),
        ReadoutKind.Periapsis       => Format.Distance(buffer, value),
        ReadoutKind.Downrange       => Kilometres(buffer, value),
        _                           => "--".AsSpan(),
    };

    // Three figures: 59.6, then 115. Switches where one decimal would round up to 100.0.
    private static ReadOnlySpan<char> Kilometres(Span<char> buffer, float metres)
        => Format.Number(buffer, metres / 1000.0, Math.Abs(metres) >= 99_950f ? "F0" : "F1");

    public static ReadOnlySpan<char> UnitFor(ReadoutKind kind) => kind switch
    {
        ReadoutKind.Speed         => "KM/H".AsSpan(),
        ReadoutKind.Altitude      => "KM".AsSpan(),
        ReadoutKind.GForce        => "G".AsSpan(),
        ReadoutKind.VerticalSpeed => "M/S".AsSpan(),
        ReadoutKind.Downrange     => "KM".AsSpan(),
        _                         => default,
    };

    private static float FullScaleFor(ReadoutKind kind, OverlayConfig config) => kind switch
    {
        ReadoutKind.Speed    => config.SpeedArcFullScale,
        ReadoutKind.Altitude => config.AltitudeArcFullScaleKm * 1000f,
        ReadoutKind.GForce   => config.GForceArcFullScale,
        _ => 0f,
    };

    private static uint ColorFor(ReadoutKind kind, float value, TelemetrySnapshot s) => kind switch
    {
        ReadoutKind.GForce when value >= 4f => OverlayStyle.TextPrimary,
        ReadoutKind.DynamicPressure when s.MaxDynamicPressure > 0f
            && s.DynamicPressure < s.MaxDynamicPressure * 0.98f => OverlayStyle.TextDim,

        _ => OverlayStyle.TextPrimary,
    };
}
