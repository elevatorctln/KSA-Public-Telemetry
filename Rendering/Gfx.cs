using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace KSATelemetryOverlay.Rendering;

public static class Gfx
{
    public static void Panel(ImDrawListPtr drawList, float2 min, float2 max, float opacity, float rounding = 4f)
    {
        drawList.AddRectFilled(in min, in max, OverlayStyle.WithOpacity(OverlayStyle.PanelBackground, opacity), rounding);
    }

    private static void VerticalGradient(
        ImDrawListPtr drawList, float2 min, float2 max, uint topColor, uint bottomColor, float opacity)
    {
        uint top = OverlayStyle.WithOpacity(topColor, opacity);
        uint bottom = OverlayStyle.WithOpacity(bottomColor, opacity);

        drawList.AddRectFilledMultiColor(in min, in max, top, top, bottom, bottom);
    }

    private const int FadeStops = 20;
    public static void BottomFade(
        ImDrawListPtr drawList,
        float2 viewportPos,
        float2 viewportSize,
        float height,
        float opacity)
    {
        float bottom = viewportPos.Y + viewportSize.Y;
        float top = bottom - height;

        float left = viewportPos.X;
        float right = viewportPos.X + viewportSize.X;

        if (right <= left || height <= 0f)
        {
            return;
        }

        float topAlpha = ((OverlayStyle.ShelfTop >> 24) & 0xFFu) / 255f;
        float bottomAlpha = ((OverlayStyle.ShelfBottom >> 24) & 0xFFu) / 255f;
        uint Tone(float t)
        {
            // Starts gently so the top of the fade never shows as an edge.
            float eased = MathF.Pow(t, MathF.Max(Tuning.FadeCurve, 0.01f));
            float a = topAlpha + (bottomAlpha - topAlpha) * eased;
            return OverlayStyle.WithOpacity((OverlayStyle.ShelfBottom & 0x00FFFFFFu) | 0xFF000000u, opacity * a);
        }

        for (int i = 0; i < FadeStops; i++)
        {
            float t0 = i / (float)FadeStops;
            float t1 = (i + 1) / (float)FadeStops;

            float2 min = new(left, top + height * t0);
            float2 max = new(right, top + height * t1);

            uint c0 = Tone(t0);
            uint c1 = Tone(t1);

            drawList.AddRectFilledMultiColor(in min, in max, c0, c0, c1, c1);
        }
    }

    private const int FilletSamples = 12;

    public static void ShelfBox(
        ImDrawListPtr drawList,
        float2 viewportPos,
        float2 viewportSize,
        float height,
        float flatWidth,
        float slope,
        float cornerRadius,
        bool onLeft,
        float opacity,
        float slideOffset = 0f)
    {
        if (height <= 0f || flatWidth <= 0f || slope <= 0f)
        {
            return;
        }

        float bottom = viewportPos.Y + viewportSize.Y;
        float top = bottom - height;
        float direction = onLeft ? 1f : -1f;
        float edgeX = (onLeft ? viewportPos.X : viewportPos.X + viewportSize.X)
            - direction * slideOffset;

        float radius = MathF.Max(cornerRadius, 0.01f);
        float Drop(float past)
        {
            if (past <= 0f)
            {
                return 0f;
            }

            return past < radius
                ? slope * past * past / (2f * radius)
                : slope * (past - radius * 0.5f);
        }

        float filletDrop = Drop(radius);
        float runEnd = height <= filletDrop
            ? MathF.Sqrt(2f * radius * height / slope)
            : radius * 0.5f + height / slope;

        Span<float2> points = stackalloc float2[FilletSamples + 4];
        int n = 0;

        points[n++] = new float2(edgeX, bottom);
        points[n++] = new float2(edgeX, top);

        float filletEnd = MathF.Min(radius, runEnd);
        for (int i = 0; i <= FilletSamples; i++)
        {
            float past = filletEnd * i / FilletSamples;
            points[n++] = new float2(
                edgeX + direction * (flatWidth + past),
                MathF.Min(top + Drop(past), bottom));
        }

        if (runEnd > filletEnd)
        {
            points[n++] = new float2(edgeX + direction * (flatWidth + runEnd), bottom);
        }

        if (!onLeft)
        {
            points[..n].Reverse();
        }

        int vertexStart = drawList.VtxBuffer.Count;
        drawList.AddConvexPolyFilled(points[..n], OverlayStyle.WithOpacity(OverlayStyle.ShelfBox, opacity));
        int vertexEnd = drawList.VtxBuffer.Count;

        float floorFraction = Math.Clamp(Tuning.ShelfFloorFraction, 0f, 1f);
        Span<ImDrawVert> vertices = drawList.VtxBuffer.Span;

        for (int i = vertexStart; i < vertexEnd; i++)
        {
            ref ImDrawVert vertex = ref vertices[i];
            float t = Math.Clamp((vertex.pos.Y - top) / height, 0f, 1f);
            float fade = 1f - t * (1f - floorFraction);
            uint alpha = (uint)(((vertex.col >> 24) & 0xFFu) * fade);
            vertex.col = (vertex.col & 0x00FFFFFFu) | (alpha << 24);
        }
    }

