using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using KSATelemetryOverlay.Config;
using KSATelemetryOverlay.Recording;
using KSATelemetryOverlay.Telemetry;

namespace KSATelemetryOverlay.Rendering;

/// The settings window: a side menu and one page at a time, like the game's own settings screen.
public static class SettingsUi
{
    private static readonly float2 _size = new(600f, 480f);
    private static readonly string[] _pages = ["General", "Elements", "Gauges", "Events", "Style", "Recorder"];
    private static readonly string[] _pagesWithObs = [.. _pages, "OBS"];

    private static readonly ReadoutKind[] _readoutKinds = Enum.GetValues<ReadoutKind>();
    private static readonly SpeedReference[] _speedReferences = Enum.GetValues<SpeedReference>();

    private static OverlayConfig? _config;
    private static WindowHost? _windows;
    private static ImInputString? _missionName;
    private static bool _windowOpen;
    private static int _page;

    internal enum KeySlot : byte { None, Toggle, Settings, Countdown, Record }
    private static KeySlot _capturing;
    private static int _captureFrame = -10;

    /// True while a key binding waits for its key, and just after, so the key that sets a binding
    /// doesn't also trigger it. Goes by when the prompt was last drawn: closing the settings window
    /// in the middle must not leave every hotkey switched off.
    public static bool IsCapturingKey => ImGui.GetFrameCount() - _captureFrame <= 1;

    private static readonly ImGuiKey[] _modifierKeys =
    [
        ImGuiKey.LeftCtrl, ImGuiKey.LeftShift, ImGuiKey.LeftAlt, ImGuiKey.LeftSuper,
        ImGuiKey.RightCtrl, ImGuiKey.RightShift, ImGuiKey.RightAlt, ImGuiKey.RightSuper,
    ];

    private static readonly (string Label, string Field)[] _editableColors =
    [
        ("Highlight", nameof(OverlayStyle.ArcFill)),
        ("Arc track",            nameof(OverlayStyle.ArcTrack)),
        ("Caution",              nameof(OverlayStyle.Caution)),
        ("Critical",             nameof(OverlayStyle.Critical)),
        ("Primary text",         nameof(OverlayStyle.TextPrimary)),
        ("Secondary text",       nameof(OverlayStyle.TextMuted)),
        ("Dim text",             nameof(OverlayStyle.TextDim)),
        ("Engine, nominal",     nameof(OverlayStyle.EngineNominal)),
        ("Engine, throttled",   nameof(OverlayStyle.EngineThrottled)),
        ("Engine, armed",       nameof(OverlayStyle.EngineArmed)),
        ("Engine, starved",     nameof(OverlayStyle.EngineStarved)),
        ("Engine, inactive",    nameof(OverlayStyle.EngineInactive)),
        ("Backdrop fade",        nameof(OverlayStyle.ShelfBottom)),
        ("Shelf plates",         nameof(OverlayStyle.ShelfBox)),
        ("Gauge plate",          nameof(OverlayStyle.GaugePlate)),
        ("Gauge rim",            nameof(OverlayStyle.GaugeRim)),
        ("Timeline, elapsed",   nameof(OverlayStyle.TimelinePast)),
        ("Timeline, upcoming",  nameof(OverlayStyle.TimelineFuture)),
    ];

    public static void Bind(OverlayConfig config, WindowHost windows)
    {
        _config = config;
        _windows = windows;
        _missionName = new ImInputString(64, config.MissionName ?? string.Empty);
    }

    public static void ToggleWindow() => _windowOpen = !_windowOpen;

    public static void OpenWindow() => _windowOpen = true;

    public static void DrawWindow()
    {
        if (!IsCapturingKey)
        {
            _capturing = KeySlot.None;
        }

        if (_config is null || !_windowOpen)
        {
            return;
        }

        try
        {
            DrawPinnedWindow(_config);
        }
        catch (Exception ex)
        {
            // The window relies on the game's own widgets, which an update can change. Losing it
            // must not take the overlay down as well.
            _windowOpen = false;
            Console.WriteLine($"[KSATelemetryOverlay] closed the settings window after an error: {ex}");
        }
    }

