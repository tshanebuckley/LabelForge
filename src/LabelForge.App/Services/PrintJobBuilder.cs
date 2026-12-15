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

    public static List<PrinterJob> Build(PrintPlan plan, StripRenderer renderer, int dpi, int rotationDegrees, string? imageStyle = null)
    {
        // 90/270: turned a quarter turn, so the image's width runs across the tape (Brady's documented sizing).
        // 0: sent as read (width along the tape), for printers/SDK versions that lay images out that way.
        var rotation = rotationDegrees is 0 or 270 ? rotationDegrees : 90;
        var jobs = new List<PrinterJob>();
        foreach (var group in plan.JobGroups())
        {
            var pngs = new List<byte[]>();
            int w = 0, h = 0;
            foreach (var strip in group)
            {
                using var bmp = renderer.Render(strip, dpi);
                using var turned = StripRenderer.Rotate(bmp, rotation);
                using var finished = StripRenderer.Finish(turned, imageStyle);
                w = finished.Width; h = finished.Height;
                pngs.Add(StripRenderer.ToPng(finished));
            }
            // bitmapWidth is the printed width of the image itself: across the tape when turned, along it when not.
            jobs.Add(new PrinterJob(pngs, group,
                rotation == 0 ? group[0].LengthMm / MmPerInch : plan.TapeWidthMm / MmPerInch,
                group[0].LengthMm / MmPerInch,
                CutAfterEachStrip: group.Count > 1,
                w, h));
        }
        return jobs;
    }
}
