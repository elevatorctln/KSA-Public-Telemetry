using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using KSA;
using KSATelemetryOverlay.Rendering;

namespace KSATelemetryOverlay.Telemetry;

public static class TelemetrySampler
{
    private const double StandardGravity = 9.80665;
    private const float NominalThrottleThreshold = 0.95f;
    private static string _lastVehicleId = string.Empty;
    private static bool _wreckHold;

    /// The tracked vehicle was destroyed, or came apart and left nothing that can be controlled.
    public static bool VehicleLost { get; private set; }
    private static readonly SignalState _signal = new();
    private static readonly MissionRegistry _missions = new();
    private static readonly List<double> _burnTimes = new(8);
    public static SignalState Signal => _signal;
    public static MissionRegistry Missions => _missions;
    private static MissionClock? _currentClock;
    public static bool CanCountDown => _currentClock is { HasLiftoff: false };
    public static bool IsCountingDown => _currentClock?.HasCountdown ?? false;
    public static void StartCountdown(double seconds)
        => _currentClock?.SetCountdown(Universe.GetElapsedSeconds() + seconds);

    public static void CancelCountdown() => _currentClock?.CancelCountdown();

    public static void Reset()
    {
        _lastVehicleId = string.Empty;
        _currentClock = null;
        _wreckHold = false;
        VehicleLost = false;
        _signal.Reset();
        _missions.Clear();
        _overlapGroup.Clear();
        _burnTimes.Clear();
        _vehicleCountAllCount = -1;
        _vehicleCountKey = default;
        _vehicleCount = 0;
    }

    public static void Sample(TelemetrySnapshot snapshot, OverlayConfig config, double dt)
    {
        Vehicle? vehicle = Program.ControlledVehicle;

        bool unavailable = vehicle is null || vehicle.IsDisposed;

        TrackingDecision decision = DecideTracking(
            holdingFrame: snapshot.HasVehicle,
            vehicleUnavailable: unavailable,
            trackedGone: unavailable && TrackedVehicleIsGone(),
            isControllable: !unavailable && vehicle!.HasControlModule,
            wreckHold: _wreckHold);

        _wreckHold = decision.WreckHold;
        VehicleLost = decision.WreckHold;

        if (decision.Action == TrackingAction.Clear)
        {
            ClearTracking(snapshot);
            return;
        }

        if (decision.Action == TrackingAction.Hold)
        {
            HoldLastFrame(snapshot, dt);
            return;
        }

        if (!string.Equals(_lastVehicleId, vehicle!.Id, StringComparison.Ordinal))
        {
            _lastVehicleId = vehicle.Id;
            snapshot.ResetRecords();
        }

        bool failureImminent = ToleranceFraction(vehicle) >= config.FreezeAtToleranceFraction;

        // HasControlModule, not IsControllable: the latter also goes false when the
        // game's own comms link drops, which is not a loss of the vehicle.
        if (!_signal.ShouldSample(vehicle.Id, vehicle.HasControlModule, failureImminent, dt))
        {
            VehicleLost = !vehicle.HasControlModule;
            snapshot.Signal = _signal.Status;
            snapshot.IsFrozen = true;
            return;
        }

        snapshot.Clear();

        snapshot.HasVehicle = true;
        snapshot.VehicleName = vehicle.Id;
        snapshot.OnRails = vehicle.Situation.IsOnRails();
        snapshot.HasSurfaceContact = vehicle.Situation.HasAnyContact();
        snapshot.IsControllable = vehicle.HasControlModule;
        snapshot.Signal = _signal.Status;
        snapshot.IsFrozen = false;

        SampleKinematics(vehicle, snapshot);
        SampleEngines(vehicle, snapshot);
        SampleDecouplers(vehicle, snapshot);
        SamplePropellants(vehicle, snapshot);

        double weight = snapshot.TotalMass * snapshot.LocalGravity;
        snapshot.ThrustToWeight = weight > 0.0 ? (float)(snapshot.Thrust / weight) : 0f;

        double now = Universe.GetElapsedSeconds();
        UniverseTime launchTime = vehicle.LaunchGameTime;

        snapshot.HasLaunched = vehicle.HasLaunched;
        snapshot.LaunchUniverseSeconds = launchTime.Seconds();

        Mission mission = _missions.Resolve(
            launchTime.Nanoseconds, vehicle.Id, now, snapshot.HasLaunched, snapshot.HasSurfaceContact);

        if (_missions.RevertedThisFrame)
        {
            snapshot.MaxDynamicPressure = snapshot.DynamicPressure;
        }

        mission.Clock.Update(
            now,
            snapshot.LaunchUniverseSeconds,
            snapshot.HasLaunched,
            snapshot.HasSurfaceContact,
            snapshot.VerticalSpeed,
            snapshot.BurningEngineCount > 0);

        if (mission.Clock.LiftoffThisFrame)
        {
            _missions.RecordLiftoff(mission, OriginOf(vehicle));
        }

        snapshot.Downrange = DownrangeFrom(vehicle, mission.Origin);

        snapshot.MissionElapsedSeconds = mission.Clock.ElapsedSeconds;
        snapshot.HasLiftoff = mission.Clock.HasLiftoff;
        snapshot.ClockEpochInferred = mission.Clock.EpochInferred;
        snapshot.CountingDown = mission.Clock.HasCountdown;

        _currentClock = mission.Clock;

        mission.Events.Update(
            snapshot,
            mission.Clock.LiftoffThisFrame,
            CountMissionVehicles(launchTime.Nanoseconds),
            _signal.RegainedThisFrame);
        SamplePlannedBurns(vehicle, mission, now);
        snapshot.Events = mission.Events;
    }
    