    private static void DrawPinnedWindow(OverlayConfig config)
    {
        // Pinned to the game window, as the game's own windows are, so it never opens as a separate one
        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.FirstUseEver, new float2(0.5f, 0.5f));

        if (!ConsoleStyle.BeginWindow("KSATelemetryOverlaySettings", "TELEMETRY OVERLAY", "KSA-TLM",
            ref _windowOpen, _size * ImGuiHelper.InterfaceScale,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            return;
        }

        try
        {
            ConsoleStyle.PushWidgetStyle();

            try
            {
                DrawBody(config);
            }
            finally
            {
                ConsoleStyle.EndBody();
                ConsoleStyle.PopWidgetStyle();
            }

            DrawFooter();
        }
        finally
        {
            ConsoleStyle.EndWindow();
        }
    }

    private static void DrawBody(OverlayConfig config)
    {
        string[] pages = TelemetryOverlayApi.HasObsModule ? _pagesWithObs : _pages;
        _page = Math.Clamp(_page, 0, pages.Length - 1);

        ConsoleLayout layout = ConsoleStyle.CurrentLayout;
        float padding = ConsoleStyle.ContentPaddingPx;
        float2 origin = layout.BodyPos + new float2(padding, padding);
        float height = MathF.Max(0f, layout.BodySize.Y - padding * 2f);
        float railWidth = ConsoleWidgets.NavRailWidth(pages) + ConsoleStyle.WindowBorderThicknessPx;

        ConsoleStyle.BeginBody("Rail", origin, new float2(railWidth, height), ImGuiWindowFlags.NoScrollbar);
        ConsoleWidgets.NavRail("Pages", pages, ref _page, ReadOnlySpan<bool>.Empty, height, out _);
        ConsoleStyle.EndBody();

        // A body per page gives each its own scroll position, and lets pages reuse each other's labels
        ConsoleStyle.BeginBody(
            pages[_page],
            new float2(origin.X + railWidth + padding, origin.Y),
            new float2(ConsoleStyle.BodyContentWidth(railWidth) - padding, height));

        bool changed = _page switch
        {
            0 => DrawGeneral(config),
            1 => DrawElements(config),
            2 => DrawGauges(config),
            3 => DrawEvents(config),
            4 => DrawStyle(config),
            5 => RecorderSettings.Draw(config),
            _ => TelemetryOverlayApi.DrawObsSettings(config),
        };

        if (changed)
        {
            ConfigStore.MarkDirty();
        }
    }

    private static void DrawFooter()
    {
        FlightRecorder recorder = FlightRecorder.Instance;

        ConsoleStyle.BeginFooter();
        ConsoleStyle.FooterStatus(RecorderSettings.FooterText(recorder), pending: recorder.State != RecordingState.Idle);
        ConsoleStyle.FooterRightAlign(ConsoleWidgets.ButtonWidth("CLOSE"));

        if (ConsoleWidgets.Button("CLOSE"))
        {
            _windowOpen = false;
        }

        ConsoleStyle.EndFooter();
    }

