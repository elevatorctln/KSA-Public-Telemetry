using System.IO;
using Brutal.ImGuiApi;
using KSA;
using KSATelemetryOverlay.Recording;

namespace KSATelemetryOverlay.Rendering;

/// The Recorder page of the settings window.
internal static class RecorderSettings
{
    private static readonly string[] _resolutions = ["720p", "1080p", "1440p"];
    private static readonly int[] _heights = [720, 1080, 1440];
    private static readonly string[] _frameRates = ["30 fps", "60 fps"];
    private static readonly int[] _rates = [30, 60];

    private static ImInputString? _ffmpegPath;

    public static bool Draw(OverlayConfig config)
    {
        FlightRecorder recorder = FlightRecorder.Instance;
        bool changed = false;

        // Turning the recorder off mid-recording would pull the capture hook out from under it
        ConsoleStyle.PushDisabled(recorder.State != RecordingState.Idle);
        changed |= SettingsRows.Toggle("Flight recorder", ref config.EnableFlightRecorder,
            "Records the flight without the game HUD, then adds the telemetry overlay and saves an MP4.");
        ConsoleStyle.PopDisabled();

        if (!config.EnableFlightRecorder)
        {
            return changed;
        }

        DrawProblems();
        string? ffmpeg = FfmpegEncoder.FindFfmpegCached(config.FfmpegPath, TelemetryOverlayMod.ModDirectory);
        DrawStatus(recorder, ffmpeg);

        changed |= SettingsUi.DrawKeyBinding("Record key", ref config.RecordKey, SettingsUi.KeySlot.Record,
            "Starts and stops recording in flight.");

        ConsoleWidgets.RegionHeader("Video");
        changed |= Pick("Resolution", _resolutions, _heights, ref config.RecordMaxHeight, fallback: 1080);
        changed |= Pick("Frame rate", _frameRates, _rates, ref config.RecordFps, fallback: 30);
        changed |= SettingsRows.Toggle("Game audio", ref config.RecordAudio);

        ConsoleWidgets.RegionHeader("Overlay in replay");
        changed |= SettingsRows.Toggle("Include overlay", ref config.RecordOverlay,
            "When off, the clean video is saved as soon as you stop.");

        ConsoleStyle.PushDisabled(!config.RecordOverlay);
        changed |= SettingsRows.Slider("Show before liftoff", ref config.ReplayIntroLeadSeconds,
            OverlayConfig.MinIntroLead, OverlayConfig.MaxIntroLead, 1f, "{0:0} s",
            "How long before liftoff the overlay appears in the replay.");
        changed |= SettingsRows.Slider("Timing offset", ref config.ReplayOverlayOffset,
            OverlayConfig.MinReplayOffset, OverlayConfig.MaxReplayOffset, 0.05f, "{0:+0.00;-0.00;0.00} s",
            "Above zero delays the overlay. Leave at 0 unless it looks out of step with the video.");
        changed |= SettingsRows.SliderInt("Finishing speed", ref config.ReplayFinalizeSpeed,
            OverlayConfig.MinFinalizeSpeed, OverlayConfig.MaxFinalizeSpeed, "x",
            "Overlay frames added per game frame after the flight. Higher finishes sooner but slows the game more.");
        ConsoleStyle.PopDisabled();

        ConsoleWidgets.RegionHeader("Automatic");
        changed |= SettingsRows.Toggle("Start at ignition", ref config.AutoRecordOnLiftoff);
        changed |= SettingsRows.Toggle("Stop at mission end", ref config.AutoStopOnMissionEnd,
            "Stops a few seconds after landing or losing the vehicle.");

        ConsoleWidgets.RegionHeader("Files");
        changed |= DrawFiles(config, recorder, ffmpeg);

        return changed;
    }

    /// One line for the window footer.
    public static string FooterText(FlightRecorder recorder)
    {
        if (recorder.IsRecording)
        {
            TimeSpan elapsed = TimeSpan.FromSeconds(Math.Max(0, recorder.ElapsedSeconds));
            return $"RECORDING {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
        }

        if (recorder.IsFinalizing)
        {
            return $"FINISHING REPLAY {recorder.FinalizeProgressPercent}%";
        }

        return recorder.IsSaving ? "SAVING RECORDING" : "CHANGES SAVE AUTOMATICALLY";
    }

