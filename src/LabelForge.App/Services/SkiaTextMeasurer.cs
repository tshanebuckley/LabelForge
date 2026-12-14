using LabelForge.Core.Layout;
using LabelForge.Core.Schema;
using SkiaSharp;

namespace LabelForge.App.Services;

/// <summary>Fonts shared by measuring and drawing, so preview, layout and print always agree.</summary>
public static class LabelFonts
{
    // Candidate families per label font, first installed one wins (Android names first, then Windows).
    private static readonly Dictionary<string, string[]> Families = new()
    {
        [LabelFontNames.Condensed] = new[] { "sans-serif-condensed", "Roboto Condensed", "Arial Narrow", "Bahnschrift SemiCondensed", "Bahnschrift" },
        [LabelFontNames.Sans] = new[] { "sans-serif", "Roboto", "Segoe UI", "Arial" },
        [LabelFontNames.Mono] = new[] { "monospace", "Roboto Mono", "Droid Sans Mono", "Consolas", "Courier New" },
        [LabelFontNames.Serif] = new[] { "serif", "Noto Serif", "Georgia", "Times New Roman" },
    };

    private static readonly Dictionary<(bool Bold, string Font), SKTypeface> Cache = new();

    public static SKTypeface Get(bool bold, string font)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue((bold, font), out var tf)) return tf;
            var style = bold ? SKFontStyle.Bold : SKFontStyle.Normal;
            var candidates = Families.TryGetValue(font, out var f) ? f : Families[LabelFontNames.Sans];
            // MatchFamily returns null when a family isn't installed (FromFamilyName would silently give the default).
            tf = candidates.Select(name => SKFontManager.Default.MatchFamily(name, style)).FirstOrDefault(t => t is not null)
                 ?? SKTypeface.FromFamilyName(null, style)
                 ?? SKTypeface.Default;
            Cache[(bold, font)] = tf;
            return tf;
        }
    }

    /// <summary>Unhinted, linear metrics: widths scale exactly with size, so measuring and drawing agree.</summary>
    public static SKFont CreateFont(bool bold, string font, float size) =>
        new(Get(bold, font), size) { Hinting = SKFontHinting.None, LinearMetrics = true, Subpixel = true };
}

public sealed class SkiaTextMeasurer : ITextMeasurer
{
    // Measure at a large size and scale down, for sub-0.01 mm precision.
    private const float Scale = 100f;

    public double MeasureWidthMm(string text, double fontSizeMm, bool bold, string font)
    {
        if (string.IsNullOrEmpty(text) || fontSizeMm <= 0) return 0;
        using var f = LabelFonts.CreateFont(bold, font, (float)fontSizeMm * Scale);
        return f.MeasureText(text) / Scale;
    }
}
