using LabelForge.Core.Jobs;
using LabelForge.Core.Schema;

namespace LabelForge.Core.Layout;

/// <summary>A run of labels printed back-to-back with no gaps, then cut once by the printer.</summary>
public sealed class Strip
{
    public double LengthMm { get; set; }
    public double WidthMm { get; init; }
    public List<(LabelLayout Label, double OffsetMm)> Labels { get; } = new();

    /// <summary>Everything to draw on this strip, in strip coordinates (mm), including cut guides.</summary>
    public List<DrawOp> Ops { get; } = new();
}

/// <summary>The complete printable output of a job, with a tape estimate.</summary>
public sealed class PrintPlan
{
    public required LabelSchema Schema { get; init; }
    public required double TapeWidthMm { get; init; }
    public List<LabelLayout> Labels { get; } = new();
    public List<Strip> Strips { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Notes { get; } = new();

    public double PrintedLengthMm => Strips.Sum(s => s.LengthMm);

    /// <summary>
    /// Strips grouped into printer jobs. Brady's PrintAsync takes one label length per call, so strips
    /// of equal length share a job; each job costs one lead-in/trailer.
    /// </summary>
    public List<List<Strip>> JobGroups() =>
        OneJob ? (Strips.Count == 0 ? new() : new() { Strips.ToList() })
               : Strips.GroupBy(s => Math.Round(s.LengthMm, 1)).Select(g => g.ToList()).ToList();

    /// <summary>
    /// All strips in one job, whatever their lengths (in order): possible when the printer sizes each picture from
    /// its own shape (no explicit size sent). One blank lead per run, and no padding of short strips.
    /// </summary>
    public bool OneJob { get; init; }

    /// <summary>Printed length plus the printer's per-job lead-in (measure yours and set it in Printer settings).</summary>
    public double EstimatedTapeMm(double leaderMmPerJob) => PrintedLengthMm + leaderMmPerJob * JobGroups().Count;

    /// <summary>What the same labels would use with one auto-cut job per label at a fixed length (typical default app behaviour).</summary>
    public double NaiveTapeMm(double fixedLengthMm, double leaderMmPerJob) => Labels.Count * (fixedLengthMm + leaderMmPerJob);
}

public static class PrintPlanner
{
    public const double GuideWidthMm = 0.25;
    public const double TickMm = 1.2;

    /// <param name="leaderMmPerJob">
    /// Tape the printer wastes per job. Brady's PrintAsync takes one label length per call, so strips of different
    /// lengths cost a job each; a shorter strip is padded to a longer one when that wastes less than a lead-in.
    /// </param>
    /// <param name="oneJob">Print every strip in one job (see <see cref="PrintPlan.OneJob"/>); then nothing is padded.</param>
    public static PrintPlan Build(LabelSchema schema, IReadOnlyList<LabelRecord> records, FieldValues values,
                                  double tapeWidthMm, ITextMeasurer measurer, double leaderMmPerJob = 12, PrinterLimits? limits = null,
                                  bool oneJob = false)
    {
        var plan = new PrintPlan { Schema = schema, TapeWidthMm = tapeWidthMm, OneJob = oneJob };
        plan.Labels.AddRange(new LabelLayoutEngine(measurer).LayoutAll(schema, records, values, tapeWidthMm, limits));
        foreach (var l in plan.Labels) { plan.Warnings.AddRange(l.Warnings); plan.Notes.AddRange(l.Notes); }

        var g = schema.Label;
        Strip? current = null;
        string? lastGroup = null;
        for (var i = 0; i < plan.Labels.Count; i++)
        {
            var label = plan.Labels[i];
            var group = g.CutBetween switch
            {
                "none" => "",
                "each" => i.ToString(),
                var axis => records[i].AxisValues.TryGetValue(axis, out var v) ? v : "",
            };

            var newStrip = current is null
                           || group != lastGroup
                           || current.LengthMm + label.LengthMm > g.MaxStripMm + 1e-6;
            if (newStrip)
            {
                current = new Strip { WidthMm = tapeWidthMm };
                plan.Strips.Add(current);
            }
            current!.Labels.Add((label, current.LengthMm));
            current.LengthMm = Math.Round(current.LengthMm + label.LengthMm, 2);
            lastGroup = group;
        }

        if (!oneJob) EqualizeLengths(plan.Strips, leaderMmPerJob);
        foreach (var s in plan.Strips) BuildOps(s, g.CutGuides, limits?.PrintableWidthMm);
        return plan;
    }

    /// <summary>Pads strips (blank tail) to a common length when the padding is cheaper than an extra job's lead-in.</summary>
    private static void EqualizeLengths(List<Strip> strips, double leaderMm)
    {
        if (strips.Count < 2 || leaderMm <= 0) return;
        double? target = null;
        foreach (var s in strips.OrderByDescending(s => s.LengthMm))
        {
            if (target is double t && t - s.LengthMm < leaderMm) s.LengthMm = t;
            else target = s.LengthMm;
        }
    }

    /// <summary>
    /// Copies the labels' drawing into the strip and marks where to cut with scissors: at the start of every label,
    /// the first one included (that line also shows where to trim off the blank lead the printer feeds before a run).
    /// Marks stay inside the band the printer prints (<paramref name="printableMm"/>).
    /// </summary>
    private static void BuildOps(Strip strip, string guides, double? printableMm)
    {
        for (var k = 0; k < strip.Labels.Count; k++)
        {
            var (label, off) = strip.Labels[k];
            foreach (var op in label.Ops)
            {
                strip.Ops.Add(op switch
                {
                    TextOp t => t with { X = t.X + off },
                    QrOp q => q with { X = q.X + off },
                    LineOp l => l with { X1 = l.X1 + off, X2 = l.X2 + off },
                    _ => op,
                });
            }

            if (guides == "none") continue;
            var w = strip.WidthMm;
            var dead = printableMm is double pw && pw < w ? (w - pw) / 2 : 0;
            double top = dead, bottom = w - dead;
            // At the very start of the strip the line sits just inside the picture so none of it is cut off.
            var x = k == 0 ? GuideWidthMm : off;
            switch (guides)
            {
                case "ticks":
                    strip.Ops.Add(new LineOp(x, top, x, top + TickMm, GuideWidthMm));
                    strip.Ops.Add(new LineOp(x, bottom - TickMm, x, bottom, GuideWidthMm));
                    break;
                case "dashed":
                    strip.Ops.Add(new LineOp(x, top, x, bottom, GuideWidthMm, DashMm: 0.8));
                    break;
                default: // "line": like the QR code's cut line, a dashed line across with solid ticks at the edges
                    strip.Ops.Add(new LineOp(x, top, x, bottom, 0.15, DashMm: 0.6));
                    strip.Ops.Add(new LineOp(x, top, x, top + TickMm, GuideWidthMm));
                    strip.Ops.Add(new LineOp(x, bottom - TickMm, x, bottom, GuideWidthMm));
                    break;
            }
        }
    }
}
