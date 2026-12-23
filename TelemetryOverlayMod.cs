using Brutal.ImGuiApi;
using KSA;
using KSATelemetryOverlay.Config;
using KSATelemetryOverlay.Recording;
using KSATelemetryOverlay.Rendering;
using KSATelemetryOverlay.Telemetry;
using StarMap.API;
using StarMap.API.Services;

namespace KSATelemetryOverlay;

[StarMapMod]
public class TelemetryOverlayMod
{
    private const string LogPrefix = "[KSATelemetryOverlay] ";

    public static string? ModDirectory { get; private set; }

    private const string MenuLabel = "Telemetry Overlay";

    private readonly IModMenuService _modMenu;
    private IDisposable? _menuItem;

    private readonly TelemetrySnapshot _snapshot = new();
    private readonly WindowHost _windows = new();

    private OverlayConfig? _config;
    private OverlayRenderer? _renderer;

    private bool _disabled;
    private readonly FailureGuard _sampling = new(FailureTolerance);
    private readonly FailureGuard _drawing = new(FailureTolerance);
    private readonly FailureGuard _startup = new(FailureTolerance);
    private string? _modDirectory;
    private string _lastWindowVehicle = string.Empty;

    public TelemetryOverlayMod(IModMenuService modMenu)
    {
        _modMenu = modMenu;
    }

    [StarMapBeforeMain]
    public void OnBeforeMain()
    {
        Console.WriteLine(LogPrefix + "loading");
    }

    [StarMapImmediateLoad]
    public void OnImmediateLoad(Mod mod)
    {
        _modDirectory = mod.DirectoryPath;
        ModDirectory = mod.DirectoryPath;
        Console.WriteLine(LogPrefix + $"attached to KSA mod '{mod.Id}'");
    }

    [StarMapAllModsLoaded]
    public void OnAllModsLoaded()
    {
        try
        {
            _config = ConfigStore.Load();
            TelemetryOverlayApi.CurrentConfig = _config;
            TelemetrySampler.Missions.ApplyEpochs(_config.MissionEpochs, _config.MissionOrigins);
            HiddenUiPatch.Install(DrawFromHook);

            Console.WriteLine(LogPrefix + (HiddenUiPatch.Installed
                ? "overlay will stay up when the game UI is hidden."
                : $"overlay will hide with the game UI: {HiddenUiPatch.Failure}."));
            _renderer = new OverlayRenderer(_config);
            SettingsUi.Bind(_config, _windows);
            _menuItem = _modMenu.AddModMenuItem(MenuLabel, SettingsUi.OpenWindow);
            TuningUi.Bind(_renderer);

            if (_config.EnableFlightRecorder)
            {
                GameCaptureHook.Install();

                // Probe the hardware encoder now, in the background, rather than on the first recording
                if (FfmpegEncoder.FindFfmpeg(_config.FfmpegPath, _modDirectory) is { } ffmpeg)
                {
                    FfmpegEncoder.WarmUpCodecDetection(ffmpeg);
                }
            }

            Console.WriteLine(
                LogPrefix + $"ready - {_config.ToggleKey} toggles the overlay, " +
                $"{_config.SettingsKey} opens settings (or use the Mods menu).");
        }
        catch (Exception ex)
        {
            Fail(_startup, "starting up", ex);
        }
    }

    [StarMapAfterOnFrame]
    public void OnAfterFrame(double currentPlayerTime, double dtPlayer)
    {
        if (_disabled || _config is null)
        {
            return;
        }

        try
        {
            TelemetrySampler.Sample(_snapshot, _config, dtPlayer);
            GameCaptureHook.SetCurrentSnapshot(_snapshot, dtPlayer);

            bool needsCapture = _config.EnableFlightRecorder || GameCaptureHook.ExternalCaptureRequested;
            if (needsCapture && !GameCaptureHook.Installed)
            {
                GameCaptureHook.Install();
            }
            else if (!needsCapture && GameCaptureHook.Installed && FlightRecorder.Instance.State == RecordingState.Idle)
            {
                GameCaptureHook.Uninstall();
            }

            FlightRecorder.Instance.Update(dtPlayer, _snapshot, _config, _modDirectory);
            TelemetryOverlayApi.NotifyTelemetrySampled(_snapshot, _config, dtPlayer);
            HiddenUiPatch.RecordDelta(dtPlayer);

            // Not in the draw path: that is skipped while the game UI and the overlay are both hidden
            HandleHotkeys(_config);
            SaveChanges(_config, dtPlayer);
            _sampling.Succeeded();
        }
        catch (Exception ex)
        {
            Fail(_sampling, "sampling", ex);
        }
    }