    private static void DrawProblems()
    {
        if (GameCaptureHook.ErrorMessage is { } hookError)
        {
            SettingsRows.Error("Recording doesn't work with this version of the game: " + hookError);
        }

        if (GameSettings.UiPixelCulling())
        {
            SettingsRows.Warning("UI pixel culling is on, so the HUD leaves black boxes in replays. "
                + "Turn it off in the game's graphics settings before recording.");
        }
    }

    private static void DrawStatus(FlightRecorder recorder, string? ffmpeg)
    {
        if (recorder.IsFinalizing || recorder.IsSaving)
        {
            SettingsRows.Value("Recording", recorder.IsFinalizing ? $"Finishing {recorder.FinalizeProgressPercent}%" : "Saving",
                "This can take a few minutes. If the game closes first, the video is kept without the overlay.");
            return;
        }

        if (recorder.IsRecording)
        {
            if (SettingsRows.Button("Recording", "STOP"))
            {
                recorder.StopRecording();
            }

            return;
        }

        if (ffmpeg is null)
        {
            SettingsRows.Error("FFmpeg wasn't found. Install it, or set its location under Files.");
        }

        ConsoleStyle.PushDisabled(ffmpeg is null || !GameCaptureHook.Installed);

        if (SettingsRows.Button("Recording", "START")
            && TelemetryOverlayApi.CurrentConfig is { } config && GameCaptureHook.CurrentSnapshot is { } snapshot)
        {
            recorder.StartRecording(config, snapshot, TelemetryOverlayMod.ModDirectory);
        }

        ConsoleStyle.PopDisabled();
    }

    private static bool DrawFiles(OverlayConfig config, FlightRecorder recorder, string? ffmpeg)
    {
        if (SettingsRows.Button("Recordings", "OPEN FOLDER", FlightRecorder.GetDefaultRecordingsDirectory()))
        {
            FlightRecorder.OpenRecordingsFolder(config.RecordingsFolder);
        }

        if (!string.IsNullOrEmpty(recorder.LastSavedPath))
        {
            SettingsRows.Value("Last saved", $"{recorder.LastSavedSizeMb:F1} MB", Path.GetFileName(recorder.LastSavedPath));
        }

        bool changed = false;

        // Only needed where FFmpeg isn't found by itself
        if (ffmpeg is null || !string.IsNullOrEmpty(config.FfmpegPath))
        {
            _ffmpegPath ??= new ImInputString(512, config.FfmpegPath ?? string.Empty);

            if (SettingsRows.Text("FFmpeg location", _ffmpegPath, "Full path of the FFmpeg program."))
            {
                string typed = _ffmpegPath.ToString().Trim().Trim('"');
                config.FfmpegPath = typed.Length == 0 ? null : typed;
                changed = true;
            }
        }

        if (ffmpeg is null)
        {
            return changed;
        }

        // The probe launches FFmpeg several times; never run it on the UI thread
        bool known = FfmpegEncoder.TryGetCachedCodec(ffmpeg, out string codec);

        if (!known)
        {
            FfmpegEncoder.WarmUpCodecDetection(ffmpeg);
        }

        ConsoleStyle.PushDisabled(!known || recorder.State != RecordingState.Idle);

        if (SettingsRows.Button("Encoder", known ? FfmpegEncoder.CodecShortName(codec) : "Detecting...",
            "The fastest video encoder found on this computer. Click to detect it again."))
        {
            FfmpegEncoder.InvalidateCodecCache();
            FfmpegEncoder.WarmUpCodecDetection(ffmpeg);
        }

        ConsoleStyle.PopDisabled();
        return changed;
    }

    private static bool Pick(string label, string[] names, int[] values, ref int value, int fallback)
    {
        int active = Array.IndexOf(values, value);
        int clicked = SettingsRows.Segments(label, names, active >= 0 ? active : Array.IndexOf(values, fallback));

        if (clicked < 0 || values[clicked] == value)
        {
            return false;
        }

        value = values[clicked];
        return true;
    }
}
