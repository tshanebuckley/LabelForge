using LabelForge.Core.Layout;
using SkiaSharp;

namespace LabelForge.App.Services;

/// <summary>Fonts shared by measuring and drawing, so preview, layout and print always agree.</summary>
public static class LabelFonts
{
    private static readonly Dictionary<(bool Bold, bool Condensed), SKTypeface> Cache = new();

    public static SKTypeface Get(bool bold, bool condensed)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue((bold, condensed), out var tf)) return tf;
            var style = bold ? SKFontStyle.Bold : SKFontStyle.Normal;
            // Android ships Roboto Condensed as "sans-serif-condensed"; fall back to the default sans.
            tf = (condensed ? SKTypeface.FromFamilyName("sans-serif-condensed", style) : null)
                 ?? SKTypeface.FromFamilyName("sans-serif", style)
                 ?? SKTypeface.Default;
            Cache[(bold, condensed)] = tf;
            return tf;
        }
    }

    /// <summary>Unhinted, linear metrics: widths scale exactly with size, so measuring and drawing agree.</summary>
    public static SKFont CreateFont(bool bold, bool condensed, float size) =>
        new(Get(bold, condensed), size) { Hinting = SKFontHinting.None, LinearMetrics = true, Subpixel = true };
}

public sealed class SkiaTextMeasurer : ITextMeasurer
{
    // Measure at a large size and scale down, for sub-0.01 mm precision.
    private const float Scale = 100f;

    public double MeasureWidthMm(string text, double fontSizeMm, bool bold, bool condensed)
    {
        if (string.IsNullOrEmpty(text) || fontSizeMm <= 0) return 0;
        using var font = LabelFonts.CreateFont(bold, condensed, (float)fontSizeMm * Scale);
        return font.MeasureText(text) / Scale;
    }
}