    private const int DiscSegments = 64;

    /// A filled circle that eases from the colour's own alpha in the middle to a fraction
    /// of it at the rim, with a one pixel feather outside.
    public static void SoftDisc(
        ImDrawListPtr drawList, float2 center, float radius, uint color, float edgeFraction, float opacity)
    {
        if (radius <= 0f || opacity <= 0f)
        {
            return;
        }

        uint middle = OverlayStyle.WithOpacity(color, opacity);
        uint edge = OverlayStyle.WithOpacity(color, opacity * edgeFraction);
        uint clear = color & 0x00FFFFFFu;
        float2 uv = ImGui.GetFontTexUvWhitePixel();

        drawList.PrimReserve(DiscSegments * 9, DiscSegments * 2 + 1);
        uint first = drawList._VtxCurrentIdx;

        // One rim and one feather vertex per segment, after the shared middle one.
        for (int i = 0; i < DiscSegments; i++)
        {
            uint rim = first + 1 + (uint)i * 2;
            uint next = first + 1 + (uint)((i + 1) % DiscSegments) * 2;

            Triangle(first, rim, next);
            Triangle(rim, rim + 1, next + 1);
            Triangle(rim, next + 1, next);
        }

        drawList.PrimWriteVtx(in center, in uv, middle);

        for (int i = 0; i < DiscSegments; i++)
        {
            float angle = MathF.Tau * i / DiscSegments;
            float2 direction = new(MathF.Cos(angle), MathF.Sin(angle));
            float2 rim = center + direction * (radius - 0.5f);
            float2 feather = center + direction * (radius + 0.5f);

            drawList.PrimWriteVtx(in rim, in uv, edge);
            drawList.PrimWriteVtx(in feather, in uv, clear);
        }

        void Triangle(uint a, uint b, uint c)
        {
            drawList.PrimWriteIdx((ushort)a);
            drawList.PrimWriteIdx((ushort)b);
            drawList.PrimWriteIdx((ushort)c);
        }
    }

    // Sizes and offsets are fractions of the ring radius, so the text follows the gauge.
    private const float ValueCapFraction = 0.42f;
    private const float LabelCapFraction = 0.165f;
    private const float LabelOffsetFraction = 0.46f;

    public static void ReadoutText(
        ImDrawListPtr drawList,
        float2 center,
        float radius,
        ReadOnlySpan<char> label,
        ReadOnlySpan<char> value,
        ReadOnlySpan<char> unit,
        uint valueColor,
        float opacity,
        float textScale = 1f)
    {
        float labelSize = OverlayFonts.SizeForCap(radius * LabelCapFraction);
        float valueSize = OverlayFonts.SizeForCap(radius * ValueCapFraction);

        float valueWidth = MeasureTabular(OverlayFonts.Numeric, valueSize, value).X;
        float maxValueWidth = radius * Tuning.ValueWidthFraction;

        if (valueWidth > maxValueWidth && valueWidth > 0f)
        {
            valueSize *= MathF.Max(maxValueWidth / valueWidth, Tuning.MinValueShrink);
        }

        float labelWidth = MeasureWithFont(OverlayFonts.Label, labelSize, label).X;
        float maxLabelWidth = radius * Tuning.LabelWidthFraction;

        if (labelWidth > maxLabelWidth && labelWidth > 0f)
        {
            labelSize *= MathF.Max(maxLabelWidth / labelWidth, Tuning.MinLabelShrink);
        }

        labelSize *= textScale;
        valueSize *= textScale;

        float offset = radius * LabelOffsetFraction * textScale;

        TextCenteredFont(
            drawList, OverlayFonts.Label, labelSize,
            center.X, OverlayFonts.TopForCapCentre(center.Y - offset, labelSize),
            OverlayStyle.TextMuted, label, opacity);

        valueWidth = MeasureTabular(OverlayFonts.Numeric, valueSize, value).X;
        TextTabular(
            drawList, OverlayFonts.Numeric, valueSize,
            new float2(center.X - valueWidth * 0.5f, OverlayFonts.TopForCapCentre(center.Y, valueSize)),
            valueColor, value, opacity);

        if (!unit.IsEmpty)
        {
            TextCenteredFont(
                drawList, OverlayFonts.Label, labelSize,
                center.X, OverlayFonts.TopForCapCentre(center.Y + offset, labelSize),
                OverlayStyle.TextMuted, unit, opacity);
        }
    }

    private static void Text(ImDrawListPtr drawList, float2 pos, uint color, ReadOnlySpan<char> text, float opacity)
    {
        if (OverlayStyle.TextShadow >> 24 != 0u)
        {
            float2 shadowPos = pos + new float2(1f, 1f);
            drawList.AddText(in shadowPos, OverlayStyle.WithOpacity(OverlayStyle.TextShadow, opacity), text);
        }

        drawList.AddText(in pos, OverlayStyle.WithOpacity(color, opacity), text);
    }

    public static void PushFont(ImFontPtr? font, float sizePixels)
        => ImGui.PushFont(font ?? default, sizePixels);

    public static void PopFont() => ImGui.PopFont();

