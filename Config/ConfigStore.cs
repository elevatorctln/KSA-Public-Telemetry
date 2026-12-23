using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using KSA;
using KSATelemetryOverlay.Rendering;

namespace KSATelemetryOverlay.Config;

public static class ConfigStore
{
    private const string LogPrefix = "[KSATelemetryOverlay] ";
    private const string FolderName = "KSATelemetryOverlay";
    private const string FileName = "config.json";
    private const double SaveIntervalSeconds = 1.0;

    private static readonly JsonSerializerOptions _options = new()
    {
        WriteIndented = true,
        IncludeFields = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() },
    };

    private static bool _dirty;
    private static double _sinceChange;
    private static OverlayConfig? _tracked;
    public static string DirectoryPath => Path.Combine(Constants.DocumentsFolderPath, FolderName);

    public static string FilePath => Path.Combine(DirectoryPath, FileName);

    // 2: the timeline went from a 240 to an 800 second window
    private const int CurrentVersion = 2;
    private const float OldTimelineWindow = 240f;

    private sealed class ConfigFile
    {
        [JsonPropertyName("version")]
        public int Version { get; set; }

        [JsonPropertyName("settings")]
        public OverlayConfig? Settings { get; set; }

        [JsonPropertyName("colors")]
        public Dictionary<string, string>? Colors { get; set; }

        [JsonPropertyName("tuning")]
        public Dictionary<string, double>? Tuning { get; set; }
    }
    public static OverlayConfig Load()
    {
        OverlayConfig config = new();
        string path = FilePath;

        try
        {

            if (!File.Exists(path))
            {
                OverlayPalette.ResetAll();
                Rendering.Tuning.ResetAll();
                Track(config);
                Console.WriteLine(LogPrefix + $"no config at {path}; using defaults.");
                return config;
            }

            JsonObject? root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            }) as JsonObject;

            List<string> dropped = [];

            if (root?["settings"] is JsonObject settings)
            {
                config = ReadSettings(settings, dropped);
                Upgrade(config, LoadVersion(root["version"]));
                Sanitise(config);
            }
            else
            {
                dropped.Add("settings");
            }

            OverlayPalette.ApplyOverrides(LoadSection<Dictionary<string, string>>(root?["colors"], "colors", dropped));
            Rendering.Tuning.ApplyOverrides(LoadSection<Dictionary<string, double>>(root?["tuning"], "tuning", dropped));

            if (dropped.Count > 0)
            {
                BackUpDamaged(path);
            }

            Console.WriteLine(LogPrefix + $"loaded config from {path}.");
        }
        catch (Exception ex)
        {
            config = new OverlayConfig();
            OverlayPalette.ResetAll();
            Rendering.Tuning.ResetAll();
            Console.WriteLine(LogPrefix + $"config load failed, using defaults: {ex.Message}");
            BackUpDamaged(path);
        }

        Track(config);
        return config;
    }

    public static void Track(OverlayConfig config) => _tracked = config;

    private static T? LoadSection<T>(JsonNode? node, string name, List<string> dropped) where T : class
    {
        if (node is null)
        {
            return null;
        }

        try
        {
            return node.Deserialize<T>(_options);
        }
        catch (JsonException ex)
        {
            Console.WriteLine(LogPrefix + $"ignoring the '{name}' section of the config: {ex.Message}");
            dropped.Add(name);
            return null;
        }
    }

    private static int LoadVersion(JsonNode? node)
        => node is JsonValue value && value.TryGetValue(out int version) ? version : 1;

    // Settings are always saved in full, so an old file pins old defaults the user never chose.
    private static void Upgrade(OverlayConfig config, int version)
    {
        if (version < 2 && config.TimelineWindowSeconds == OldTimelineWindow)
        {
            config.TimelineWindowSeconds = new OverlayConfig().TimelineWindowSeconds;
        }
    }

    /// Reads the settings, leaving out only the ones that can't be read so a typo costs one
    /// setting rather than all of them. The names left out are added to <paramref name="dropped"/>.
    internal static OverlayConfig ReadSettings(JsonObject settings, List<string> dropped)
    {
        try
        {
            return settings.Deserialize<OverlayConfig>(_options) ?? new OverlayConfig();
        }
        catch (JsonException)
        {
            // Find out which below
        }

        JsonObject readable = [];

        foreach (KeyValuePair<string, JsonNode?> entry in settings)
        {
            JsonObject single = new() { [entry.Key] = entry.Value?.DeepClone() };

            try
            {
                single.Deserialize<OverlayConfig>(_options);
                readable[entry.Key] = entry.Value?.DeepClone();
            }
            catch (JsonException ex)
            {
                dropped.Add(entry.Key);
                Console.WriteLine(LogPrefix + $"could not read '{entry.Key}' from the config, using its default: {ex.Message}");
            }
        }

        return readable.Deserialize<OverlayConfig>(_options) ?? new OverlayConfig();
    }

    /// The next save replaces the file, so keep a copy of anything that could not be read in full.
    private static void BackUpDamaged(string path)
    {
        try
        {
            File.Copy(path, path + ".bak", overwrite: true);
            Console.WriteLine(LogPrefix + $"the original config was kept as {path}.bak.");
        }
        catch (Exception ex)
        {
            Console.WriteLine(LogPrefix + $"could not back up the config: {ex.Message}");
        }
    }

    public static void MarkDirty()
    {
        _dirty = true;
        _sinceChange = 0.0;
    }

    public static void Flush(double dt)
    {
        if (!_dirty)
        {
            return;
        }

        _sinceChange += dt;
        if (_sinceChange < SaveIntervalSeconds)
        {
            return;
        }

        SaveNow();
    }

    public static void SaveNow()
    {
        _dirty = false;
        _sinceChange = 0.0;

        if (_tracked is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(DirectoryPath);

            ConfigFile file = new()
            {
                Version = CurrentVersion,
                Settings = _tracked,
                Colors = OverlayPalette.CaptureOverrides(),
                Tuning = Rendering.Tuning.CaptureOverrides(),
            };

            string path = FilePath;
            string temp = path + ".tmp";

            File.WriteAllText(temp, JsonSerializer.Serialize(file, _options));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine(LogPrefix + $"config save failed: {ex.Message}");
        }
    }

    private static void Sanitise(OverlayConfig config)
    {
        config.Scale = Math.Clamp(config.Scale, OverlayConfig.MinScale, OverlayConfig.MaxScale);
        config.Opacity = Math.Clamp(config.Opacity, OverlayConfig.MinOpacity, OverlayConfig.MaxOpacity);
        config.SmoothingSeconds = Math.Clamp(
            config.SmoothingSeconds, OverlayConfig.MinSmoothing, OverlayConfig.MaxSmoothing);
        config.TimelineWindowSeconds = Math.Clamp(
            config.TimelineWindowSeconds, OverlayConfig.MinTimelineWindow, OverlayConfig.MaxTimelineWindow);
        config.CountdownSeconds = Math.Clamp(
            config.CountdownSeconds, OverlayConfig.MinCountdown, OverlayConfig.MaxCountdown);
        config.SpeedArcFullScale = Math.Clamp(
            config.SpeedArcFullScale, OverlayConfig.MinSpeedArc, OverlayConfig.MaxSpeedArc);
        config.AltitudeArcFullScaleKm = Math.Clamp(
            config.AltitudeArcFullScaleKm, OverlayConfig.MinAltitudeArc, OverlayConfig.MaxAltitudeArc);
        config.GForceArcFullScale = Math.Clamp(
            config.GForceArcFullScale, OverlayConfig.MinGForceArc, OverlayConfig.MaxGForceArc);
        config.EngineDiagramRotation = Math.Clamp(
            config.EngineDiagramRotation,
            OverlayConfig.MinEngineRotation,
            OverlayConfig.MaxEngineRotation);
        config.FreezeAtToleranceFraction = Math.Clamp(
            config.FreezeAtToleranceFraction,
            OverlayConfig.MinFreezeTolerance,
            OverlayConfig.MaxFreezeTolerance);
        config.ObsServerPort = Math.Clamp(config.ObsServerPort, 1024, 65535);
        config.VideoStreamFps = Math.Clamp(config.VideoStreamFps, 10, 60);
        config.VideoStreamQuality = Math.Clamp(config.VideoStreamQuality, 20, 100);
        config.VideoStreamMaxHeight = Math.Clamp(config.VideoStreamMaxHeight, 360, 2160);
        config.RecordFps = Math.Clamp(config.RecordFps, 15, 60);
        config.RecordMaxHeight = Math.Clamp(config.RecordMaxHeight, 240, 2160);
        config.ReplayOverlayOffset = Math.Clamp(
            config.ReplayOverlayOffset, OverlayConfig.MinReplayOffset, OverlayConfig.MaxReplayOffset);
        config.ReplayIntroLeadSeconds = Math.Clamp(
            config.ReplayIntroLeadSeconds, OverlayConfig.MinIntroLead, OverlayConfig.MaxIntroLead);
        config.ReplayFinalizeSpeed = Math.Clamp(
            config.ReplayFinalizeSpeed, OverlayConfig.MinFinalizeSpeed, OverlayConfig.MaxFinalizeSpeed);

        if (!Enum.IsDefined(config.DisplayMode))
        {
            config.DisplayMode = OverlayDisplayMode.InGameOnly;
        }

        config.LeftSlots = SanitiseSlots(config.LeftSlots, [ReadoutKind.Speed, ReadoutKind.Altitude]);
        config.RightSlots = SanitiseSlots(config.RightSlots, [ReadoutKind.GForce]);

        if (string.IsNullOrWhiteSpace(config.MissionName))
        {
            config.MissionName = null;
        }

        config.Windows ??= [];
        config.Windows.RemoveAll(static w => w is null || string.IsNullOrEmpty(w.Id));

        config.MissionEpochs ??= [];
        config.MissionOrigins ??= [];
        config.MutedNotifications ??= [];
    }

    private static ReadoutKind[] SanitiseSlots(ReadoutKind[]? slots, ReadoutKind[] fallback)
    {
        if (slots is null || slots.Length == 0)
        {
            return fallback;
        }

        int count = Math.Min(slots.Length, OverlayConfig.MaxSlotsPerSide);
        ReadoutKind[] trimmed = new ReadoutKind[count];

        for (int i = 0; i < count; i++)
        {
            trimmed[i] = Enum.IsDefined(slots[i]) ? slots[i] : ReadoutKind.Speed;
        }

        return trimmed;
    }
}
