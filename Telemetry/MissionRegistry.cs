using System.Globalization;

namespace KSATelemetryOverlay.Telemetry;
public readonly record struct LaunchOrigin(string Body, double X, double Y, double Z);

public sealed class Mission(Int128 key)
{
    public readonly Int128 Key = key;
    public readonly MissionClock Clock = new();
    public readonly MissionEventLog Events = new();
    /// Every vehicle seen flying this mission: the original and the stages that came off it.
    public readonly HashSet<string> Vehicles = new(StringComparer.Ordinal);
    public LaunchOrigin? Origin;
    public double LastSeenUniverseSeconds;
    public long LastTouched;

    public void Reset()
    {
        Clock.Reset();
        Events.Reset();
        Origin = null;
    }

    /// The game names a separated stage after the vehicle it left, plus an underscore and a suffix.
    public bool IsRelated(string vehicleId)
    {
        if (Vehicles.Contains(vehicleId))
        {
            return true;
        }

        foreach (string known in Vehicles)
        {
            if (vehicleId.Length > known.Length
                && vehicleId[known.Length] == '_'
                && vehicleId.StartsWith(known, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

public sealed class MissionRegistry
{
    private const double RevertToleranceSeconds = 1.0;
    private const int Capacity = 8;
    private const int EpochCapacity = 32;
    private readonly List<Mission> _missions = [];
    private readonly Dictionary<Int128, double> _epochs = [];
    private readonly Dictionary<Int128, LaunchOrigin> _origins = [];
    private long _clock;
    public int Count => _missions.Count;

    public bool EpochsChanged { get; private set; }

    /// True when the last Resolve found that game time had gone back, as after a revert.
    public bool RevertedThisFrame { get; private set; }

    /// <summary>
    /// The mission a vehicle belongs to. <paramref name="launchKey"/> is when the game created the
    /// vehicle, which separated stages inherit, but unrelated vehicles created at the same moment share it.
    /// </summary>
    public Mission Resolve(
        Int128 launchKey, string vehicleId, double nowUniverseSeconds, bool hasLaunched, bool onGround)
    {
        RevertedThisFrame = false;

        Mission? mission = Find(launchKey, vehicleId, hasLaunched || !onGround);

        if (mission is null)
        {
            mission = new Mission(launchKey) { LastTouched = ++_clock };
            _missions.Add(mission);
            Evict();
        }
        else if (nowUniverseSeconds < mission.LastSeenUniverseSeconds - RevertToleranceSeconds)
        {
            mission.Reset();
            RevertedThisFrame = true;
        }

        mission.Vehicles.Add(vehicleId);

        // A saved liftoff is only for picking up a flight already under way. On a vehicle that has
        // not launched, or that was seen on the ground, it belongs to an attempt that was reverted.
        if (hasLaunched
            && !mission.Clock.HasLiftoff
            && !mission.Clock.SawGrounded
            && _epochs.TryGetValue(launchKey, out double epoch)
            && epoch <= nowUniverseSeconds)
        {
            mission.Clock.SeedLiftoff(epoch);
            mission.Origin = _origins.TryGetValue(launchKey, out LaunchOrigin origin) ? origin : null;
        }

        mission.LastSeenUniverseSeconds = nowUniverseSeconds;
        mission.LastTouched = ++_clock;

        return mission;
    }

    private Mission? Find(Int128 launchKey, string vehicleId, bool flying)
    {
        Mission? inFlight = null;

        for (int i = 0; i < _missions.Count; i++)
        {
            Mission mission = _missions[i];

            if (mission.Key != launchKey)
            {
                continue;
            }

            if (mission.IsRelated(vehicleId))
            {
                return mission;
            }

            // Not every stage keeps the family name, so one already flying joins the latest flight
            if (flying && mission.Clock.HasLiftoff
                && (inFlight is null || mission.LastTouched > inFlight.LastTouched))
            {
                inFlight = mission;
            }
        }

        return inFlight;
    }

    public void RecordLiftoff(Mission mission, LaunchOrigin origin)
    {
        Int128 launchKey = mission.Key;
        double liftoffUniverseSeconds = mission.Clock.LiftoffUniverseSeconds;
        mission.Origin = origin;

        if (_epochs.TryGetValue(launchKey, out double known)
            && Math.Abs(known - liftoffUniverseSeconds) < 1e-6)
        {
            return;
        }

        _epochs[launchKey] = liftoffUniverseSeconds;
        _origins[launchKey] = origin;
        EpochsChanged = true;
        EvictEpochs();
    }

    public Dictionary<string, double> CaptureEpochs()
    {
        EpochsChanged = false;

        Dictionary<string, double> saved = new(_epochs.Count, StringComparer.Ordinal);

        foreach (KeyValuePair<Int128, double> entry in _epochs)
        {
            saved[entry.Key.ToString(CultureInfo.InvariantCulture)] = entry.Value;
        }

        return saved;
    }

    public Dictionary<string, SavedOrigin> CaptureOrigins()
    {
        Dictionary<string, SavedOrigin> saved = new(_origins.Count, StringComparer.Ordinal);

        foreach (KeyValuePair<Int128, LaunchOrigin> entry in _origins)
        {
            saved[entry.Key.ToString(CultureInfo.InvariantCulture)] = new SavedOrigin
            {
                Body = entry.Value.Body,
                X = entry.Value.X,
                Y = entry.Value.Y,
                Z = entry.Value.Z,
            };
        }

        return saved;
    }

    public void ApplyEpochs(
        Dictionary<string, double>? saved, Dictionary<string, SavedOrigin>? origins = null)
    {
        _epochs.Clear();
        _origins.Clear();
        EpochsChanged = false;

        if (saved is not null)
        {
            foreach (KeyValuePair<string, double> entry in saved)
            {
                if (TryParseKey(entry.Key, out Int128 key))
                {
                    _epochs[key] = entry.Value;
                }
            }
        }

        if (origins is not null)
        {
            foreach (KeyValuePair<string, SavedOrigin> entry in origins)
            {
                if (entry.Value is { Body.Length: > 0 } origin && TryParseKey(entry.Key, out Int128 key))
                {
                    _origins[key] = new LaunchOrigin(origin.Body, origin.X, origin.Y, origin.Z);
                }
            }
        }

        EvictEpochs();
    }

    private static bool TryParseKey(string text, out Int128 key)
        => Int128.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out key);

    public void Clear() => _missions.Clear();
    private void EvictEpochs()
    {
        while (_epochs.Count > EpochCapacity)
        {
            Int128 oldest = default;
            bool found = false;

            foreach (Int128 key in _epochs.Keys)
            {
                if (!found || key < oldest)
                {
                    oldest = key;
                    found = true;
                }
            }

            _epochs.Remove(oldest);
            _origins.Remove(oldest);
        }
    }

    private void Evict()
    {
        while (_missions.Count > Capacity)
        {
            int oldest = 0;

            for (int i = 1; i < _missions.Count; i++)
            {
                if (_missions[i].LastTouched < _missions[oldest].LastTouched)
                {
                    oldest = i;
                }
            }

            _missions.RemoveAt(oldest);
        }
    }
}
