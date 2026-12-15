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
        // Brady sizes the bitmap's pixel width across the tape, so readable strips are turned a quarter turn.
        var rotation = rotationDegrees is 270 ? 270 : 90;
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
            jobs.Add(new PrinterJob(pngs, group,
                plan.TapeWidthMm / MmPerInch,
                group[0].LengthMm / MmPerInch,
                CutAfterEachStrip: group.Count > 1,
                w, h));
        }
        return jobs;
    }
}
