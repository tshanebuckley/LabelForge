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
/// <summary>
/// What the printer can do, for layout: the band of the tape it can print (the M211 prints only the middle 15.75 mm of
/// 19 mm tape) and its resolution (QR cells are drawn in whole dots).
/// </summary>
public sealed record PrinterLimits(double? PrintableWidthMm = null, int Dpi = 300)
{
    public static readonly PrinterLimits Default = new();
    public double DotMm => 25.4 / Math.Max(100, Dpi);
    /// <summary>Smallest QR cell phones read reliably: 3 dots.</summary>
    public double MinCellMm => 3 * DotMm;
    /// <summary>Cell the automatic QR size aims for: 4 dots (0.34 mm at 300 dpi, 0.50 mm at 203 dpi).</summary>
    public double TargetCellMm => 4 * DotMm;
}

public sealed class LabelLayout
{
    public int Index { get; init; }
    public double LengthMm { get; set; }
    public double WidthMm { get; init; }
    public List<DrawOp> Ops { get; } = new();
    public List<string> Warnings { get; } = new();
    /// <summary>Information that isn't a problem (e.g. "the QR code went on its own piece").</summary>
    public List<string> Notes { get; } = new();
    /// <summary>A line had to be drawn below the template's smallest text size.</summary>
    public bool TextTooSmall { get; set; }
    /// <summary>Length of the separate QR piece at the start (cut there), or 0 when the QR code is beside the text.</summary>
    public double QrPieceMm { get; set; }

    // Kept so alignment can be redone when lengths are made uniform.
    internal double ContentStartX { get; set; }
    internal double Margin { get; set; }
    internal List<(int OpIndex, string Align)> TextAligns { get; } = new();
}
