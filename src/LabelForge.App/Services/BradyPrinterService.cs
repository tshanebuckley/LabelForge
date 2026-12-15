#if ANDROID
using Microsoft.Maui.Dispatching;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using BradySdk;
using BradySdk.Enums;
using LabelForge.Core.Layout;

namespace LabelForge.App.Services;

/// <summary>
/// The only class that talks to the Brady SDK (BradyCorp.Maui.SDK 3.4.2, IBradySdk).
/// Signatures checked against the package's own assemblies and XML docs. Units, per those docs:
/// PrintAsync bitmapWidth/labelLength are INCHES; SupplyWidth and offsets are MILLIMETRES.
/// bitmapWidth is the across-the-tape size (upper bound: SupplyWidth), so the bitmap's pixel width
/// must run across the tape: strips are rendered readable (length horizontal) and turned 90° or 270°.
///
/// Tape-saving strategy:
///   • A whole batch is drawn as one continuous bitmap ("strip") with cut guides, so the printer adds
///     its lead-in/trailer once per job instead of once per label.
///   • Strips that must be cut apart (template cutBetween) go in the same job with CutOption.EndOfLabel.
///     PrintAsync takes one length per call, so strips of different lengths need separate calls.
///   • printTrailer=false (Brady documents it for the M211; harmless on other models).
/// </summary>
public sealed class BradyPrinterService : IPrinterService
{
    private readonly IBradySdk _sdk;
    private readonly AppSettings _settings;
    private readonly StripRenderer _renderer;
    private bool _hooked;
    private IDispatcherTimer? _poll;
    private List<PrinterInfo> _discovered = new();