    public static float2 MeasureWithFont(ImFontPtr? font, float sizePixels, ReadOnlySpan<char> text)
    {
        PushFont(font, sizePixels);
        float2 size = ImGui.CalcTextSize(text);
        PopFont();
        return size;
    }

    public static void TextCenteredFont(
        ImDrawListPtr drawList,
        ImFontPtr? font,
        float sizePixels,
        float centerX,
        float y,
        uint color,
        ReadOnlySpan<char> text,
        float opacity)
    {
        PushFont(font, sizePixels);
        float width = ImGui.CalcTextSize(text).X;
        Text(drawList, new float2(centerX - width * 0.5f, y), color, text, opacity);
        PopFont();
    }

    public static void TextFont(
        ImDrawListPtr drawList,
        ImFontPtr? font,
        float sizePixels,
        float2 pos,
        uint color,
        ReadOnlySpan<char> text,
        float opacity)
    {
        PushFont(font, sizePixels);
        Text(drawList, pos, color, text, opacity);
        PopFont();
    }

    /// Text centred on a point and turned clockwise by an angle in radians. The lettering is
    /// centred on its capitals, and moves smoothly instead of in whole pixels.
    public static void TextRotated(
        ImDrawListPtr drawList,
        ImFontPtr? font,
        float sizePixels,
        float2 center,
        float angle,
        uint color,
        ReadOnlySpan<char> text,
        float opacity)
    {
        PushFont(font, sizePixels);

        // Laid out level on whole pixels first, then its vertices are turned into place.
        float width = ImGui.CalcTextSize(text).X;
        float capCentre = -OverlayFonts.TopForCapCentre(0f, sizePixels);
        float2 pos = new(MathF.Round(center.X - width * 0.5f), MathF.Round(center.Y - capCentre));

        int start = drawList.VtxBuffer.Count;
        Text(drawList, pos, color, text, opacity);
        int end = drawList.VtxBuffer.Count;

        PopFont();

        float2 pivot = new(pos.X + width * 0.5f, pos.Y + capCentre);
        float sin = MathF.Sin(angle);
        float cos = MathF.Cos(angle);
        Span<ImDrawVert> vertices = drawList.VtxBuffer.Span;

        for (int i = start; i < end; i++)
        {
            ref ImDrawVert vertex = ref vertices[i];
            float x = vertex.pos.X - pivot.X;
            float y = vertex.pos.Y - pivot.Y;
            vertex.pos = new float2(center.X + x * cos - y * sin, center.Y + x * sin + y * cos);
        }
    }

    private static float DigitCellWidth()
    {
        float widest = 0f;
        Span<char> digit = stackalloc char[1];

        for (char c = '0'; c <= '9'; c++)
        {
            digit[0] = c;
            widest = MathF.Max(widest, ImGui.CalcTextSize(digit).X);
        }

        return widest;
    }

    public static float2 MeasureTabular(ImFontPtr? font, float sizePixels, ReadOnlySpan<char> text)
    {
        PushFont(font, sizePixels);

        float cell = DigitCellWidth();
        float width = 0f;

        for (int i = 0; i < text.Length; i++)
        {
            width += char.IsAsciiDigit(text[i]) ? cell : ImGui.CalcTextSize(text.Slice(i, 1)).X;
        }

        float height = ImGui.CalcTextSize(text).Y;
        PopFont();

        return new float2(width, height);
    }

    public static void TextTabular(
        ImDrawListPtr drawList,
        ImFontPtr? font,
        float sizePixels,
        float2 pos,
        uint color,
        ReadOnlySpan<char> text,
        float opacity)
    {
        PushFont(font, sizePixels);

        float cell = DigitCellWidth();
        float x = pos.X;

        for (int i = 0; i < text.Length; i++)
        {
            ReadOnlySpan<char> glyph = text.Slice(i, 1);
            float advance = ImGui.CalcTextSize(glyph).X;

            if (char.IsAsciiDigit(text[i]))
            {
                Text(drawList, new float2(x + (cell - advance) * 0.5f, pos.Y), color, glyph, opacity);
                x += cell;
            }
            else
            {
                Text(drawList, new float2(x, pos.Y), color, glyph, opacity);
                x += advance;
            }
        }

        PopFont();
    }

    public static void Arc(
        ImDrawListPtr drawList,
        float2 center,
        float radius,
        float startAngle,
        float endAngle,
        uint color,
        float thickness,
        float opacity,
        int segments = 0)
    {
        if (radius <= 0f || Math.Abs(endAngle - startAngle) < 1e-4f)
        {
            return;
        }

        const float quarterTurn = MathF.PI * 0.5f;
        float a0 = startAngle - quarterTurn;
        float a1 = endAngle - quarterTurn;

        if (segments <= 0)
        {
            float sweep = Math.Abs(a1 - a0);
            segments = Math.Clamp((int)(sweep / (MathF.PI / 45f)), 4, 128);
        }

        drawList.PathClear();
        drawList.PathArcTo(in center, radius, a0, a1, segments);
        drawList.PathStroke(OverlayStyle.WithOpacity(color, opacity), ImDrawFlags.None, thickness);
    }
}
