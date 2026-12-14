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
///   • printTrailer=false (Brady documents it for the M211; harmless on the M511).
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
    public int Dpi { get; private set; } = 300;
    public IReadOnlyList<PrinterInfo> Discovered => _discovered;

    public async Task StartDiscoveryAsync()
    {
        if (!await EnsurePermissionsAsync()) return; // the status says what's missing
        HookEvents();
        try
        {
            _sdk.StartDiscovery(); // Bluetooth LE + Wi-Fi
            IsDiscovering = true;
            SetStatus("Searching… make sure the M511 is on and nearby.");
            _poll ??= Application.Current!.Dispatcher.CreateTimer();
            _poll.Interval = TimeSpan.FromSeconds(1);
            _poll.Tick -= OnPoll;
            _poll.Tick += OnPoll;
            _poll.Start();
        }
        catch (Exception ex)
        {
            SetStatus("Discovery failed: " + ex.Message);
        }
        Changed(nameof(IsDiscovering));
    }

    public void StopDiscovery()
    {
        try { _sdk.StopPrinterDiscovery(); } catch { /* already stopped */ }
        _poll?.Stop();
        IsDiscovering = false;
        Changed(nameof(IsDiscovering));
    }

    private void OnPoll(object? sender, EventArgs e) => RefreshDiscovered();

    private void RefreshDiscovered()
    {
        var list = new List<PrinterInfo>();
        try
        {
            foreach (var p in _sdk.Printers)
                if (p is not null)
                    list.Add(new PrinterInfo(p.Name ?? "(unnamed)", p.ConnectionType.ToString(), p));
        }
        catch (Exception ex)
        {
            SetStatus("Couldn't read printer list: " + ex.Message);
        }
        if (list.Select(p => p.Name).SequenceEqual(_discovered.Select(p => p.Name))) return;
        _discovered = list;
        Changed(nameof(Discovered));
    }

    public async Task<bool> ConnectAsync(PrinterInfo printer)
    {
        // Look the SDK's own printer object up again (typed), before discovery stops.
        var native = _sdk.Printers.FirstOrDefault(p => p is not null && p.Name == printer.Name);
        StopDiscovery();
        if (native is null) { SetStatus($"{printer.Name} is no longer visible. Search again."); return false; }
        SetStatus($"Connecting to {printer.Name}…");
        try
        {
            var ok = await _sdk.ConnectToPrinterAsync(native);
            AfterConnect(ok, printer.Name);
            return ok;
        }
        catch (Exception ex)
        {
            AfterConnect(false, printer.Name, ex.Message);
            return false;
        }
    }

    public async Task<bool> ReconnectLastAsync()
    {
        if (!await EnsurePermissionsAsync()) return false;
        HookEvents();
        SetStatus("Reconnecting to the last printer…");
        try
        {
            var ok = await _sdk.ConnectToPrinterAsync(null!); // null = last printer (documented)
            AfterConnect(ok, null);
            return ok;
        }
        catch (Exception ex)
        {
            AfterConnect(false, null, ex.Message);
            return false;
        }
    }

    private void AfterConnect(bool ok, string? name, string? error = null)
    {
        IsConnected = ok;
        if (ok) RefreshStatus();
        else SetStatus($"Couldn't connect{(name is null ? "" : " to " + name)}{(error is null ? "." : ": " + error)}");
        Changed(nameof(IsConnected));
    }

    public async Task DisconnectAsync()
    {
        try { await _sdk.DisconnectAsync(); } catch { /* ignore */ }
        IsConnected = false;
        TapeWidthMm = null; IsDieCut = null; SupplyName = null; BatteryPercent = null;
        SetStatus("Disconnected");
        ChangedAll();
    }

    public void RefreshStatus()
    {
        try
        {
            PrinterName = _sdk.PrinterName;
            SupplyName = _sdk.SupplyName;
            TapeWidthMm = SupplyWidthToMm(_sdk.SupplyWidth);
            IsDieCut = _sdk.IsSupplyPreSized;
            BatteryPercent = _sdk.BatteryLevelPercentage;
            var dpi = _settings.DpiOverride > 0 ? _settings.DpiOverride : _sdk.DotsPerInch ?? 300;
            Dpi = dpi > 0 ? dpi : 300;

            var parts = new List<string> { $"Connected: {PrinterName ?? "printer"}" };
            if (SupplyName is not null) parts.Add(SupplyName);
            if (TapeWidthMm is not null) parts.Add($"{TapeWidthMm:0.##} mm tape");
            if (IsDieCut == true) parts.Add("die-cut labels loaded (lengths are set by the label, not this app)");
            if (BatteryPercent is not null) parts.Add($"battery {BatteryPercent}%");
            if (_sdk.PrinterStatus is PrinterStatus.Warning or PrinterStatus.Error && !string.IsNullOrWhiteSpace(_sdk.PrinterStatusMessage))
                parts.Add($"{_sdk.PrinterStatus}: {_sdk.PrinterStatusMessage}");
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

        try
        {
            var jobs = await Task.Run(() => PrintJobBuilder.Build(plan, _renderer, Dpi, _settings.RotationDegrees));
            for (var g = 0; g < jobs.Count; g++)
            {
                var job = jobs[g];
                progress?.Report($"Sending job {g + 1} of {jobs.Count} ({job.Strips.Count} strip{(job.Strips.Count == 1 ? "" : "s")})…");

                // false = bitmaps; each entry becomes one label (here, one strip).
                _sdk.SetTemplatesWithBase64(job.PngImages.Select(Convert.ToBase64String).ToList(), false);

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
    }

    public async Task<bool> FeedAsync() { try { return await _sdk.FeedAsync(); } catch { return false; } }
    public async Task<bool> CutAsync() { try { return await _sdk.CutAsync(); } catch { return false; } }

    // ---- helpers ----

    private void HookEvents()
    {
        if (_hooked) return;
        _hooked = true;
        // Brady raises these on background threads.
        _sdk.PrinterDiscoveredEvent += (_, _) => MainThread.BeginInvokeOnMainThread(RefreshDiscovered);
        _sdk.PrinterRemovedEvent += (_, _) => MainThread.BeginInvokeOnMainThread(RefreshDiscovered);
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
            if (bt != PermissionStatus.Granted)
            {
                SetStatus("LabelForge needs the \"Nearby devices\" permission to find the printer. Allow it in Settings → Apps → LabelForge → Permissions.");
                return false;
            }
            // Brady scans without the "never for location" flag, so Android also wants location for BLE results.
            var loc = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
            if (loc != PermissionStatus.Granted) loc = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
            if (loc != PermissionStatus.Granted)
            {
                SetStatus("LabelForge needs location permission to scan for Bluetooth printers (Android rule; your location isn't used).");
                return false;
            }

            var ctx = Android.App.Application.Context;
            var adapter = (ctx.GetSystemService(Android.Content.Context.BluetoothService) as Android.Bluetooth.BluetoothManager)?.Adapter;
            if (adapter is null) { SetStatus("This device has no Bluetooth."); return false; }
            if (!adapter.IsEnabled) { SetStatus("Bluetooth is off. Turn it on and try again."); return false; }
            var lm = ctx.GetSystemService(Android.Content.Context.LocationService) as Android.Locations.LocationManager;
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