    public enum TrackingAction : byte
    {
        Clear,
        Hold,
        Sample,
    }

    public readonly record struct TrackingDecision(TrackingAction Action, bool WreckHold);

    public static TrackingDecision DecideTracking(
        bool holdingFrame,
        bool vehicleUnavailable,
        bool trackedGone,
        bool isControllable,
        bool wreckHold)
    {
        if (vehicleUnavailable)
        {
            return holdingFrame && (wreckHold || trackedGone)
                ? new TrackingDecision(TrackingAction.Hold, true)
                : new TrackingDecision(TrackingAction.Clear, false);
        }

        if (wreckHold && !isControllable && holdingFrame)
        {
            return new TrackingDecision(TrackingAction.Hold, true);
        }

        return new TrackingDecision(TrackingAction.Sample, false);
    }

    private static bool TrackedVehicleIsGone()
    {
        if (_lastVehicleId.Length == 0)
        {
            return false;
        }

        CelestialSystem? system = Universe.CurrentSystem;

        return system is not null && !system.All.TryGet(_lastVehicleId, out Astronomical? _);
    }

    private static void HoldLastFrame(TelemetrySnapshot snapshot, double dt)
    {
        _signal.MarkLost(_lastVehicleId, dt);
        snapshot.Signal = _signal.Status;
        snapshot.IsFrozen = true;
    }

    private static void ClearTracking(TelemetrySnapshot snapshot)
    {
        snapshot.Clear();
        _lastVehicleId = string.Empty;
        _currentClock = null;
        _wreckHold = false;
        _signal.SetNoVehicle();
    }

    private static LaunchOrigin OriginOf(Vehicle vehicle)
    {
        string body = vehicle.Orbit?.Parent?.Id ?? string.Empty;
        vehicle.GetPhysicsStates().GetStatesCcf(out double3 positionCcf, out _, out _);

        return new LaunchOrigin(body, positionCcf.X, positionCcf.Y, positionCcf.Z);
    }
    private static double DownrangeFrom(Vehicle vehicle, LaunchOrigin? launchOrigin)
    {
        if (launchOrigin is not { } origin)
        {
            return double.NaN;
        }

        IParentBody? parent = vehicle.Orbit?.Parent;

        if (parent is null || !string.Equals(parent.Id, origin.Body, StringComparison.Ordinal))
        {
            return double.NaN;
        }

        double3 from = new(origin.X, origin.Y, origin.Z);
        vehicle.GetPhysicsStates().GetStatesCcf(out double3 to, out _, out _);

        double fromLength = from.Length();
        double toLength = to.Length();

        if (fromLength <= 0.0 || toLength <= 0.0)
        {
            return double.NaN;
        }

        double cosine = Math.Clamp(double3.Dot(from / fromLength, to / toLength), -1.0, 1.0);

        return parent.MeanRadius * Math.Acos(cosine);
    }

