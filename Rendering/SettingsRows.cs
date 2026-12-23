using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace KSATelemetryOverlay.Rendering;

/// Label-and-control rows in the look of the game's own settings screen, built on its widgets.
/// Long explanations go in the tooltip, shown when the row is hovered, to keep pages short.
internal static class SettingsRows
{
    private static bool Disabled => ImGui.GetStyle().Alpha < 1f;

    public static bool Toggle(string label, ref bool value, string tooltip = "")
    {
        ConsoleWidgets.BeginRow(label);
        bool changed = ConsoleWidgets.Checkbox(label, ref value, pending: false);
        End(tooltip);
        return changed;
    }

    /// <paramref name="format"/> is a .NET format string that carries the unit, such as "{0:0} s".
    public static bool Slider(
        string label, ref float value, float min, float max, float step, string format, string tooltip = "")
    {
        ConsoleWidgets.BeginRow(label);

        float edited = value;
        bool changed = ConsoleWidgets.SliderFloat(
            label, ref edited, min, max, Format(format, value), Format(format, max), pending: false);

        changed = changed && Apply(ref value, edited, min, max, step);
        End(tooltip);
        return changed;
    }

    /// For ranges too wide to hit an exact value on a slider: drag it, or double-click to type.
    public static bool Drag(
        string label, ref float value, float min, float max, float step, string format, string tooltip = "")
    {
        ConsoleWidgets.BeginRow(label);

        float edited = value;
        bool changed = ConsoleWidgets.DragFloat(label, ref edited, min, max, Format(format, value), pending: false);

        changed = changed && Apply(ref value, edited, min, max, step);
        End(tooltip.Length > 0 ? tooltip + "\nDrag, or double-click to type." : "Drag, or double-click to type.");
        return changed;
    }

    public static bool SliderInt(string label, ref int value, int min, int max, string suffix = "", string tooltip = "")
    {
        ConsoleWidgets.BeginRow(label);
        bool changed = ConsoleWidgets.SliderInt(label, ref value, min, max, value + suffix, max + suffix, pending: false);
        End(tooltip);
        return changed;
    }

    public static bool Choice<T>(string label, ref T value, T[] options, Func<T, string> name, string tooltip = "")
        where T : struct, Enum
    {
        bool changed = false;

        ConsoleWidgets.BeginRow(label);

        if (ConsoleWidgets.BeginComboControl(label, name(value), pending: false))
        {
            foreach (T option in options)
            {
                if (ImGui.Selectable(name(option), EqualityComparer<T>.Default.Equals(option, value)))
                {
                    value = option;
                    changed = true;
                }
            }

            ConsoleWidgets.EndComboControl();
        }

        End(tooltip);
        return changed;
    }

    /// A few options side by side. Returns the one clicked, or -1.
    public static int Segments(string label, string[] segments, int active, string tooltip = "")
    {
        ConsoleWidgets.BeginRow(label);
        int clicked = ConsoleWidgets.Segmented(label, segments, active);
        End(tooltip);
        return clicked;
    }

    public static bool Color(string label, ref float3 rgb)
    {
        ConsoleWidgets.BeginRow(label);
        bool changed = ConsoleWidgets.ColorEdit3(label, ref rgb, pending: false);
        End("");
        return changed;
    }

    public static bool Text(string label, ImInputString buffer, string tooltip = "")
    {
        ConsoleWidgets.BeginRow(label);
        ImGui.SetNextItemWidth(ConsoleWidgets.RowControlWidth);
        bool changed = ImGui.InputText("##" + label, buffer);
        End(tooltip);
        return changed;
    }

    public static bool Button(string label, string text, string tooltip = "")
    {
        ConsoleWidgets.BeginRow(label);
        bool clicked = ConsoleWidgets.Button(text, label, new float2(ConsoleWidgets.RowControlWidth, ConsoleStyle.FrameHeightPx));
        clicked &= !Disabled;
        End(tooltip);
        return clicked;
    }

    public static void Value(string label, string text, string tooltip = "")
    {
        ConsoleWidgets.BeginRow(label);
        ConsoleWidgets.ValueText(text);
        End(tooltip);
    }

    public static void Note(string text) => Wrapped(text, ConsoleStyle.TextMuted);

    public static void Warning(string text) => Wrapped(text, ConsoleStyle.Pending);

    public static void Error(string text) => Wrapped(text, ConsoleStyle.Danger);

    private static void Wrapped(string text, float4 color)
    {
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ConsoleStyle.ContentAvailWidth());
        ImGui.TextColored(color, text);
        ImGui.PopTextWrapPos();
    }

    private static void End(string tooltip)
    {
        if (tooltip.Length > 0 && ConsoleWidgets.RowHovered)
        {
            ConsoleWidgets.WrappedTooltip(tooltip);
        }

        // Sliders and segments end their row a little higher than the other controls do
        float spacing = ImGui.GetStyle().ItemSpacing.Y;
        float bottom = ConsoleWidgets.RowMin.Y + ConsoleStyle.FrameHeightPx + spacing;
        ConsoleWidgets.EndRow();
        float missing = bottom - ImGui.GetCursorScreenPos().Y;

        if (missing > 0f)
        {
            ImGui.Dummy(new float2(0f, MathF.Max(0f, missing - spacing)));
        }
    }

    private static string Format(string format, float value) => string.Format(CultureInfo.InvariantCulture, format, value);

    /// Rounds to the step, so a control can't land on values its text doesn't show.
    private static bool Apply(ref float value, float edited, float min, float max, float step)
    {
        float rounded = Math.Clamp(MathF.Round(edited / step) * step, min, max);

        if (rounded == value)
        {
            return false;
        }

        value = rounded;
        return true;
    }
}