    private static bool DrawGeneral(OverlayConfig config)
    {
        bool changed = false;

        ConsoleWidgets.RegionHeader("Overlay");
        changed |= SettingsRows.Toggle("Show overlay", ref config.Enabled);
        changed |= SettingsRows.Toggle("Hide the game HUD", ref config.ReplaceFlightUi);
        changed |= SettingsRows.Toggle("Stay visible with F2", ref config.ShowWhenGameUiHidden,
            "Keeps the overlay on screen when F2 hides the game's interface.");

        if (!HiddenUiPatch.Installed)
        {
            SettingsRows.Warning("F2 will hide the overlay too: " + (HiddenUiPatch.Failure ?? "the hook did not install"));
        }

        changed |= SettingsRows.Toggle("Hide while on rails", ref config.HideOnRails,
            "Hides the overlay while the game moves the vehicle on rails, as in fast time warp.");
        changed |= SettingsRows.Toggle("Show without a vehicle", ref config.ShowStatusWhenIdle);

        ConsoleWidgets.RegionHeader("Mission");

        if (_missionName is { } buffer && SettingsRows.Text("Name", buffer, "Leave empty to use the vehicle name."))
        {
            string typed = buffer.ToString();
            config.MissionName = string.IsNullOrWhiteSpace(typed) ? null : typed;
            changed = true;
        }

        changed |= DrawCountdown(config);
        changed |= SettingsRows.Slider("Freeze at load", ref config.FreezeAtToleranceFraction,
            OverlayConfig.MinFreezeTolerance, OverlayConfig.MaxFreezeTolerance, 0.01f, "{0:0%}",
            "Freezes the telemetry once g-load or dynamic pressure reaches this much of what the vehicle can take, "
            + "so the last values are from before it came apart. 100% waits for the breakup itself.");

        ConsoleWidgets.RegionHeader("Keys");
        changed |= DrawKeyBinding("Toggle overlay", ref config.ToggleKey, KeySlot.Toggle);
        changed |= DrawKeyBinding("Open settings", ref config.SettingsKey, KeySlot.Settings);
        changed |= DrawKeyBinding("Start countdown", ref config.CountdownKey, KeySlot.Countdown);

        return changed;
    }

    private static bool DrawCountdown(OverlayConfig config)
    {
        bool changed = SettingsRows.Drag("Countdown", ref config.CountdownSeconds,
            OverlayConfig.MinCountdown, OverlayConfig.MaxCountdown, 1f, "T-{0:0} s");

        bool counting = TelemetrySampler.IsCountingDown;

        ConsoleStyle.PushDisabled(!TelemetrySampler.CanCountDown);

        if (SettingsRows.Button("Count down now", counting ? "CANCEL" : "START",
            "Needs a vehicle that has not lifted off yet."))
        {
            if (counting)
            {
                TelemetrySampler.CancelCountdown();
            }
            else
            {
                TelemetrySampler.StartCountdown(config.CountdownSeconds);
            }
        }

        ConsoleStyle.PopDisabled();
        return changed;
    }

    private static bool DrawElements(OverlayConfig config)
    {
        bool changed = false;

        ConsoleWidgets.RegionHeader("Overlay elements");
        changed |= SettingsRows.Toggle("Gauges", ref config.ShowTelemetryBar);
        changed |= SettingsRows.Toggle("Engine diagram", ref config.ShowEngineDiagram);
        changed |= SettingsRows.Slider("Diagram rotation", ref config.EngineDiagramRotation,
            OverlayConfig.MinEngineRotation, OverlayConfig.MaxEngineRotation, 1f, "{0:0}\u00b0");
        changed |= SettingsRows.Toggle("Propellant arc", ref config.ShowPropellants);
        changed |= SettingsRows.Toggle("Mission clock", ref config.ShowMissionClock);
        changed |= SettingsRows.Toggle("Timeline", ref config.ShowTimeline);
        changed |= SettingsRows.Toggle("Event callouts", ref config.ShowNotifications);
        changed |= SettingsRows.Toggle("Backdrop", ref config.ShowBackdrop);

        ConsoleWidgets.RegionHeader("Separate windows");
        DrawWindowToggles();

        return changed;
    }

