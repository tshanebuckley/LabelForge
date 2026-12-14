namespace LabelForge.Core.Layout;

/// <summary>Measures text. The app supplies a SkiaSharp implementation; tests use a fixed-width one.</summary>
public interface ITextMeasurer
{
    /// <summary>Advance width in mm of <paramref name="text"/> at em size <paramref name="fontSizeMm"/>.</summary>
    /// <param name="font">One of <see cref="Schema.LabelFontNames"/>.</param>
    double MeasureWidthMm(string text, double fontSizeMm, bool bold, string font);
}

/// <summary>Something to draw. Coordinates in mm; x runs along the tape, y across it (0 = top edge).</summary>
public abstract record DrawOp;

/// <summary>Text drawn with its baseline at <see cref="BaselineY"/>, em size <see cref="FontSizeMm"/>.</summary>
/// <remarks><see cref="FullWidthMm"/> &gt; <see cref="WidthMm"/> means the text didn't fit and its end is cut off at the label edge.</remarks>
public sealed record TextOp(string Text, double X, double BaselineY, double FontSizeMm, bool Bold, string Font, double WidthMm, double FullWidthMm = 0) : DrawOp
{
    public bool IsClipped => FullWidthMm > WidthMm + 0.08; // under one printer dot doesn't count
}

/// <summary>A square QR code with its top-left corner at (X, Y).</summary>
public sealed record QrOp(string Text, double X, double Y, double SizeMm) : DrawOp;

/// <summary>A straight line; <see cref="DashMm"/> &gt; 0 draws it dashed.</summary>
public sealed record LineOp(double X1, double Y1, double X2, double Y2, double WidthMm, double DashMm = 0) : DrawOp;

/// <summary>One laid-out label, with ops relative to its own top-left corner.</summary>
public sealed class LabelLayout
{
    public int Index { get; init; }
    public double LengthMm { get; set; }
    public double WidthMm { get; init; }
    public List<DrawOp> Ops { get; } = new();
    public List<string> Warnings { get; } = new();

    // Kept so alignment can be redone when lengths are made uniform.
    internal double ContentStartX { get; set; }
    internal double Margin { get; set; }
    internal List<(int OpIndex, string Align)> TextAligns { get; } = new();
}