    private static double ToleranceFraction(Vehicle vehicle)
    {
        ref readonly StructuralLoad load = ref vehicle.StructuralLoad;

        return Math.Max(load.GLoadFraction, load.DynamicPressureFraction);
    }

    private static int _vehicleCountAllCount = -1;
    private static Int128 _vehicleCountKey;
    private static int _vehicleCount;
    private static int CountMissionVehicles(Int128 launchKey)
    {
        CelestialSystem? system = Universe.CurrentSystem;

        if (system is null)
        {
            _vehicleCountAllCount = -1;
            return 0;
        }

        LookupCollection<Astronomical> all = system.All;

        if (all.Count == _vehicleCountAllCount && launchKey == _vehicleCountKey)
        {
            return _vehicleCount;
        }

        int count = 0;

        for (int i = 0; i < all.Count; i++)
        {
            if (all.GetIndex(i) is Vehicle other
                && !other.IsDisposed
                && other.LaunchGameTime.Nanoseconds == launchKey)
            {
                count++;
            }
        }

        _vehicleCountAllCount = all.Count;
        _vehicleCountKey = launchKey;
        _vehicleCount = count;
        return count;
    }

    private static void SamplePlannedBurns(Vehicle vehicle, Mission mission, double nowUniverseSeconds)
    {
        _burnTimes.Clear();

        FlightComputer? computer = vehicle.FlightComputer;
        BurnPlan? plan = computer?.BurnPlan;

        if (plan is null || !plan.HasActiveBurns)
        {
            mission.Events.ClearPredictions();
            return;
        }

        int count = plan.BurnCount;
        for (int i = 0; i < count; i++)
        {
            if (!plan.TryGetBurn(i, out Burn? burn) || burn is null || !burn.HasDeltaV)
            {
                continue;
            }

            _burnTimes.Add(mission.Clock.MissionTimeFor(burn.Time.Seconds(), nowUniverseSeconds));
        }

        mission.Events.SetPredictions(CollectionsMarshal.AsSpan(_burnTimes));
    }

    private static void SampleKinematics(Vehicle vehicle, TelemetrySnapshot snapshot)
    {
        snapshot.SurfaceSpeed = vehicle.GetSurfaceSpeed();
        snapshot.OrbitalSpeed = vehicle.GetInertialSpeed();
        double meanRadius = vehicle.Orbit?.Parent?.MeanRadius ?? 0.0;
        snapshot.Altitude = vehicle.GetBarometricAltitude();
        snapshot.RadarAltitude = vehicle.GetRadarAltitude();
        snapshot.Apoapsis = vehicle.Apoapsis - meanRadius;
        snapshot.Periapsis = vehicle.Periapsis - meanRadius;
        snapshot.GLoad = vehicle.AccelerationBody.Length() / StandardGravity;

        snapshot.TotalMass = vehicle.TotalMass;
        snapshot.PropellantMass = vehicle.PropellantMass;

        ReadOnlyPhysicsStates physics = vehicle.GetPhysicsStates();

        physics.GetStatesCci(out double3 positionCci, out double3 velocityCci, out _);
        double radius = positionCci.Length();
        snapshot.VerticalSpeed = radius > 0.0
            ? double3.Dot(velocityCci, positionCci / radius)
            : 0.0;

        float ambientPressure = physics.Environment.AtmosphericPressure;
        float ambientDensity = physics.Environment.AtmosphericDensity;
        float airspeed = physics.ComputeAirVelocityBody().Length();
        double gravity = physics.Environment.GravitationBub.Length();

        snapshot.AmbientPressure = ambientPressure;
        snapshot.AboveAtmosphere = ambientPressure <= 0f;
        snapshot.AmbientDensity = ambientDensity;
        snapshot.LocalGravity = (float)gravity;
        snapshot.DynamicPressure = 0.5f * ambientDensity * airspeed * airspeed;

        if (snapshot.DynamicPressure > snapshot.MaxDynamicPressure)
        {
            snapshot.MaxDynamicPressure = snapshot.DynamicPressure;
        }
    }