    private static void DrawWindowToggles()
    {
        if (_windows is null || !_windows.IsBuilt)
        {
            SettingsRows.Note("Available once the game UI is up.");
            return;
        }

        IReadOnlyList<TelemetryWindow> windows = _windows.Windows;

        // The names can match the elements above
        ImGui.PushID("Windows"u8);

        for (int i = 0; i < windows.Count; i++)
        {
            bool open = windows[i].IsShown;

            if (SettingsRows.Toggle(windows[i].DisplayTitle, ref open))
            {
                windows[i].SetShown(open);
                ConfigStore.MarkDirty();
            }
        }

        ConsoleStyle.PushDisabled(!_windows.AnyOpen());

        if (SettingsRows.Button("All windows", "CLOSE ALL"))
        {
            _windows.HideAll();
            ConfigStore.MarkDirty();
        }

        ConsoleStyle.PopDisabled();
        ImGui.PopID();
    }

    private static bool DrawGauges(OverlayConfig config)
    {
        bool changed = false;

        ConsoleWidgets.RegionHeader("Left side");
        changed |= DrawSlots("Left", ref config.LeftSlots, config);
        ConsoleWidgets.RegionHeader("Right side");
        changed |= DrawSlots("Right", ref config.RightSlots, config);

        ConsoleWidgets.RegionHeader("Measurement");
        changed |= SettingsRows.Choice("Speed reference", ref config.SpeedReference, _speedReferences, SpeedReferenceLabel,
            "Auto switches to orbital speed above the atmosphere.");
        changed |= SettingsRows.Toggle("Altitude above terrain", ref config.TerrainRelativeAltitude);

        ConsoleWidgets.RegionHeader("Full scale");
        changed |= SettingsRows.Drag("Speed", ref config.SpeedArcFullScale,
            OverlayConfig.MinSpeedArc, OverlayConfig.MaxSpeedArc, 1f, "{0:0} m/s");
        changed |= SettingsRows.Drag("Altitude", ref config.AltitudeArcFullScaleKm,
            OverlayConfig.MinAltitudeArc, OverlayConfig.MaxAltitudeArc, 1f, "{0:0} km");
        changed |= SettingsRows.Slider("G-force", ref config.GForceArcFullScale,
            OverlayConfig.MinGForceArc, OverlayConfig.MaxGForceArc, 0.1f, "{0:0.0} g");

        return changed;
    }

    private static bool DrawSlots(string side, ref ReadoutKind[] slots, OverlayConfig config)
    {
        bool changed = false;
        int count = slots.Length;

        ImGui.PushID(side);

        if (SettingsRows.SliderInt("Number of gauges", ref count, 1, OverlayConfig.MaxSlotsPerSide))
        {
            ReadoutKind[] resized = new ReadoutKind[count];

            for (int i = 0; i < count; i++)
            {
                resized[i] = i < slots.Length ? slots[i] : ReadoutKind.Speed;
            }

            slots = resized;
            changed = true;
        }

        for (int i = 0; i < slots.Length; i++)
        {
            changed |= SettingsRows.Choice($"Gauge {i + 1}", ref slots[i], _readoutKinds,
                kind => ReadoutPanel.LabelFor(kind).ToString());
        }

        ImGui.PopID();

        if (changed)
        {
            config.MarkStructuralChange();
        }

        return changed;
    }

    private static string SpeedReferenceLabel(SpeedReference reference) => reference switch
    {
        SpeedReference.Orbital => "Orbital",
        SpeedReference.Auto    => "Auto",
        _                      => "Surface",
    };

    private static bool DrawEvents(OverlayConfig config)
    {
        ConsoleWidgets.RegionHeader("Timeline");
        bool changed = SettingsRows.Drag("Time shown", ref config.TimelineWindowSeconds,
            OverlayConfig.MinTimelineWindow, OverlayConfig.MaxTimelineWindow, 1f, "{0:0} s");

        ConsoleWidgets.RegionHeader("Announce with a callout");

        foreach (MissionEventKind kind in Enum.GetValues<MissionEventKind>())
        {
            MissionEvent sample = new(kind, 0.0);

            if (kind == MissionEventKind.PlannedBurn || !sample.DeservesCallout)
            {
                continue;
            }

            bool announced = !config.MutedNotifications.Contains(kind);

            if (!SettingsRows.Toggle(sample.Label.ToString(), ref announced, sample.Explainer.ToString()))
            {
                continue;
            }

            if (announced)
            {
                config.MutedNotifications.Remove(kind);
            }
            else if (!config.MutedNotifications.Contains(kind))
            {
                config.MutedNotifications.Add(kind);
            }

            changed = true;
        }

        return changed;
    }

