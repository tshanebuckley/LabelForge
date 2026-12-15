using LabelForge.Core.Layout;

namespace LabelForge.App.Services;

/// <summary>One call to Brady's PrintAsync: a set of equal-length strip images and their sizes.</summary>
public sealed record PrinterJob(
    IReadOnlyList<byte[]> PngImages,     // one entry per strip, already turned for the printer
    IReadOnlyList<Strip> Strips,
    double BitmapWidthInches,            // across the tape
    double LabelLengthInches,            // along the tape
    bool CutAfterEachStrip,              // CutOption.EndOfLabel, else EndOfJob
    int ImageWidthPx,
    int ImageHeightPx);

/// <summary>
/// Turns a print plan into printer jobs. Shared by the real Brady adapter and the desktop simulator,
/// so the simulator writes exactly what the printer would receive.
/// </summary>
public static class PrintJobBuilder
{
    public const double MmPerInch = 25.4;

    /// <summary>
    /// One strip as the printer gets it: rendered at the printer's resolution, cut down to the band the printer can
    /// print (e.g. the middle 16 mm of 19 mm tape on the M211, so Brady's SDK scales nothing), turned, and coded.
    /// </summary>
    public static byte[] StripPng(Strip strip, StripRenderer renderer, int dpi, int rotationDegrees, string? imageStyle, double? printableWidthMm,
                                  out int widthPx, out int heightPx, string? imageFormat = null)
    {
        using var full = renderer.Render(strip, dpi);
        using var band = CropToBand(full, strip.WidthMm, printableWidthMm);
        using var turned = StripRenderer.Rotate(band, Rotation(rotationDegrees));
        using var finished = StripRenderer.Finish(turned, imageStyle);
        widthPx = finished.Width; heightPx = finished.Height;
        return StripRenderer.Encode(finished, imageFormat);
    }

    public static int Rotation(int degrees) => degrees is 0 or 90 or 180 or 270 ? degrees : 0;

    /// <summary>The middle <paramref name="bandMm"/> of the strip (across the tape); the whole strip if there's no band.</summary>
    private static SkiaSharp.SKBitmap CropToBand(SkiaSharp.SKBitmap src, double tapeMm, double? bandMm)
    {
        if (bandMm is not double b || b <= 0 || b >= tapeMm - 0.01) return src.Copy();
        var pxPerMm = src.Height / tapeMm;
        var h = Math.Max(1, (int)Math.Round(b * pxPerMm));
        var top = Math.Max(0, (src.Height - h) / 2);
        var dst = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(src.Width, h, src.ColorType, src.AlphaType));
        using var canvas = new SkiaSharp.SKCanvas(dst);
        canvas.Clear(SkiaSharp.SKColors.White);
        canvas.DrawBitmap(src, new SkiaSharp.SKRect(0, top, src.Width, top + h), new SkiaSharp.SKRect(0, 0, src.Width, h));
        return dst;
    }

    public static List<PrinterJob> Build(PrintPlan plan, StripRenderer renderer, int dpi, int rotationDegrees, string? imageStyle = null,
                                         double? printableWidthMm = null, string? imageFormat = null)
    {
        var rotation = Rotation(rotationDegrees);
        var across = printableWidthMm is double b && b > 0 && b < plan.TapeWidthMm ? b : plan.TapeWidthMm;
        var jobs = new List<PrinterJob>();
        foreach (var group in plan.JobGroups())
        {
            var pngs = new List<byte[]>();
            int w = 0, h = 0;
            foreach (var strip in group)
                pngs.Add(StripPng(strip, renderer, dpi, rotation, imageStyle, printableWidthMm, out w, out h, imageFormat));
            // bitmapWidth (explicit size only) is the printed width of the image itself: across the tape when turned,
            // along it when not.
            jobs.Add(new PrinterJob(pngs, group,
                rotation is 0 or 180 ? group[0].LengthMm / MmPerInch : across / MmPerInch,
                group[0].LengthMm / MmPerInch,
                CutAfterEachStrip: group.Count > 1,
                w, h));
        }
        return jobs;
    }
}
