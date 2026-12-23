namespace KSATelemetryOverlay.Telemetry;
public enum EngineStatus : byte
{
    Inactive,

    Armed,

    Throttled,

    Nominal,

    Starved,
}

public struct EngineSample
{
    public EngineStatus Status;
    public float DiagramX;
    public float DiagramY;
    public float Throttle;
    public float ChamberPressure;
    public float ChamberTemperature;
    public float MassFlowRate;
    public double ThrustTimeRemaining;
    public int Sequence;
    public float ExitRadius;
    public float SizeFactor;

    public readonly bool IsBurning => Status is EngineStatus.Throttled or EngineStatus.Nominal;
}

public sealed class TelemetrySnapshot
{
    public bool HasVehicle;
    public bool OnRails;
    public bool HasSurfaceContact;
    public bool IsControllable;
    public double MissionElapsedSeconds;
    public bool HasLiftoff;
    public SignalStatus Signal;
    public bool IsFrozen;
    public string VehicleName = string.Empty;
    public double SurfaceSpeed;
    public double OrbitalSpeed;
    public double VerticalSpeed;
    public double Altitude;
    public double RadarAltitude;
    public double Apoapsis;
    public double Periapsis;
    public double GLoad;
    public float TotalMass;
    public float PropellantMass;
    public float Thrust;
    public float ThrustToWeight;
    public float LocalGravity;
    public float AmbientPressure;
    public bool AboveAtmosphere;
    public float AmbientDensity;
    public float DynamicPressure;
    public float MaxDynamicPressure;
    public readonly List<EngineSample> Engines = [];
    public float PropellantFraction;
    public float PropellantCapacity;
    public int BurningEngineCount;
    public int TotalEngineCount;
    public int PartCount;
    public int AttachedRadialDecouplers;
    public bool HasLaunched;
    public double LaunchUniverseSeconds;
    public bool ClockEpochInferred;
    public bool CountingDown;
    public double Downrange = double.NaN;
    public MissionEventLog? Events;
    public void Clear()
    {
        HasVehicle = false;
        OnRails = false;
        HasSurfaceContact = false;
        IsControllable = false;
        MissionElapsedSeconds = 0;
        HasLiftoff = false;
        Signal = SignalStatus.NoVehicle;
        IsFrozen = false;
        VehicleName = string.Empty;
        SurfaceSpeed = OrbitalSpeed = VerticalSpeed = Altitude = RadarAltitude = Apoapsis = Periapsis = GLoad = 0;
        TotalMass = PropellantMass = Thrust = ThrustToWeight = LocalGravity = 0f;
        PropellantFraction = PropellantCapacity = 0f;
        AmbientPressure = AmbientDensity = DynamicPressure = 0f;
        AboveAtmosphere = false;
        Engines.Clear();
        BurningEngineCount = TotalEngineCount = 0;
        PartCount = 0;
        AttachedRadialDecouplers = 0;
        HasLaunched = false;
        LaunchUniverseSeconds = 0;
        ClockEpochInferred = false;
        CountingDown = false;
        Downrange = double.NaN;
        Events = null;
    }

    public void ResetRecords() => MaxDynamicPressure = 0f;

    public TelemetrySnapshot Clone()
    {
        var copy = new TelemetrySnapshot();
        CopyTo(copy);
        return copy;
    }

    /// <summary>Copies every field into <paramref name="target"/>, reusing its engine list.</summary>
    public void CopyTo(TelemetrySnapshot target)
    {
        CopyFieldsTo(target);
        target.Engines.Clear();
        target.Engines.AddRange(Engines);
    }

    /// <summary>Everything but the engine list.</summary>
    public void CopyFieldsTo(TelemetrySnapshot target)
    {
        target.HasVehicle = HasVehicle;
        target.OnRails = OnRails;
        target.HasSurfaceContact = HasSurfaceContact;
        target.IsControllable = IsControllable;
        target.MissionElapsedSeconds = MissionElapsedSeconds;
        target.HasLiftoff = HasLiftoff;
        target.Signal = Signal;
        target.IsFrozen = IsFrozen;
        target.VehicleName = VehicleName;
        target.SurfaceSpeed = SurfaceSpeed;
        target.OrbitalSpeed = OrbitalSpeed;
        target.VerticalSpeed = VerticalSpeed;
        target.Altitude = Altitude;
        target.RadarAltitude = RadarAltitude;
        target.Apoapsis = Apoapsis;
        target.Periapsis = Periapsis;
        target.GLoad = GLoad;
        target.TotalMass = TotalMass;
        target.PropellantMass = PropellantMass;
        target.Thrust = Thrust;
        target.ThrustToWeight = ThrustToWeight;
        target.LocalGravity = LocalGravity;
        target.AmbientPressure = AmbientPressure;
        target.AboveAtmosphere = AboveAtmosphere;
        target.AmbientDensity = AmbientDensity;
        target.DynamicPressure = DynamicPressure;
        target.MaxDynamicPressure = MaxDynamicPressure;
        target.PropellantFraction = PropellantFraction;
        target.PropellantCapacity = PropellantCapacity;
        target.BurningEngineCount = BurningEngineCount;
        target.TotalEngineCount = TotalEngineCount;
        target.PartCount = PartCount;
        target.AttachedRadialDecouplers = AttachedRadialDecouplers;
        target.HasLaunched = HasLaunched;
        target.LaunchUniverseSeconds = LaunchUniverseSeconds;
        target.ClockEpochInferred = ClockEpochInferred;
        target.CountingDown = CountingDown;
        target.Downrange = Downrange;
        target.Events = Events;
    }
}
