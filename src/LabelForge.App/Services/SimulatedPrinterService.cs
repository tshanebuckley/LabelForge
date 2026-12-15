using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using LabelForge.Core.Layout;

namespace LabelForge.App.Services;

/// <summary>
/// Desktop stand-in for a Brady printer (an M511 here) (Brady's SDK has no Windows binding). Behaves like a connected printer
/// with the tape width set on the Printer tab. "Printing" runs the same PrintJobBuilder as the real adapter
/// and saves, per job, the turned PNGs the printer would receive plus job.txt with the PrintAsync arguments.
/// </summary>
public sealed class SimulatedPrinterService : IPrinterService
{
    private const string SimName = "M511 (simulated)";
    private readonly AppSettings _settings;
    private readonly StripRenderer _renderer;
    private readonly List<PrinterInfo> _discovered = new();

    public SimulatedPrinterService(AppSettings settings, StripRenderer renderer)
    {
        _settings = settings;
        _renderer = renderer;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsDiscovering { get; private set; }
    public bool IsConnected { get; private set; }
    public bool IsConnecting => false;
    public string? Model => IsConnected ? "M511" : null;
    public double? PrintableWidthMm => null;
    public string? PrintableWidthSource => null;
    public string? SupplyColors => null;
    public string? Alert => null;
    public string? LastPrinterName => null;
    public IReadOnlyList<string> Log { get; } = new List<string> { "Simulated printer: no Bluetooth on this build." };
    public string StatusText { get; private set; } = "Simulated printer. Search, then Connect.";
    public string? PrinterName => IsConnected ? SimName : null;
    public string? SupplyName => IsConnected ? $"Simulated continuous tape {TapeWidthMm:0.##} mm" : null;
    public double? TapeWidthMm => IsConnected ? _settings.SimTapeWidthMm : null;
    public bool? IsDieCut => IsConnected ? false : null;
    public int? BatteryPercent => IsConnected ? 100 : null;
    public bool? IsCharging => IsConnected ? true : null;
    public const double SimRollMm = 7620;
    public static double SimUsedMm { get => Preferences.Get("sim.tapeUsedMm", 0.0); set => Preferences.Set("sim.tapeUsedMm", value); }
    public int? TapePercent => IsConnected ? (int)Math.Floor(Math.Max(0, 100 * (1 - SimUsedMm / SimRollMm))) : null;
    public bool? IsSupplyValid => IsConnected ? true : null;
    public string? SupplyDimensions => IsConnected ? $"{TapeWidthMm:0.##} mm × {SimRollMm / 1000:0.##} m (simulated)" : null;
    /// <summary>Simulator only: put in a full roll.</summary>
    public void LoadNewRoll() { SimUsedMm = 0; RefreshStatus(); }
    public int Dpi => _settings.DpiOverride > 0 ? _settings.DpiOverride : 300;
    public IReadOnlyList<PrinterInfo> Discovered => _discovered;

    /// <summary>Where simulated prints go: Documents\LabelForge\sim-prints on Windows.</summary>
    public static string OutputRoot
    {
        get
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var root = string.IsNullOrEmpty(docs) ? FileSystem.AppDataDirectory : Path.Combine(docs, "LabelForge");
            return Path.Combine(root, "sim-prints");
        }
    }

    public async Task StartDiscoveryAsync()
    {
        IsDiscovering = true;
        Status("Searching (simulated)…");
        await Task.Delay(600);
        if (_discovered.Count == 0) _discovered.Add(new PrinterInfo(SimName, "Simulated", SimName));
        Changed(nameof(Discovered));
    }

    public void StopDiscovery()
    {
        IsDiscovering = false;
        Changed(nameof(IsDiscovering));
    }

    public async Task<bool> ConnectAsync(PrinterInfo printer)
    {
        StopDiscovery();
        await Task.Delay(300);
        IsConnected = true;
        RefreshStatus();
        return true;
    }

    public Task<bool> ReconnectLastAsync() => ConnectAsync(new PrinterInfo(SimName, "Simulated", SimName));

    public Task DisconnectAsync()
    {
        IsConnected = false;
        Status("Disconnected (simulated)");
        Changed(string.Empty);
        return Task.CompletedTask;
    }

    public void RefreshStatus()
    {
        if (IsConnected)
            Status($"Connected: {SimName} · {TapeWidthMm:0.##} mm tape · prints are saved to {OutputRoot}");
        Changed(string.Empty);
    }