    [StarMapAfterGui]
    public void OnAfterGui(double dt)
    {
        // Only a fallback: the DrawFps hook draws every frame, and this one can be skipped by the JIT
        if (HiddenUiPatch.Installed)
        {
            return;
        }

        DrawEverything(dt, gameUiHidden: false);
    }

    private void DrawFromHook(double dt, bool gameUiHidden)
    {
        if (_config is null || (gameUiHidden && !_config.ShowWhenGameUiHidden))
        {
            return;
        }

        DrawEverything(dt, gameUiHidden);
    }

    private void DrawEverything(double dt, bool gameUiHidden)
    {
        if (_disabled || _config is null || _renderer is null)
        {
            return;
        }

        try
        {
            OverlayFonts.TryLoad(_modDirectory);

            _windows.EnsureBuilt(_config);
            _windows.Update(_snapshot, _config, dt);

            if (!string.Equals(_lastWindowVehicle, _snapshot.VehicleName, StringComparison.Ordinal))
            {
                _lastWindowVehicle = _snapshot.VehicleName;
                _windows.ResetPanels();
            }

            _renderer.Draw(_snapshot, dt);

            if (!gameUiHidden)
            {
                SettingsUi.DrawWindow();
                TuningUi.Draw();
            }

            if (_windows.CaptureInto(_config))
            {
                ConfigStore.MarkDirty();
            }

            FlightRecorder.Instance.DrawToastNotification();
            _drawing.Succeeded();
        }
        catch (Exception ex)
        {
            Fail(_drawing, "drawing", ex);
        }
    }

    [StarMapUnload]
    public void OnUnload()
    {
        _menuItem?.Dispose();
        _menuItem = null;

        if (_config is not null)
        {
            _windows.CaptureInto(_config);
            ConfigStore.SaveNow();
        }

        _windows.HideAll();

        try
        {
            FlightRecorder.Instance.Dispose();
        }
        catch { }

        try
        {
            GameCaptureHook.Uninstall();
        }
        catch { }

        try
        {
            _renderer?.RestoreFlightUi();
        }
        catch (Exception ex)
        {
            Console.WriteLine(LogPrefix + $"could not restore the flight HUD: {ex.Message}");
        }

        TelemetrySampler.Reset();
        TelemetryOverlayApi.CurrentConfig = null;
        Console.WriteLine(LogPrefix + "unloaded");
    }

    private static void SaveChanges(OverlayConfig config, double dt)
    {
        if (TelemetrySampler.Missions.EpochsChanged)
        {
            config.MissionEpochs = TelemetrySampler.Missions.CaptureEpochs();
            config.MissionOrigins = TelemetrySampler.Missions.CaptureOrigins();
            ConfigStore.MarkDirty();
        }

        ConfigStore.Flush(dt);
    }

    private static void HandleHotkeys(OverlayConfig config)
    {
        if (ImGui.GetCurrentContext().IsNull() || ImGui.GetIO().WantTextInput || SettingsUi.IsCapturingKey)
        {
            return;
        }

        if (ImGui.IsKeyPressed(config.ToggleKey, repeat: false))
        {
            config.Enabled = !config.Enabled;
            ConfigStore.MarkDirty();
        }

        if (ImGui.IsKeyPressed(config.SettingsKey, repeat: false))
        {
            SettingsUi.ToggleWindow();
        }

        if (ImGui.IsKeyPressed(config.CountdownKey, repeat: false))
        {
            if (TelemetrySampler.IsCountingDown)
            {
                TelemetrySampler.CancelCountdown();
            }
            else
            {
                TelemetrySampler.StartCountdown(config.CountdownSeconds);
            }
        }
    }

    private const int FailureTolerance = 10;

    private void Fail(FailureGuard guard, string stage, Exception ex)
    {
        guard.Failed();

        if (guard.IsFirst)
        {
            Console.WriteLine(LogPrefix + $"error while {stage}: {ex}");
        }

        if (!guard.Exhausted)
        {
            return;
        }

        _disabled = true;
        Console.WriteLine(
            LogPrefix + $"disabled after {guard.Consecutive} consecutive error(s) while {stage}.");

        // Nothing updates the recorder from here on, so keep what it has
        FlightRecorder.Instance.StopRecording();

        try
        {
            _renderer?.RestoreFlightUi();
        }
        catch (Exception restoreEx)
        {
            Console.WriteLine(LogPrefix + $"could not restore the flight HUD: {restoreEx.Message}");
        }
    }
}