    private static void SampleDecouplers(Vehicle vehicle, TelemetrySnapshot snapshot)
    {
        PartTree parts = vehicle.Parts;

        if (parts is null)
        {
            return;
        }

        const Part.Connector.Flag surface =
            Part.Connector.Flag.ToSurface | Part.Connector.Flag.FromSurface;

        Span<Decoupler> decouplers = parts.Modules.Get<Decoupler>();
        int attached = 0;

        for (int i = 0; i < decouplers.Length; i++)
        {
            Part.Connector connector = decouplers[i].Connector;

            if (connector.Connection is not null && (connector.Flags & surface) != 0)
            {
                attached++;
            }
        }

        snapshot.AttachedRadialDecouplers = attached;
    }

    private static int EffectiveSequence(
        PartTree parts,
        ModuleStateful<EngineController, EngineControllerState, EngineControllerGlobalState, EmptyStruct>.StateList controllerStates)
    {
        DiagramSequencePicker picker = new(parts.SequenceList?.ActiveSequence ?? 0);
        var enumerator = controllerStates.ModulesAndStates.GetEnumerator();

        while (enumerator.MoveNext())
        {
            EngineController controller = enumerator.Current.Module;
            picker.Offer(controller.Sequence, controller.IsActive);
        }

        return picker.Result;
    }

    public struct DiagramSequencePicker(int activeSequence)
    {
        private readonly int _active = activeSequence;
        private int _nearestAhead = int.MaxValue;
        private bool _anyAtActive;

        public void Offer(int sequence, bool isActive)
        {
            if (BelongsOnDiagram(sequence, _active, isActive))
            {
                _anyAtActive = true;
                return;
            }

            if (sequence > _active && sequence < _nearestAhead)
            {
                _nearestAhead = sequence;
            }
        }

        public readonly int Result =>
            _anyAtActive || _nearestAhead == int.MaxValue ? _active : _nearestAhead;
    }

    public static bool BelongsOnDiagram(int sequence, int activeSequence, bool isActive)
        => sequence <= activeSequence || isActive;

    private static void SampleEngines(Vehicle vehicle, TelemetrySnapshot snapshot)
    {
        PartTree parts = vehicle.Parts;
        if (parts is null)
        {
            return;
        }

        if (!ModuleStateful<EngineController, EngineControllerState, EngineControllerGlobalState, EmptyStruct>
                .TryGetFrom(parts.States, out var controllerStates))
        {
            return;
        }

        if (!ModuleStateful<Rocket, RocketState, EmptyStruct, EmptyStruct>
                .TryGetFrom(parts.States, out var rocketStates))
        {
            return;
        }

        int activeSequence = EffectiveSequence(parts, controllerStates);
        snapshot.PartCount = parts.Count;

        float3 centreOfMass = vehicle.TotalMassPropsAsmb.Offset;
        float ambientPressure = snapshot.AmbientPressure;
        float totalThrust = 0f;

        var controllerEnumerator = controllerStates.ModulesAndStates.GetEnumerator();

        while (controllerEnumerator.MoveNext())
        {
            var entry = controllerEnumerator.Current;
            EngineController controller = entry.Module;
            ref readonly EngineControllerState controllerState = ref entry.State;
            bool controllerActive = controller.IsActive;

            if (!BelongsOnDiagram(controller.Sequence, activeSequence, controllerActive))
            {
                continue;
            }

            float largestExit = 0f;
            for (int r = 0; r < controller.Rockets.Length; r++)
            {
                if (TryGetThrustChamber(controller.Rockets[r], out RocketCore? chamber))
                {
                    largestExit = MathF.Max(largestExit, GetMaxExitRadius(chamber));
                }
            }
            float mainEngineThreshold = largestExit * MainNozzleRadiusFraction;
            float controllerThrottle = 0f;

            for (int r = 0; r < controller.Rockets.Length; r++)
            {
                Rocket rocket = controller.Rockets[r];
                ref readonly RocketState rocketState = ref rocketStates.GetState(rocket);

                controllerThrottle = MathF.Max(controllerThrottle, rocketState.Throttle);

                if (!TryGetThrustChamber(rocket, out RocketCore? core))
                {
                    continue;
                }

                ref readonly RocketCoreState coreState = ref parts.RocketCores.GetState(core);

                float exitRadius = GetMaxExitRadius(core);
                if (largestExit > 0f && exitRadius < mainEngineThreshold)
                {
                    continue;
                }

                EngineSample sample = default;
                sample.ExitRadius = exitRadius;
                sample.Sequence = controller.Sequence;
                sample.Throttle = rocketState.Throttle;
                sample.ChamberPressure = coreState.Conditions.Core.Pressure;
                sample.ChamberTemperature = coreState.Conditions.Core.Temperature;
                sample.MassFlowRate = coreState.MassFlowRate;
                sample.ThrustTimeRemaining = rocketState.GetActualThrustTime();
                sample.Status = ClassifyEngine(controllerActive, in rocketState);

                GetNozzleCentroid(core, out float x, out float y);
                sample.DiagramX = x;
                sample.DiagramY = y;

                if (sample.IsBurning)
                {
                    snapshot.BurningEngineCount++;
                }

                snapshot.Engines.Add(sample);
            }

            if (controllerActive && controllerThrottle > 0f)
            {
                totalThrust += controller
                    .ComputeActivePerformance(in controllerState, centreOfMass, ambientPressure, controllerThrottle)
                    .ThrustMax.Length();
            }
        }

        snapshot.Thrust = totalThrust;
        snapshot.TotalEngineCount = snapshot.Engines.Count;
        ComputeSizeFactors(snapshot);
        NormaliseDiagram(snapshot);
    }

