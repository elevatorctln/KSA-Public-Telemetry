using Brutal.ImGuiApi;
using KSA;

namespace KSATelemetryOverlay.Rendering;

public static class OverlayFonts
{
    private const string FontFolder = "rajdhani";
    private const string MediumFile = "Rajdhani-Medium.ttf";
    private const string SemiBoldFile = "Rajdhani-SemiBold.ttf";

    // Used if Rajdhani is missing.
    private const string FallbackFolder = "montserrat";
    private const string FallbackRegularFile = "Montserrat-Regular.ttf";
    private const string FallbackBoldFile = "Montserrat-Bold.ttf";

    /// Where a font's capitals sit inside its line box, as fractions of the ImGui size.
    private readonly record struct Metrics(float Ascent, float CapHeight);

    private static readonly Metrics _rajdhani = new(0.729f, 0.504f);
    private static readonly Metrics _montserrat = new(0.794f, 0.573f);

    private static Metrics _metrics = _montserrat;
    private static bool _attempted;

    public static ImFontPtr? Numeric { get; private set; }
    public static ImFontPtr? Label { get; private set; }
    public static ImFontPtr? Body { get; private set; }
    public static bool IsLoaded => Numeric.HasValue;

    // Text is specified by capital height in overlay units, so it stays the same visible
    // size whichever font is loaded.
    public const float ClockCap = 42f;
    public const float PrefixCap = 26.5f;
    public const float LabelCap = 13.3f;
    public const float BodyCap = 13.3f;
    public const float BannerCap = 18f;

    public static float ClockSize => SizeForCap(ClockCap);
    public static float PrefixSize => SizeForCap(PrefixCap);
    public static float LabelSize => SizeForCap(LabelCap);
    public static float BodySize => SizeForCap(BodyCap);
    public static float BannerSize => SizeForCap(BannerCap);

    // Letter spacing as a fraction of capital height.
    private const float NumericTracking = 0.035f;
    private const float LabelTracking = 0.055f;
    private const float BodyTracking = 0.03f;

    public static float SizeForCap(float capHeight) => capHeight / _metrics.CapHeight;

    public static float CapHeight(float sizePixels) => sizePixels * _metrics.CapHeight;

    /// The y to draw at so that capitals and digits are vertically centred on centreY.
    public static float TopForCapCentre(float centreY, float sizePixels)
        => centreY - sizePixels * (_metrics.Ascent - _metrics.CapHeight * 0.5f);

    public static void TryLoad(string? modDirectory)
    {
        if (_attempted)
        {
            return;
        }

        _attempted = true;

        try
        {
            string? medium = Resolve(modDirectory, FontFolder, MediumFile);
            string? semiBold = Resolve(modDirectory, FontFolder, SemiBoldFile);
            string? regular = Resolve(modDirectory, FallbackFolder, FallbackRegularFile);
            string? bold = Resolve(modDirectory, FallbackFolder, FallbackBoldFile);

            ImFontAtlasPtr atlas = ImGui.GetIO().Fonts;

            if (medium is not null || semiBold is not null)
            {
                _metrics = _rajdhani;

                Numeric = Load(atlas, semiBold ?? medium!, ClockSize, NumericTracking);
                Label = Load(atlas, semiBold ?? medium!, LabelSize, LabelTracking);
                Body = Load(atlas, medium ?? semiBold!, BodySize, BodyTracking);

                Console.WriteLine("[KSATelemetryOverlay] loaded Rajdhani overlay fonts.");
                return;
            }

            if (regular is null && bold is null)
            {
                Console.WriteLine("[KSATelemetryOverlay] overlay fonts not found; using the game font.");
                return;
            }

            Numeric = Load(atlas, bold ?? regular!, ClockSize, 0f);
            Label = Load(atlas, bold ?? regular!, LabelSize, 0f);
            Body = Load(atlas, regular ?? bold!, BodySize, 0f);

            Console.WriteLine("[KSATelemetryOverlay] Rajdhani not found; loaded Montserrat overlay fonts.");
        }
        catch (Exception ex)
        {
            Numeric = null;
            Label = null;
            Body = null;
            _metrics = _montserrat;
            Console.WriteLine(
                $"[KSATelemetryOverlay] font load failed, using the game font: {ex.Message}");
        }
    }

    private static unsafe ImFontPtr Load(ImFontAtlasPtr atlas, string path, float sizePixels, float tracking)
    {
        ImFontConfig config = default;

        config.OversampleH = 3;
        config.OversampleV = 2;
        config.PixelSnapH = false;
        config.GlyphMaxAdvanceX = float.MaxValue;
        config.GlyphExtraAdvanceX = CapHeight(sizePixels) * tracking;
        config.RasterizerMultiply = 1f;
        config.RasterizerDensity = 1f;
        config.SizePixels = sizePixels;

        return atlas.AddFontFromFileTTF(path, sizePixels, &config, default);
    }

    private static string? Resolve(string? modDirectory, string folder, string fileName)
    {
        if (!string.IsNullOrEmpty(modDirectory))
        {
            string beside = Path.Combine(modDirectory, folder, fileName);
            if (File.Exists(beside))
            {
                return beside;
            }

            string flat = Path.Combine(modDirectory, fileName);
            if (File.Exists(flat))
            {
                return flat;
            }
        }

        string local = Path.Combine(folder, fileName);
        return File.Exists(local) ? local : null;
    }
}
