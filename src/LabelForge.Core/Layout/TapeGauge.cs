namespace LabelForge.Core.Layout;

/// <summary>
/// What LabelForge knows about one kind of tape cartridge (keyed by part name + width), kept between sessions.
/// The printer only reports a whole-number percentage left, so to talk in millimetres the roll's length is needed:
/// either typed in, or learned by comparing the tape LabelForge printed with how far the percentage fell.
/// </summary>
public sealed class RollStats
{
    /// <summary>Roll length typed in by the user (mm). Takes priority over the learned length.</summary>
    public double? EnteredLengthMm { get; set; }
    /// <summary>Tape printed while the percentage fell <see cref="PercentDropped"/> points (only completed drops).</summary>
    public double LearnedMm { get; set; }
    public int PercentDropped { get; set; }
    /// <summary>The last percentage the printer reported, and tape printed since (not yet reflected in it).</summary>
    public int? LastPercent { get; set; }
    public double MmSinceLastPercent { get; set; }
}

public enum TapeLengthSource { None, Entered, Learned }

/// <summary>An estimate of tape left. Mm values are null when the roll length isn't known.</summary>
public sealed record TapeEstimate(int? Percent, double? RollLengthMm, TapeLengthSource Source, double? RemainingMm, double? RemainingLowMm)
{
    public bool Tracked => Percent is not null;
}

public enum TapeVerdict { Ok, Unknown, Low, MayRunOut, NotEnough, Empty, Invalid }

/// <summary>Whether a job fits on what's left, and how many of its labels would.</summary>
public sealed record TapeCheck(TapeVerdict Verdict, double NeededMm, string Message, int LabelsThatFit = -1)
{
    /// <summary>Printing must not start (out of tape, not enough, or tape the printer rejects).</summary>
    public bool Blocks => Verdict is TapeVerdict.NotEnough or TapeVerdict.Empty or TapeVerdict.Invalid;
    /// <summary>Allowed, but the user should confirm.</summary>
    public bool Warns => Verdict is TapeVerdict.MayRunOut or TapeVerdict.Low;
}

public static class TapeGauge
{
    /// <summary>The learned length is trusted only once the percentage has fallen this many points (1-point steps are coarse).</summary>
    public const int MinDropToLearn = 3;
    /// <summary>Below this, warn even when the roll length is unknown.</summary>
    public const int LowPercent = 5;

    public static double? LearnedLengthMm(RollStats s) =>
        s.PercentDropped >= MinDropToLearn && s.LearnedMm > 0 ? s.LearnedMm * 100.0 / s.PercentDropped : null;

    /// <summary>Records tape LabelForge just printed (lead-in included).</summary>
    public static void AddPrinted(RollStats s, double mm)
    {
        if (mm > 0) s.MmSinceLastPercent += mm;
    }

    /// <summary>Feeds in a percentage the printer reported. A rise means a fresh roll: counting starts again.</summary>
    public static void Observe(RollStats s, int? percent)
    {
        if (percent is not { } p) return;
        if (s.LastPercent is not { } last || p > last)
        {
            s.LastPercent = p;
            s.MmSinceLastPercent = 0;
            return;
        }
        if (p == last) return;
        // Learn only from tape we know about; with nothing printed since, the drop came from elsewhere (another app).
        if (s.MmSinceLastPercent > 0)
        {
            s.LearnedMm += s.MmSinceLastPercent;
            s.PercentDropped += last - p;
        }
        s.LastPercent = p;
        s.MmSinceLastPercent = 0;
    }

    public static TapeEstimate Estimate(int? percent, RollStats s)
    {
        double? roll = s.EnteredLengthMm is > 0 ? s.EnteredLengthMm : LearnedLengthMm(s);
        var source = s.EnteredLengthMm is > 0 ? TapeLengthSource.Entered : roll is not null ? TapeLengthSource.Learned : TapeLengthSource.None;
        if (percent is not { } p || roll is not { } r) return new TapeEstimate(percent, roll, source, null, null);
        // The percentage is a whole number, so up to ~1 point may already be used; tape printed since the last
        // reading hasn't shown up in it yet.
        var best = Math.Max(0, p / 100.0 * r - s.MmSinceLastPercent);
        var low = Math.Max(0, Math.Min(best, (p - 1) / 100.0 * r));
        if (p > 0 && s.MmSinceLastPercent > 0) low = Math.Max(0, Math.Min(low, best - 0.01 * r));
        return new TapeEstimate(p, r, source, Math.Round(best, 1), Math.Round(low, 1));
    }

    /// <param name="neededMm">Tape the whole job uses, lead-in included.</param>
    /// <param name="tapeForFirst">Tape needed for the first n labels (lead-in included), for "print what fits".</param>
    public static TapeCheck Check(TapeEstimate e, bool? supplyValid, double neededMm, int labelCount, Func<int, double>? tapeForFirst = null)
    {
        if (supplyValid == false)
            return new TapeCheck(TapeVerdict.Invalid, neededMm, "The printer doesn't recognise the loaded tape (missing, damaged or unknown). Reload the cartridge.");
        if (e.Percent is null)
            return new TapeCheck(TapeVerdict.Unknown, neededMm, "This cartridge doesn't report how much tape is left.");
        if (e.Percent == 0)
            return new TapeCheck(TapeVerdict.Empty, neededMm, "The tape is used up. Load a new cartridge.", 0);
        if (e.RemainingMm is not { } best || e.RemainingLowMm is not { } low)
        {
            return e.Percent <= LowPercent
                ? new TapeCheck(TapeVerdict.Low, neededMm, $"Only {e.Percent}% of the tape is left, and LabelForge doesn't know the roll's length yet, so it can't tell whether this job fits.")
                : new TapeCheck(TapeVerdict.Ok, neededMm, $"{e.Percent}% of the tape left.");
        }
        if (neededMm > best)
        {
            var fit = tapeForFirst is null ? -1 : LabelsThatFit(tapeForFirst, labelCount, low);
            return new TapeCheck(TapeVerdict.NotEnough, neededMm,
                $"This job needs about {neededMm / 10:0.0} cm of tape, but only about {best / 10:0.0} cm is left.", fit);
        }
        if (neededMm > low)
            return new TapeCheck(TapeVerdict.MayRunOut, neededMm,
                $"This job needs about {neededMm / 10:0.0} cm and about {best / 10:0.0} cm is left: it may run out near the end.",
                tapeForFirst is null ? -1 : LabelsThatFit(tapeForFirst, labelCount, low));
        return new TapeCheck(TapeVerdict.Ok, neededMm, $"About {best / 10:0} cm left; this job uses {neededMm / 10:0.0} cm.");
    }

    /// <summary>The most labels, from the start, whose tape fits in <paramref name="availableMm"/> (0 if none).</summary>
    public static int LabelsThatFit(Func<int, double> tapeForFirst, int total, double availableMm)
    {
        int lo = 0, hi = total;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (tapeForFirst(mid) <= availableMm) lo = mid; else hi = mid - 1;
        }
        return lo;
    }
}