    private static EngineStatus ClassifyEngine(bool controllerActive, ref readonly RocketState state)
    {
        if (!controllerActive)
        {
            return EngineStatus.Inactive;
        }

        if (!state.IsPropellantAvailable)
        {
            return EngineStatus.Starved;
        }

        if (state.Throttle <= 0f)
        {
            return EngineStatus.Armed;
        }

        return state.Throttle >= NominalThrottleThreshold
            ? EngineStatus.Nominal
            : EngineStatus.Throttled;
    }

    private static void ComputeSizeFactors(TelemetrySnapshot snapshot)
    {
        int count = snapshot.Engines.Count;
        if (count == 0)
        {
            return;
        }

        float maxRadius = 0f;
        for (int i = 0; i < count; i++)
        {
            maxRadius = MathF.Max(maxRadius, snapshot.Engines[i].ExitRadius);
        }

        for (int i = 0; i < count; i++)
        {
            EngineSample e = snapshot.Engines[i];
            e.SizeFactor = maxRadius > 0f ? Math.Clamp(e.ExitRadius / maxRadius, 0.25f, 1f) : 1f;
            snapshot.Engines[i] = e;
        }
    }

    private const float MainNozzleRadiusFraction = 0.4f;

    /// <summary>
    /// A rocket lists its thrust chamber first. Gas-generator rockets add the generator as a second
    /// core, whose turbine exhaust is not an engine of its own and must not get a dot on the diagram.
    /// </summary>
    private static bool TryGetThrustChamber(Rocket rocket, [NotNullWhen(true)] out RocketCore? chamber)
    {
        ReadOnlySpan<RocketCore> cores = rocket.Cores;
        chamber = cores.Length > 0 ? cores[0] : null;
        return chamber is not null;
    }

    private static float GetMaxExitRadius(RocketCore core)
    {
        RocketNozzle[]? nozzles = core.Nozzles;
        if (nozzles is null)
        {
            return 0f;
        }

        float max = 0f;
        for (int i = 0; i < nozzles.Length; i++)
        {
            max = MathF.Max(max, nozzles[i].FxExitRadius);
        }
        return max;
    }

    private static void GetNozzleCentroid(RocketCore core, out float x, out float y)
    {
        x = 0f;
        y = 0f;

        RocketNozzle[]? nozzles = core.Nozzles;
        if (nozzles is null || nozzles.Length == 0)
        {
            return;
        }

        float sumY = 0f, sumZ = 0f;
        int count = 0;

        for (int i = 0; i < nozzles.Length; i++)
        {
            RocketNozzle nozzle = nozzles[i];
            Part? part = nozzle.Parent;
            if (part is null)
            {
                continue;
            }

            float4x4 asmb2Vehicle = float4x4.Pack(part.MatrixAsmb2VehicleAsmb);
            float3 vehicleLocation = nozzle.LocationAsmb.Transform(asmb2Vehicle);

            sumY += vehicleLocation.Y;
            sumZ += vehicleLocation.Z;
            count++;
        }

        if (count == 0)
        {
            return;
        }

        x = sumY / count;
        y = sumZ / count;
    }