    private static bool DrawStyle(OverlayConfig config)
    {
        bool changed = false;

        ConsoleWidgets.RegionHeader("Appearance");
        changed |= SettingsRows.Slider("Scale", ref config.Scale,
            OverlayConfig.MinScale, OverlayConfig.MaxScale, 0.01f, "{0:0.00}x");
        changed |= SettingsRows.Slider("Opacity", ref config.Opacity,
            OverlayConfig.MinOpacity, OverlayConfig.MaxOpacity, 0.01f, "{0:0%}");
        changed |= SettingsRows.Slider("Smoothing", ref config.SmoothingSeconds,
            OverlayConfig.MinSmoothing, OverlayConfig.MaxSmoothing, 0.01f, "{0:0.00} s");
        changed |= SettingsRows.Toggle("Intro animation", ref config.PlayIntro,
            "Sweeps the bar in when the overlay appears.");
        changed |= SettingsRows.Toggle("Outro animation", ref config.PlayOutro,
            "Plays the reveal backwards when hidden, instead of cutting away.");

        ConsoleWidgets.RegionHeader("Colours");
        changed |= DrawColorEditors();

        ConsoleWidgets.RegionHeader("Advanced");
        bool tuning = TuningUi.IsOpen;

        if (SettingsRows.Toggle("Tuning window", ref tuning, "Fine control over layout and animation."))
        {
            TuningUi.SetOpen(tuning);
        }

        return changed;
    }

    private static bool DrawColorEditors()
    {
        bool changed = false;

        for (int i = 0; i < _editableColors.Length; i++)
        {
            (string label, string field) = _editableColors[i];

            uint packed = OverlayPalette.Get(field);
            OverlayStyle.Unpack(packed, out float r, out float g, out float b, out _);

            float3 rgb = new(r, g, b);

            if (SettingsRows.Color(label, ref rgb))
            {
                OverlayPalette.Set(field, OverlayStyle.WithRgb(packed, rgb.X, rgb.Y, rgb.Z));
                changed = true;
            }
        }

        if (SettingsRows.Button("All colours", "RESET"))
        {
            OverlayPalette.ResetAll();
            changed = true;
        }

        return changed;
    }

    internal static bool DrawKeyBinding(string label, ref ImGuiKey key, KeySlot slot, string tooltip = "")
    {
        bool waiting = _capturing == slot;

        if (SettingsRows.Button(label, waiting ? "PRESS A KEY" : key.ToString(), waiting ? "Esc cancels." : tooltip))
        {
            // Listen from the next frame on: the click may have been a key press itself
            _capturing = slot;
            _captureFrame = ImGui.GetFrameCount();
            return false;
        }

        if (!waiting)
        {
            return false;
        }

        _captureFrame = ImGui.GetFrameCount();

        if (ImGui.GetIO().WantTextInput)
        {
            return false;
        }

        ImGuiKey pressed = PollPressedKey();

        if (pressed == ImGuiKey.None)
        {
            return false;
        }

        _capturing = KeySlot.None;

        if (pressed == ImGuiKey.Escape)
        {
            return false;
        }

        key = pressed;
        return true;
    }

    private static ImGuiKey PollPressedKey()
    {
        for (ImGuiKey key = ImGuiKey.NamedKey_BEGIN; key <= ImGuiKey.Oem102; key++)
        {
            if (Array.IndexOf(_modifierKeys, key) >= 0)
            {
                continue;
            }

            if (ImGui.IsKeyPressed(key, repeat: false))
            {
                return key;
            }
        }

        return ImGuiKey.None;
    }
}