    public BradyPrinterService(IBradySdk sdk, AppSettings settings, StripRenderer renderer)
    {
        _sdk = sdk;
        _settings = settings;
        _renderer = renderer;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsDiscovering { get; private set; }
    public bool IsConnected { get; private set; }
    public string StatusText { get; private set; } = "Not connected";
    public string? PrinterName { get; private set; }
    public string? SupplyName { get; private set; }
    public double? TapeWidthMm { get; private set; }
    public bool? IsDieCut { get; private set; }
    public int? BatteryPercent { get; private set; }
    public bool? IsCharging { get; private set; }
    public int? TapePercent { get; private set; }
    public bool? IsSupplyValid { get; private set; }
    public string? SupplyDimensions { get; private set; }
    public int Dpi { get; private set; } = 300;
    public IReadOnlyList<PrinterInfo> Discovered => _discovered;

    // ---- connection log (Printer tab → Connection log), so problems can be reported exactly ----
    private readonly List<string> _log = new();
    public IReadOnlyList<string> Log => _log;
    public bool IsConnecting { get; private set; }
    private bool _printing; // a job is being sent: previews must not load other images into the SDK
    private string? _lastSupplyFacts; // logged when they change
    public string? SupplyColors { get; private set; }
    public string? Model { get; private set; }
    /// <summary>
    /// The width the printer prints across the tape. From the printer's own report (tape width minus its offset to
    /// the printable area on each side) when it gives one, never more than the model's limit (M211: 16 mm, Brady's
    /// SDK cap); otherwise the model's limit. Null = the whole tape.
    /// </summary>
    public double? PrintableWidthMm
    {
        get
        {
            var modelMax = PrinterModels.MaxPrintWidthMm(Model);
            if (TapeWidthMm is not { } tape) return modelMax; // tape not reported: at least keep within the model's limit
            double? band = ReportedPrintableMm is { } r ? Math.Min(r, modelMax ?? r) : modelMax;
            return band is { } b && b < tape - 0.01 ? b : null;
        }
    }

    /// <summary>Where <see cref="PrintableWidthMm"/> comes from, for display.</summary>
    public string? PrintableWidthSource =>
        PrintableWidthMm is null ? null
        : ReportedPrintableMm is { } r && (PrinterModels.MaxPrintWidthMm(Model) is not { } m || r <= m) ? "reported by the printer"
        : $"{Model} limit";

    /// <summary>Tape width minus the printer's reported edge offset on both sides, if that's plausible.</summary>
    private double? ReportedPrintableMm { get; set; }
    public string? Alert { get; private set; }
    public string? LastPrinterName { get { try { return _sdk.LastConnectedPrinterName; } catch { return null; } } }

    private void Note(string text)
    {
        _log.Add($"{DateTime.Now:HH:mm:ss} {text}");
        if (_log.Count > 300) _log.RemoveRange(0, _log.Count - 300);
        Changed(nameof(Log));
    }

    private static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException) parts.Add($"{e.GetType().Name}: {e.Message}");
        return string.Join(" ← ", parts);
    }

    // Printers come from the "discovered" event (as in Brady's own sample) and from the SDK's list, keyed by name + type.
    private readonly Dictionary<string, DiscoveredPrinterInformation> _seen = new();
    private static string Key(DiscoveredPrinterInformation p) => $"{p.Name}|{p.ConnectionType}";
    private static string Friendly(object type) => type.ToString()?.ToLowerInvariant() switch
    {
        { } t when t.Contains("ble") || t.Contains("blue") => "Bluetooth",
        { } t when t.Contains("wifi") || t.Contains("wi-fi") => "Wi-Fi",
        { } t => t,
        _ => "?",
    };
    private CancellationTokenSource? _scanTimeout;

    public async Task StartDiscoveryAsync()
    {
        Note($"Search started. Android {Android.OS.Build.VERSION.Release} (API {(int)Android.OS.Build.VERSION.SdkInt}), {Android.OS.Build.Manufacturer} {Android.OS.Build.Model}.");
        if (!await EnsurePermissionsAsync()) { Note("Stopped: " + StatusText); return; }
        HookEvents();
        try
        {
            _seen.Clear();
            _discovered = new();
            Changed(nameof(Discovered));
            _sdk.StartDiscovery(); // Bluetooth LE + Wi-Fi
            IsDiscovering = true;
            Note("Scanning (Bluetooth and Wi-Fi).");
            SetStatus("Searching… switch the printer on and keep it within a few metres.");
            _poll ??= Application.Current!.Dispatcher.CreateTimer();
            _poll.Interval = TimeSpan.FromSeconds(1);
            _poll.Tick -= OnPoll;
            _poll.Tick += OnPoll;
            _poll.Start();

            // Stop on our own after a minute so the radio isn't left scanning, and say what to check.
            _scanTimeout?.Cancel();
            _scanTimeout = new CancellationTokenSource();
            var token = _scanTimeout.Token;
            _ = Task.Delay(TimeSpan.FromSeconds(60), token).ContinueWith(t =>
            {
                if (t.IsCanceled) return;
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (!IsDiscovering || IsConnecting) return; // never stop scanning in the middle of a connection
                    StopDiscovery();
                    if (_discovered.Count == 0)
                    {
                        Note("No printer found in 60 s.");
                        SetStatus("No printer found. Check the list below and search again.");
                    }
                    else SetStatus("Search stopped. Tap Connect next to your printer, or search again.");
                });
            }, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            Note("StartDiscovery failed: " + Describe(ex));
            SetStatus("Couldn't start searching: " + ex.Message);
        }
        Changed(nameof(IsDiscovering));
    }

    public void StopDiscovery()
    {
        _scanTimeout?.Cancel();
        try { _sdk.StopPrinterDiscovery(); } catch { /* already stopped */ }
        _poll?.Stop();
        if (IsDiscovering) Note("Scanning stopped.");
        IsDiscovering = false;
        Changed(nameof(IsDiscovering));
    }

    private void OnPoll(object? sender, EventArgs e) => RefreshDiscovered();

    private void OnFound(DiscoveredPrinterInformation? p)
    {
        if (p is null) return;
        if (!_seen.ContainsKey(Key(p))) Note($"Found {p.Name} ({Friendly(p.ConnectionType)}, model {Safe(() => p.Model.ToString())}).");
        _seen[Key(p)] = p;
        RefreshDiscovered();
    }

    private void OnRemoved(DiscoveredPrinterInformation? p)
    {
        if (p is null) return;
        if (_seen.Remove(Key(p))) Note($"Lost {p.Name} ({Friendly(p.ConnectionType)}).");
        RefreshDiscovered();
    }

    private void RefreshDiscovered()
    {
        try
        {
            foreach (var p in _sdk.Printers)
                if (p is not null && !_seen.ContainsKey(Key(p))) { _seen[Key(p)] = p; Note($"Listed {p.Name} ({Friendly(p.ConnectionType)})."); }
        }
        catch (Exception ex) { Note("Reading the printer list failed: " + Describe(ex)); }
        var list = _seen.Values
            .OrderBy(p => Friendly(p.ConnectionType) == "Bluetooth" ? 0 : 1).ThenBy(p => p.Name)
            .Select(p => new PrinterInfo(p.Name ?? "(unnamed)", Friendly(p.ConnectionType), p, Safe(() => p.Model.ToString())))
            .ToList();
        if (list.Select(p => p.Name + p.Connection).SequenceEqual(_discovered.Select(p => p.Name + p.Connection))) return;
        _discovered = list;
        Changed(nameof(Discovered));
    }

    public async Task<bool> ConnectAsync(PrinterInfo printer)
    {
        if (printer.Native is not DiscoveredPrinterInformation native) return false;
        IsConnecting = true;
        Changed(nameof(IsConnecting));
        SetStatus($"Connecting to {printer.Name}… (can take up to 30 s)");
        Note($"Connecting to {printer.Name} ({printer.Connection}).");
        try
        {
            // Brady's sample connects while discovery is still running; stopping first can drop the BLE handle.
            var ok = await _sdk.ConnectToPrinterAsync(native);
            Note(ok ? $"Connected: {Safe(() => _sdk.PrinterName)} via {Safe(() => _sdk.ConnectionType.ToString())}." : "Connect returned false (the printer refused or didn't answer).");
            if (ok) { StopDiscovery(); AfterConnect(true, printer.Name); return true; }
            AfterConnect(false, printer.Name, WhyRefused(printer.OnePhoneAtATime));
            return false;
        }
        catch (Exception ex)
        {
            Note("Connect failed: " + Describe(ex));
            AfterConnect(false, printer.Name, ex.Message);
            return false;
        }
        finally
        {
            IsConnecting = false;
            Changed(nameof(IsConnecting));
        }
    }

    private static string Safe(Func<string?> f) { try { return f() ?? "?"; } catch { return "?"; } }

    /// <summary>
    /// After a refused connection: logs what the printer reported and explains it. On the M211/M610 the usual cause
    /// is ownership (another phone or app connected first), released only by holding the power button for 5 s.
    /// </summary>
    private string WhyRefused(bool onePhoneModel)
    {
        bool? owns = null;
        try { owns = _sdk.HasOwnership; } catch { }
        var title = Safe(() => _sdk.PrinterStatusMessageTitle);
        var message = Safe(() => _sdk.PrinterStatusMessage);
        var remedy = Safe(() => _sdk.PrinterStatusRemedyExplanationMessage);
        Note($"Ownership: {(owns is null ? "unknown" : owns == true ? "this phone" : "another phone or app")}. Printer says: {title} / {message} / {remedy}.");
        if (owns == false || onePhoneModel)
            return (owns == false ? "another phone or app owns this printer (it connects to one at a time). " : "this printer connects to one phone or app at a time, and another one may own it. ")
                   + PrinterModels.ReleaseOwnership;
        return remedy != "?" ? remedy : "the printer didn't accept the connection. Switch away from Brady's app on any phone and try again.";
    }

    public async Task<bool> ReconnectLastAsync()
    {
        Note($"Reconnecting to the last printer ({LastPrinterName ?? "none saved"}).");
        if (!await EnsurePermissionsAsync()) { Note("Stopped: " + StatusText); return false; }
        HookEvents();
        IsConnecting = true;
        Changed(nameof(IsConnecting));
        SetStatus($"Reconnecting to {LastPrinterName ?? "the last printer"}…");
        try
        {
            var ok = await _sdk.ConnectToPrinterAsync(null!); // null = last printer (documented)
            Note(ok ? $"Reconnected: {Safe(() => _sdk.PrinterName)}." : "Reconnect returned false.");
            AfterConnect(ok, LastPrinterName, ok ? null : WhyRefused(PrinterModels.HasOwnership(LastPrinterName ?? "")) ?? "the printer didn't answer. Is it on and nearby? Otherwise use Find printer.");
            return ok;
        }
        catch (Exception ex)
        {
            Note("Reconnect failed: " + Describe(ex));
            AfterConnect(false, LastPrinterName, ex.Message);
            return false;
        }
        finally
        {
            IsConnecting = false;
            Changed(nameof(IsConnecting));
        }
    }

    private void AfterConnect(bool ok, string? name, string? error = null)
    {
        IsConnected = ok;
        if (ok)
        {
            RefreshStatus();
            Note($"Printer: model {Model ?? "?"}, {Dpi} dpi, tape {TapeWidthMm?.ToString("0.##") ?? "?"} mm" +
                 (PrintableWidthMm is { } band ? $", prints the middle {band:0.##} mm" : "") + $", supply {SupplyName ?? "?"}.");
        }
        else SetStatus($"Couldn't connect{(name is null ? "" : " to " + name)}{(error is null ? "." : ": " + error)}");
        Changed(nameof(IsConnected));
    }

    public async Task DisconnectAsync()
    {
        Note("Disconnecting.");
        try { await _sdk.DisconnectAsync(); } catch (Exception ex) { Note("Disconnect: " + Describe(ex)); }
        IsConnected = false;
        TapeWidthMm = null; IsDieCut = null; SupplyName = null; BatteryPercent = null; Alert = null; IsCharging = null; TapePercent = null; IsSupplyValid = null; SupplyDimensions = null; Model = null;
        SetStatus("Disconnected");
        ChangedAll();
    }

    public void RefreshStatus()
    {
        try
        {
            PrinterName = _sdk.PrinterName;
            Model = _sdk.PrinterModel?.ToString();
            SupplyName = _sdk.SupplyName;
            var rawWidth = _sdk.SupplyWidth;
            TapeWidthMm = SupplyWidthToMm(rawWidth);
            double? left = null, vertical = null, height = null;
            try { left = _sdk.SupplyLeftOffset; vertical = _sdk.SupplyVerticalOffset; height = _sdk.SupplyHeight; } catch { /* older firmware */ }
            ReportedPrintableMm = TapeWidthMm is { } tw && left is { } l && l > 0 && l < tw / 3 ? Math.Round(tw - 2 * l, 2) : null;
            var supplyFacts = FormattableString.Invariant(
                $"Supply: width {rawWidth?.ToString("0.###") ?? "?"} (→ {TapeWidthMm?.ToString("0.##") ?? "?"} mm), height {height?.ToString("0.###") ?? "?"}, left offset {left?.ToString("0.###") ?? "?"}, vertical offset {vertical?.ToString("0.###") ?? "?"}, pre-sized {_sdk.IsSupplyPreSized?.ToString() ?? "?"}, dimensions \"{_sdk.SupplyDimensions ?? "?"}\" → printing {PrintableWidthMm?.ToString("0.##") ?? "the whole"} mm across ({PrintableWidthSource ?? "whole tape"}).");
            // Brady's raster step inks every pixel that differs from the tape colour it reports (exact ARGB match), so
            // an odd tape colour (e.g. not fully opaque) prints the whole label black. Logged for diagnosis.
            string Argb(System.Drawing.Color? c) => c is { } v ? $"#{v.A:X2}{v.R:X2}{v.G:X2}{v.B:X2}" : "none";
            string tapeColor = "?", inkColor = "?", ribbon = "?", thermal = "?";
            try { tapeColor = Argb(_sdk.SupplyColor); inkColor = Argb(_sdk.RibbonColor); ribbon = _sdk.RibbonName ?? "none"; thermal = _sdk.IsSupplyDirectThermal?.ToString() ?? "?"; } catch { }
            SupplyColors = $"tape colour {tapeColor}, print colour {inkColor}";
            supplyFacts += $" Colours: tape {tapeColor}, ink/ribbon {inkColor} ({ribbon}), direct thermal {thermal}.";
            if (supplyFacts != _lastSupplyFacts) { _lastSupplyFacts = supplyFacts; Note(supplyFacts); }
            IsDieCut = _sdk.IsSupplyPreSized;
            BatteryPercent = _sdk.BatteryLevelPercentage;
            IsCharging = _sdk.IsAcConnected;
            TapePercent = _sdk.SupplyRemainingPercentage is { } pct ? Math.Clamp(pct, 0, 100) : null;
            IsSupplyValid = _sdk.IsSupplyValid;
            SupplyDimensions = _sdk.SupplyDimensions;
            var dpi = _settings.DpiOverride > 0 ? _settings.DpiOverride : _sdk.DotsPerInch ?? 300;
            Dpi = dpi > 0 ? dpi : 300;
            // Remembered so the preview matches this printer before the next connection.
            _settings.LastPrinterDpi = _sdk.DotsPerInch ?? 0;
            _settings.LastPrintableWidthMm = PrintableWidthMm ?? 0;

            var parts = new List<string> { $"Connected: {PrinterName ?? "printer"}" };
            if (SupplyName is not null) parts.Add(SupplyName);
            if (TapeWidthMm is not null) parts.Add($"{TapeWidthMm:0.##} mm tape");
            if (IsDieCut == true) parts.Add("die-cut labels loaded (lengths are set by the label, not this app)");
            if (TapePercent is not null) parts.Add($"tape {TapePercent}% left");
            if (BatteryPercent is not null) parts.Add($"battery {BatteryPercent}%");
            Alert = _sdk.PrinterStatus is PrinterStatus.Warning or PrinterStatus.Error && !string.IsNullOrWhiteSpace(_sdk.PrinterStatusMessage)
                ? $"{(_sdk.PrinterStatus == PrinterStatus.Error ? "Printer error" : "Printer warning")}: {_sdk.PrinterStatusMessage}"
                : null;
            if (Alert is not null) parts.Add(Alert);
            SetStatus(string.Join(" · ", parts));
        }
        catch (Exception ex)
        {
            SetStatus("Connected, but couldn't read printer details: " + ex.Message);
        }
        ChangedAll();
    }

    public async Task<PrintResult> PrintAsync(PrintPlan plan, IProgress<string>? progress = null)
    {
        if (!IsConnected) return new(false, "No printer connected.");
        if (plan.Strips.Count == 0) return new(false, "Nothing to print.");

        _printing = true;
        try
        {
            var jobs = await Task.Run(() => PrintJobBuilder.Build(plan, _renderer, Dpi, _settings.RotationDegrees, _settings.PrintImageStyle, PrintableWidthMm, _settings.PrintImageFormat));
            for (var g = 0; g < jobs.Count; g++)
            {
                var job = jobs[g];
                progress?.Report($"Sending job {g + 1} of {jobs.Count} ({job.Strips.Count} strip{(job.Strips.Count == 1 ? "" : "s")})…");

                Note(FormattableString.Invariant($"Job {g + 1}/{jobs.Count}: {job.PngImages.Count} image(s) {job.ImageWidthPx}×{job.ImageHeightPx} px ({job.PngImages[0].Length} bytes), {_settings.PrintImageStyle}, {_settings.PrintImageFormat}, {Dpi} dpi, rotation {_settings.RotationDegrees}°, ") +
                     (_settings.SendExplicitSize ? FormattableString.Invariant($"bitmapWidth {job.BitmapWidthInches:0.###} in, length {job.LabelLengthInches:0.###} in.") : "printer's own sizing."));
                // false = bitmaps; each entry becomes one label (here, one strip).
                _sdk.SetTemplatesWithBase64(job.PngImages.Select(Convert.ToBase64String).ToList(), false);

                // For the log: how much ink Brady's own preview shows compared with the image sent.
                if (g == 0) LogPreview(job.PngImages[0]);

                var cut = job.CutAfterEachStrip ? CutOption.EndOfLabel : CutOption.EndOfJob;
                var status = _settings.SendExplicitSize
                    ? await _sdk.PrintAsync(job.BitmapWidthInches, job.LabelLengthInches, 1, cut, true, false)
                    : await _sdk.PrintAsync(1, cut, true, false);

                if (status != PrintingStatus.PrintingSucceeded)
                {
                    var why = string.IsNullOrWhiteSpace(_sdk.PrinterStatusMessage) ? status.ToString() : _sdk.PrinterStatusMessage;
                    return new(false, $"Job {g + 1} of {jobs.Count} failed: {why}");
                }
            }
            RefreshStatus();
            return new(true, $"Printed {plan.Labels.Count} label{(plan.Labels.Count == 1 ? "" : "s")}.");
        }
        catch (Exception ex)
        {
            return new(false, "Print failed: " + ex.Message);
        }
        finally { _printing = false; }
    }

    /// <summary>
    /// Logs how dark Brady's preview is next to the image sent. Only logged, never used to stop a print: the
    /// preview shows the tape's own colour, so dark tape would look like a fault.
    /// </summary>
    private void LogPreview(byte[] sent)
    {
        string? preview;
        try { preview = _sdk.GetPreview(600); } catch (Exception ex) { Note("Preview: " + Describe(ex)); return; }
        if (preview is null) { Note("Preview: none from the SDK."); return; }
        double? theirs;
        try { theirs = StripRenderer.InkShare(Convert.FromBase64String(preview)); } catch { theirs = null; }
        Note(FormattableString.Invariant($"Preview: dark {theirs:P0} in Brady's preview, ink {StripRenderer.InkShare(sent):P0} in the image sent."));
    }

    public async Task<PrintResult> PrintAlignmentLabelAsync()
    {
        if (!IsConnected) return new(false, "No printer connected.");
        if (_printing) return new(false, "A print is already running.");
        _printing = true;
        try
        {
            Note("Printing Brady's alignment label.");
            var ok = await _sdk.PrintAlignmentLabelAsync();
            Note(ok ? "Alignment label: printed." : "Alignment label: the SDK reported failure. " + Safe(() => _sdk.PrinterStatusMessage));
            return new(ok, ok ? "Brady's alignment label was sent." : "Brady's alignment label failed: " + Safe(() => _sdk.PrinterStatusMessage));
        }
        catch (Exception ex) { Note("Alignment label: " + Describe(ex)); return new(false, "Alignment label failed: " + ex.Message); }
        finally { _printing = false; }
    }

    public async Task<PrintResult> PrintImagesAsync(IReadOnlyList<byte[]> images, double bitmapWidthMm, double lengthMm)
    {
        if (!IsConnected) return new(false, "No printer connected.");
        if (_printing) return new(false, "A print is already running.");
        _printing = true;
        try
        {
            Note(FormattableString.Invariant($"Test print: {images.Count} images ({string.Join(", ", images.Select(i => i.Length + " bytes"))}), {lengthMm:0.#} mm each, ") +
                 (_settings.SendExplicitSize ? FormattableString.Invariant($"bitmapWidth {bitmapWidthMm / 25.4:0.###} in, length {lengthMm / 25.4:0.###} in.") : "printer's own sizing."));
            _sdk.SetTemplatesWithBase64(images.Select(Convert.ToBase64String).ToList(), false);
            var status = _settings.SendExplicitSize
                ? await _sdk.PrintAsync(bitmapWidthMm / 25.4, lengthMm / 25.4, 1, CutOption.EndOfLabel, true, false)
                : await _sdk.PrintAsync(1, CutOption.EndOfLabel, true, false);
            RefreshStatus();
            return status == PrintingStatus.PrintingSucceeded
                ? new(true, $"Printed {images.Count} test labels.")
                : new(false, "Test print failed: " + (string.IsNullOrWhiteSpace(_sdk.PrinterStatusMessage) ? status.ToString() : _sdk.PrinterStatusMessage));
        }
        catch (Exception ex) { return new(false, "Test print failed: " + ex.Message); }
        finally { _printing = false; }
    }

    public Task<byte[]?> PrinterPreviewAsync(byte[] png)
    {
        // Loading an image for a preview replaces the print job's images: never while a job is being sent.
        if (_printing) return Task.FromResult<byte[]?>(null);
        try
        {
            _sdk.SetTemplateWithBase64(Convert.ToBase64String(png), false);
            var preview = _sdk.GetPreview(800);
            Note(preview is null ? "Printer preview: none (the SDK couldn't render the image)." : "Printer preview made.");
            return Task.FromResult(preview is null ? null : Convert.FromBase64String(preview));
        }
        catch (Exception ex)
        {
            Note("Printer preview failed: " + Describe(ex));
            return Task.FromResult<byte[]?>(null);
        }
    }

    public async Task<bool> FeedAsync() { try { return await _sdk.FeedAsync(); } catch { return false; } }
    public async Task<bool> CutAsync() { try { return await _sdk.CutAsync(); } catch { return false; } }

    // ---- helpers ----

    private void HookEvents()
    {
        if (_hooked) return;
        _hooked = true;
        // Brady raises these on background threads.
        _sdk.PrinterDiscoveredEvent += (_, p) => MainThread.BeginInvokeOnMainThread(() => OnFound(p));
        _sdk.PrinterRemovedEvent += (_, p) => MainThread.BeginInvokeOnMainThread(() => OnRemoved(p));
        _sdk.PrinterUpdateEvent += (_, _) => MainThread.BeginInvokeOnMainThread(() => { if (IsConnected) RefreshStatus(); });
    }

    /// <summary>The package docs say millimetres; Brady's web docs say inches. No real tape is under 5 mm or over 5 in, so tell them apart by size.</summary>
    private static double? SupplyWidthToMm(double? w) => w switch
    {
        null or <= 0 => null,
        < 5 => Math.Round(w.Value * 25.4, 2),
        _ => Math.Round(w.Value, 2),
    };

    /// <summary>
    /// Asks for exactly what a BLE scan + connect needs. MAUI's built-in Permissions.Bluetooth is NOT used: on
    /// Android 12+ it also demands BLUETOOTH_ADVERTISE, and because the app doesn't declare that, it threw before
    /// the scan began, so the printer could never be found.
    /// </summary>
    private sealed class BleScanConnect : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            OperatingSystem.IsAndroidVersionAtLeast(31)
                ? new[] { (Android.Manifest.Permission.BluetoothScan, true), (Android.Manifest.Permission.BluetoothConnect, true) }
                : new[] { (Android.Manifest.Permission.Bluetooth, false), (Android.Manifest.Permission.BluetoothAdmin, false) };
    }

    private async Task<bool> EnsurePermissionsAsync()
    {
        try
        {
            var bt = await Permissions.CheckStatusAsync<BleScanConnect>();
            if (bt != PermissionStatus.Granted) bt = await Permissions.RequestAsync<BleScanConnect>();
            Note($"Nearby devices / Bluetooth permission: {bt}.");
            if (bt != PermissionStatus.Granted)
            {
                SetStatus("LabelForge needs the \"Nearby devices\" permission to find the printer. Allow it in Settings → Apps → LabelForge → Permissions.");
                return false;
            }
            // Brady scans without the "never for location" flag, so Android also wants location for BLE results.
            var loc = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
            if (loc != PermissionStatus.Granted) loc = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
            Note($"Location permission: {loc}.");
            if (loc != PermissionStatus.Granted)
            {
                SetStatus("LabelForge needs location permission to scan for Bluetooth printers (Android rule; your location isn't used).");
                return false;
            }

            var ctx = Android.App.Application.Context;
            var adapter = (ctx.GetSystemService(Android.Content.Context.BluetoothService) as Android.Bluetooth.BluetoothManager)?.Adapter;
            Note($"Bluetooth adapter: {(adapter is null ? "none" : adapter.IsEnabled ? "on" : "off")}.");
            if (adapter is null) { SetStatus("This device has no Bluetooth."); return false; }
            if (!adapter.IsEnabled) { SetStatus("Bluetooth is off. Turn it on and try again."); return false; }
            var lm = ctx.GetSystemService(Android.Content.Context.LocationService) as Android.Locations.LocationManager;
            if (lm is not null && OperatingSystem.IsAndroidVersionAtLeast(28)) Note($"Location services: {(lm.IsLocationEnabled ? "on" : "off")}.");
            if (lm is not null && OperatingSystem.IsAndroidVersionAtLeast(28) && !lm.IsLocationEnabled)
            {
                SetStatus("Location is off. Many phones only report Bluetooth printers with Location on: turn it on in quick settings and try again.");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            CrashLog.Write("Bluetooth permission check", ex);
            Note("Permission check failed: " + Describe(ex));
            SetStatus("Couldn't check Bluetooth permissions: " + ex.Message);
            return false;
        }
    }

    private void SetStatus(string text)
    {
        StatusText = text;
        Changed(nameof(StatusText));
    }

    private void Changed([CallerMemberName] string? name = null) =>
        MainThread.BeginInvokeOnMainThread(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)));

    private void ChangedAll() => Changed(string.Empty);
}
#endif