    private static void NormaliseDiagram(TelemetrySnapshot snapshot)
    {
        int count = snapshot.Engines.Count;
        if (count == 0)
        {
            return;
        }

        if (count == 1)
        {
            EngineSample only = snapshot.Engines[0];
            only.DiagramX = 0f;
            only.DiagramY = 0f;
            snapshot.Engines[0] = only;
            return;
        }
        float centreX = 0f, centreY = 0f;
        for (int i = 0; i < count; i++)
        {
            centreX += snapshot.Engines[i].DiagramX;
            centreY += snapshot.Engines[i].DiagramY;
        }
        centreX /= count;
        centreY /= count;

        float halfSpan = 0f;
        for (int i = 0; i < count; i++)
        {
            EngineSample e = snapshot.Engines[i];
            float dx = e.DiagramX - centreX;
            float dy = e.DiagramY - centreY;
            halfSpan = MathF.Max(halfSpan, MathF.Sqrt(dx * dx + dy * dy));
        }

        if (halfSpan <= 1e-4f)
        {
            for (int i = 0; i < count; i++)
            {
                float angle = MathF.Tau * i / count;
                EngineSample engine = snapshot.Engines[i];
                engine.DiagramX = MathF.Cos(angle) * 0.7f;
                engine.DiagramY = MathF.Sin(angle) * 0.7f;
                snapshot.Engines[i] = engine;
            }
            return;
        }

        float scale = 1f / halfSpan;
        for (int i = 0; i < count; i++)
        {
            EngineSample engine = snapshot.Engines[i];
            engine.DiagramX = (engine.DiagramX - centreX) * scale;
            engine.DiagramY = (engine.DiagramY - centreY) * scale;
            snapshot.Engines[i] = engine;
        }

        SeparateOverlaps(snapshot);
        BalanceClusters(snapshot);

        float maxRadius = 0f;
        for (int i = 0; i < count; i++)
        {
            EngineSample e = snapshot.Engines[i];
            maxRadius = MathF.Max(maxRadius, MathF.Sqrt(e.DiagramX * e.DiagramX + e.DiagramY * e.DiagramY));
        }

        if (maxRadius > 1f)
        {
            float shrink = 1f / maxRadius;
            for (int i = 0; i < count; i++)
            {
                EngineSample e = snapshot.Engines[i];
                e.DiagramX *= shrink;
                e.DiagramY *= shrink;
                snapshot.Engines[i] = e;
            }
        }
    }
    private const float OverlapEpsilon = 0.04f;
    private static void SeparateOverlaps(TelemetrySnapshot snapshot)
    {
        int count = snapshot.Engines.Count;
        Span<bool> handled = count <= 64 ? stackalloc bool[count] : new bool[count];

        for (int i = 0; i < count; i++)
        {
            if (handled[i])
            {
                continue;
            }

            EngineSample a = snapshot.Engines[i];

            _overlapGroup.Clear();
            _overlapGroup.Add(i);

            for (int j = i + 1; j < count; j++)
            {
                if (handled[j])
                {
                    continue;
                }

                EngineSample b = snapshot.Engines[j];
                float dx = b.DiagramX - a.DiagramX;
                float dy = b.DiagramY - a.DiagramY;
                if (dx * dx + dy * dy <= OverlapEpsilon * OverlapEpsilon)
                {
                    _overlapGroup.Add(j);
                }
            }

            foreach (int idx in _overlapGroup)
            {
                handled[idx] = true;
            }

            int groupSize = _overlapGroup.Count;
            if (groupSize < 2)
            {
                continue;
            }

            float radius = MathF.Min(0.18f + 0.02f * groupSize, 0.35f);
            for (int k = 0; k < groupSize; k++)
            {
                float angle = MathF.Tau * k / groupSize;
                int idx = _overlapGroup[k];
                EngineSample engine = snapshot.Engines[idx];
                engine.DiagramX = a.DiagramX + MathF.Cos(angle) * radius;
                engine.DiagramY = a.DiagramY + MathF.Sin(angle) * radius;
                snapshot.Engines[idx] = engine;
            }
        }
    }

    private static readonly List<int> _overlapGroup = new(16);
    private const float ClusterOuterRadius = 0.94f;

