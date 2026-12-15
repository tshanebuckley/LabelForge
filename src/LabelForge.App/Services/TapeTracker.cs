using System.ComponentModel;
using System.Text.Json;
using LabelForge.Core.Layout;

namespace LabelForge.App.Services;

/// <summary>
/// Tape left, in millimetres: the printer's percentage × the roll's length. The length is remembered per cartridge
/// type (part name + width); you can type it in, or LabelForge learns it from the tape it prints. Also checks a job
/// against what's left before printing.
/// </summary>
public sealed class TapeTracker
{
    private readonly IPrinterService _printer;
    private RollStats? _stats;
    private string? _key;

    public event Action? Changed;

    public TapeTracker(IPrinterService printer)
    {
        _printer = printer;
        _printer.PropertyChanged += OnPrinterChanged;
    }

    /// <summary>"M5C-500-595-WT-BK · 12.7 mm"; null when no cartridge is known.</summary>
    public string? CartridgeKey => _printer.IsConnected && (_printer.SupplyName is not null || _printer.TapeWidthMm is not null)
        ? $"{_printer.SupplyName ?? "tape"} · {_printer.TapeWidthMm:0.##} mm"
        : null;

    public RollStats? Stats
    {
        get
        {
            var key = CartridgeKey;
            if (key is null) return null;
            if (key != _key)
            {
                _key = key;
                _stats = Load(key);
            }
            return _stats;
        }
    }

    public TapeEstimate Estimate() => Stats is { } s ? TapeGauge.Estimate(_printer.TapePercent, s) : new TapeEstimate(null, null, TapeLengthSource.None, null, null);

    /// <summary>Checks a plan; <paramref name="tapeForFirst"/> gives the tape for its first n labels.</summary>
    public TapeCheck Check(PrintPlan plan, double leaderMm, Func<int, double>? tapeForFirst = null) =>
        TapeGauge.Check(Estimate(), _printer.IsSupplyValid, plan.EstimatedTapeMm(leaderMm), plan.Labels.Count, tapeForFirst);

    private bool _printing;

    /// <summary>
    /// Call before sending a job. While printing, new percentages aren't learned from: the printer reports the drop
    /// before LabelForge has counted the job's tape, and that drop would wrongly look like another app's.
    /// </summary>
    public void BeginPrint() => _printing = true;

    /// <summary>Call when the job is done, with the tape it used (lead-in included; 0 if it failed).</summary>
    public void EndPrint(double mmUsed)
    {
        _printing = false;
        if (Stats is not { } s) return;
        TapeGauge.AddPrinted(s, mmUsed);
        TapeGauge.Observe(s, _printer.TapePercent);
        Save();
    }

    public void SetEnteredLength(double? mm)
    {
        if (Stats is not { } s) return;
        s.EnteredLengthMm = mm is > 0 ? mm : null;
        Save();
    }

    public void ForgetLearned()
    {
        if (Stats is not { } s) return;
        s.LearnedMm = 0;
        s.PercentDropped = 0;
        Save();
    }

    private void OnPrinterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_printing && Stats is { } s && _printer.TapePercent is { } p && p != s.LastPercent)
        {
            TapeGauge.Observe(s, p);
            Save();
        }
        else Changed?.Invoke();
    }

    private void Save()
    {
        if (_key is null || _stats is null) return;
        Preferences.Set("tape:" + _key, JsonSerializer.Serialize(_stats));
        Changed?.Invoke();
    }

    private static RollStats Load(string key)
    {
        try { return JsonSerializer.Deserialize<RollStats>(Preferences.Get("tape:" + key, "")) ?? new RollStats(); }
        catch { return new RollStats(); }
    }
}
