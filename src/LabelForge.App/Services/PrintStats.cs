namespace LabelForge.App.Services;

/// <summary>
/// Counts labels printed from the Print screen on this phone: today (resets at midnight, local time) and in total.
/// Kept in the app's settings; nothing leaves the phone.
/// </summary>
public sealed class PrintStats
{
    private const string DayKey = "stats.day", TodayLabelsKey = "stats.todayLabels", TodayRunsKey = "stats.todayRuns",
                         TotalKey = "stats.totalLabels", LastKey = "stats.lastPrint";

    private static string Today => DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Starts a new day's counts if the date has changed since the last print.</summary>
    private static void Roll()
    {
        if (Preferences.Get(DayKey, "") == Today) return;
        Preferences.Set(DayKey, Today);
        Preferences.Set(TodayLabelsKey, 0);
        Preferences.Set(TodayRunsKey, 0);
    }

    public int LabelsToday { get { Roll(); return Preferences.Get(TodayLabelsKey, 0); } }
    public int RunsToday { get { Roll(); return Preferences.Get(TodayRunsKey, 0); } }
    public int LabelsTotal => Preferences.Get(TotalKey, 0);

    public DateTime? LastPrint =>
        DateTime.TryParse(Preferences.Get(LastKey, ""), System.Globalization.CultureInfo.InvariantCulture,
                          System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : null;

    /// <summary>Raised after a print is counted (the About tab refreshes).</summary>
    public event Action? Changed;

    public void Record(int labels)
    {
        if (labels <= 0) return;
        Roll();
        Preferences.Set(TodayLabelsKey, Preferences.Get(TodayLabelsKey, 0) + labels);
        Preferences.Set(TodayRunsKey, Preferences.Get(TodayRunsKey, 0) + 1);
        Preferences.Set(TotalKey, Preferences.Get(TotalKey, 0) + labels);
        Preferences.Set(LastKey, DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
        Changed?.Invoke();
    }
}