    /// <summary>
    /// Dynamically balances clustered engine pods (e.g. 4-engine booster pods)
    /// into surrounding empty diagram space while preserving relative pod geometry, quadrant positions,
    /// relative engine sizes, and distinct visual separation between separate stages/pods.
    /// </summary>
    private static void BalanceClusters(TelemetrySnapshot snapshot)
    {
        int count = snapshot.Engines.Count;
        if (count < 2)
        {
            return;
        }

        // 1. Find minimum separation between any distinct pair of engines
        float minSeparation = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            float ax = snapshot.Engines[i].DiagramX;
            float ay = snapshot.Engines[i].DiagramY;
            for (int j = i + 1; j < count; j++)
            {
                float dx = ax - snapshot.Engines[j].DiagramX;
                float dy = ay - snapshot.Engines[j].DiagramY;
                float d = MathF.Sqrt(dx * dx + dy * dy);
                if (d > 1e-4f && d < minSeparation)
                {
                    minSeparation = d;
                }
            }
        }

        if (minSeparation == float.MaxValue)
        {
            return;
        }

        // 2. Partition engines into clusters using breadth-first traversal
        float clusterThreshold = minSeparation * 1.8f;
        float clusterThresholdSq = clusterThreshold * clusterThreshold;

        Span<int> clusterIds = count <= 128 ? stackalloc int[count] : new int[count];
        Span<bool> visited = count <= 128 ? stackalloc bool[count] : new bool[count];
        Span<int> queue = count <= 128 ? stackalloc int[count] : new int[count];

        int clusterCount = 0;
        for (int i = 0; i < count; i++)
        {
            if (visited[i])
            {
                continue;
            }

            int clusterId = clusterCount++;
            int qHead = 0;
            int qTail = 0;

            visited[i] = true;
            clusterIds[i] = clusterId;
            queue[qTail++] = i;

            while (qHead < qTail)
            {
                int u = queue[qHead++];
                float ux = snapshot.Engines[u].DiagramX;
                float uy = snapshot.Engines[u].DiagramY;

                for (int v = 0; v < count; v++)
                {
                    if (visited[v])
                    {
                        continue;
                    }

                    float dx = ux - snapshot.Engines[v].DiagramX;
                    float dy = uy - snapshot.Engines[v].DiagramY;
                    if (dx * dx + dy * dy <= clusterThresholdSq)
                    {
                        visited[v] = true;
                        clusterIds[v] = clusterId;
                        queue[qTail++] = v;
                    }
                }
            }
        }

        if (clusterCount <= 1)
        {
            return;
        }

        // 3. Compute centroids and internal radii of each cluster
        Span<float> centroidsX = count <= 128 ? stackalloc float[clusterCount] : new float[clusterCount];
        Span<float> centroidsY = count <= 128 ? stackalloc float[clusterCount] : new float[clusterCount];
        Span<int> clusterSizes = count <= 128 ? stackalloc int[clusterCount] : new int[clusterCount];
        Span<float> internalRadii = count <= 128 ? stackalloc float[clusterCount] : new float[clusterCount];

        for (int i = 0; i < count; i++)
        {
            int c = clusterIds[i];
            centroidsX[c] += snapshot.Engines[i].DiagramX;
            centroidsY[c] += snapshot.Engines[i].DiagramY;
            clusterSizes[c]++;
        }

        for (int c = 0; c < clusterCount; c++)
        {
            if (clusterSizes[c] > 0)
            {
                float invSize = 1f / clusterSizes[c];
                centroidsX[c] *= invSize;
                centroidsY[c] *= invSize;
            }
        }

        for (int i = 0; i < count; i++)
        {
            int c = clusterIds[i];
            float dx = snapshot.Engines[i].DiagramX - centroidsX[c];
            float dy = snapshot.Engines[i].DiagramY - centroidsY[c];
            float r = MathF.Sqrt(dx * dx + dy * dy);
            if (r > internalRadii[c])
            {
                internalRadii[c] = r;
            }
        }

        float maxInternalRadius = 0f;
        float maxCentroidRadius = 0f;

        for (int c = 0; c < clusterCount; c++)
        {
            float cr = MathF.Sqrt(centroidsX[c] * centroidsX[c] + centroidsY[c] * centroidsY[c]);
            if (cr > maxCentroidRadius)
            {
                maxCentroidRadius = cr;
            }
            if (internalRadii[c] > maxInternalRadius)
            {
                maxInternalRadius = internalRadii[c];
            }
        }

        // If there are no multi-engine pods away from center, no expansion is needed
        if (maxInternalRadius <= 1e-4f || maxCentroidRadius <= 1e-4f)
        {
            return;
        }