    public async Task<PrintResult> PrintAsync(PrintPlan plan, IProgress<string>? progress = null)
    {
        if (!IsConnected) return new(false, "No printer connected.");
        if (plan.Strips.Count == 0) return new(false, "Nothing to print.");
        try
        {
            progress?.Report("Rendering (simulated print)…");
            var jobs = await Task.Run(() => PrintJobBuilder.Build(plan, _renderer, Dpi, _settings.RotationDegrees, _settings.PrintImageStyle, PrintableWidthMm, _settings.PrintImageFormat));
            var dir = Path.Combine(OutputRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(dir);

            var log = new StringBuilder();
            log.AppendLine($"Template: {plan.Schema.Name} ({plan.Schema.Id})");
            log.AppendLine($"Labels: {plan.Labels.Count}   Strips: {plan.Strips.Count}   Printed length: {plan.PrintedLengthMm:0.0} mm");
            log.AppendLine($"Tape: {plan.TapeWidthMm:0.##} mm   DPI: {Dpi}   Rotation: {_settings.RotationDegrees}°   Explicit size: {_settings.SendExplicitSize}   Image: {_settings.PrintImageStyle}");
            log.AppendLine($"Estimated tape incl. lead-in ({_settings.LeaderMm:0.#} mm/job): {plan.EstimatedTapeMm(_settings.LeaderMm):0.0} mm");
            log.AppendLine();

            for (var j = 0; j < jobs.Count; j++)
            {
                var job = jobs[j];
                var cut = job.CutAfterEachStrip ? "EndOfLabel" : "EndOfJob";
                log.AppendLine(_settings.SendExplicitSize
                    ? FormattableString.Invariant($"Job {j + 1}: SetTemplatesWithBase64({job.PngImages.Count} images, false); PrintAsync(bitmapWidth: {job.BitmapWidthInches:0.####} in, labelLength: {job.LabelLengthInches:0.####} in, copies: 1, CutOption.{cut}, collated: true, printTrailer: false)")
                    : $"Job {j + 1}: SetTemplatesWithBase64({job.PngImages.Count} images, false); PrintAsync(copies: 1, CutOption.{cut}, collated: true, printTrailer: false)");
                for (var i = 0; i < job.PngImages.Count; i++)
                {
                    var file = $"job{j + 1}-strip{i + 1}.png";
                    await File.WriteAllBytesAsync(Path.Combine(dir, file), job.PngImages[i]);
                    var st = job.Strips[i];
                    log.AppendLine(FormattableString.Invariant($"    {file}: {job.ImageWidthPx}x{job.ImageHeightPx} px, {st.LengthMm:0.0} mm, labels {st.Labels.First().Label.Index}-{st.Labels.Last().Label.Index}"));
                }
            }
            await File.WriteAllTextAsync(Path.Combine(dir, "job.txt"), log.ToString());
            SimUsedMm += plan.EstimatedTapeMm(_settings.LeaderMm);
            RefreshStatus();
            return new(true, $"Simulated print: {plan.Labels.Count} label{(plan.Labels.Count == 1 ? "" : "s")} saved to {dir}");
        }
        catch (Exception ex)
        {
            return new(false, "Simulated print failed: " + ex.Message);
        }
    }

    public Task<byte[]?> PrinterPreviewAsync(byte[] png) => Task.FromResult<byte[]?>(null);

    public Task<PrintResult> PrintAlignmentLabelAsync() => Task.FromResult(new PrintResult(true, "Simulated alignment label."));

    public async Task<PrintResult> PrintImagesAsync(IReadOnlyList<byte[]> images, double bitmapWidthMm, double lengthMm)
    {
        var dir = Path.Combine(OutputRoot, "test-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        for (var i = 0; i < images.Count; i++) await File.WriteAllBytesAsync(Path.Combine(dir, $"image{i + 1}.bin"), images[i]);
        return new(true, $"Simulated: {images.Count} test images saved to {dir}");
    }

    public Task<bool> FeedAsync() { Status("Feed (simulated)"); return Task.FromResult(true); }
    public Task<bool> CutAsync() { Status("Cut (simulated)"); return Task.FromResult(true); }

    private void Status(string text)
    {
        StatusText = text;
        Changed(nameof(StatusText));
    }

    private void Changed([CallerMemberName] string? name = null) =>
        MainThread.BeginInvokeOnMainThread(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)));
}