        // 4. Calculate pairwise cluster clearance ratio rho
        // To guarantee distinct visual separation between separate clusters/cores:
        // interGap = alpha * d_ij - beta * (R_i + R_j) - 2 * beta * rDotBase
        // intraGap = beta * (d_min - 2 * rDotBase)
        // Requiring interGap >= Tuning.ClusterGapFactor * intraGap yields:
        // alpha * d_ij >= beta * (R_i + R_j + sepTerm)
        // where sepTerm = 2 * rDotBase + Tuning.ClusterGapFactor * intraGapBase
        float fillFraction = Tuning.NeighbourFillFraction;
        float rDotBase = minSeparation * 0.5f * fillFraction;
        float intraGapBase = minSeparation - 2f * rDotBase;
        float sepTerm = 2f * rDotBase + Tuning.ClusterGapFactor * intraGapBase;

        float maxRho = 0f;
        for (int i = 0; i < clusterCount; i++)
        {
            for (int j = i + 1; j < clusterCount; j++)
            {
                float dx = centroidsX[i] - centroidsX[j];
                float dy = centroidsY[i] - centroidsY[j];
                float d = MathF.Sqrt(dx * dx + dy * dy);
                if (d > 1e-4f)
                {
                    float rho = (internalRadii[i] + internalRadii[j] + sepTerm) / d;
                    if (rho > maxRho)
                    {
                        maxRho = rho;
                    }
                }
            }
        }

        if (maxRho <= 1e-4f)
        {
            return;
        }

        // 5. Compute optimal beta (cluster expansion) and alpha (centroid scale)
        // Outer boundary constraint: alpha * maxCentroidRadius + beta * maxInternalRadius <= ClusterOuterRadius
        // With alpha = beta * maxRho:
        float beta = ClusterOuterRadius / (maxRho * maxCentroidRadius + maxInternalRadius);
        float alpha = beta * maxRho;

        // Clamp to sensible visual bounds
        beta = Math.Clamp(beta, 1.0f, 1.8f);
        alpha = Math.Clamp(alpha, 0.60f, 1.0f);

        // If no meaningful change is needed, skip
        if (beta <= 1.02f && alpha >= 0.98f)
        {
            return;
        }

        // 6. Apply transformation to each engine
        for (int i = 0; i < count; i++)
        {
            int c = clusterIds[i];
            float cxOrig = centroidsX[c];
            float cyOrig = centroidsY[c];
            float cxNew = cxOrig * alpha;
            float cyNew = cyOrig * alpha;

            float ox = snapshot.Engines[i].DiagramX - cxOrig;
            float oy = snapshot.Engines[i].DiagramY - cyOrig;

            EngineSample sample = snapshot.Engines[i];
            sample.DiagramX = cxNew + ox * beta;
            sample.DiagramY = cyNew + oy * beta;
            snapshot.Engines[i] = sample;
        }
    }

    /// Sums propellant mass and capacity across every tank on the vehicle, no need to differentiate.
    private static void SamplePropellants(Vehicle vehicle, TelemetrySnapshot snapshot)
    {
        PartTree parts = vehicle.Parts;
        if (parts?.Tanks is null || parts.Moles is null)
        {
            return;
        }

        ReadOnlySpan<MoleState> moleStates = parts.Moles.States;
        Span<Tank> tanks = parts.Tanks.Modules;

        float aggregateMass = 0f;
        float aggregateCapacity = 0f;

        for (int t = 0; t < tanks.Length; t++)
        {
            List<Mole> moles = tanks[t].Moles;

            for (int m = 0; m < moles.Count; m++)
            {
                Mole mole = moles[m];
                int idx = mole.StatesIdx;
                if (idx < 0 || idx >= moleStates.Length)
                {
                    continue;
                }

                float capacity = mole.GetStoredMass(mole.ContainerVolume);

                if (capacity <= 0f)
                {
                    continue;
                }

                aggregateMass += moleStates[idx].Mass;
                aggregateCapacity += capacity;
            }
        }

        snapshot.PropellantCapacity = aggregateCapacity;
        snapshot.PropellantFraction = aggregateCapacity > 0f
            ? Math.Clamp(aggregateMass / aggregateCapacity, 0f, 1f)
            : 0f;
    }

}
