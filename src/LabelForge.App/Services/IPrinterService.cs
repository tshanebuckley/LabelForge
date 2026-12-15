using System.ComponentModel;
using LabelForge.Core.Layout;

namespace LabelForge.App.Services;

public sealed record PrinterInfo(string Name, string Connection, object Native, string? Model = null)
{
    /// <summary>M211 and M610 belong to one phone at a time (see <see cref="PrinterModels.HasOwnership"/>).</summary>
    public bool OnePhoneAtATime => PrinterModels.HasOwnership(Model ?? Name);
}

/// <summary>Facts about Brady models that the SDK doesn't report directly.</summary>
public static class PrinterModels
{
    /// <summary>
    /// M211 and M610: the first phone (app) to try to connect owns the printer; nobody else can connect until the
    /// power button is held for 5 seconds (Brady SDK, HasOwnership). Disconnecting doesn't release it.
    /// </summary>
    public static bool HasOwnership(string modelOrName) =>
        modelOrName.StartsWith("M211", StringComparison.OrdinalIgnoreCase) || modelOrName.StartsWith("M610", StringComparison.OrdinalIgnoreCase);

    public const string ReleaseOwnership =
        "Hold the printer's power button for 5 seconds until its Bluetooth light pulses, then tap Connect within a few seconds.";

    /// <summary>
    /// Width the print head covers across the tape, in mm (Brady spec sheets). On 19 mm tape the M211 prints only the
    /// middle 16 mm (Brady's SDK caps the M211's print width at 0.63 in), so text and QR codes must stay inside it.
    /// Images are cropped to this band before sending, so the SDK prints them 1:1. Null = no known limit.
    /// </summary>
    public static double? MaxPrintWidthMm(string? model) => model switch
    {
        { } m when m.StartsWith("M211", StringComparison.OrdinalIgnoreCase) || m.StartsWith("M210", StringComparison.OrdinalIgnoreCase) => 16.0,
        _ => null,
    };
}

public sealed record PrintResult(bool Success, string Message);

public interface IPrinterService : INotifyPropertyChanged
{
    bool IsDiscovering { get; }
    bool IsConnected { get; }
    bool IsConnecting { get; }
    /// <summary>The printer's own warning or error while connected (e.g. out of tape), else null.</summary>
    string? Alert { get; }
    /// <summary>Name of the printer used last time, if any (for "Reconnect").</summary>
    string? LastPrinterName { get; }
    /// <summary>Step-by-step connection log, newest last (Printer tab → Connection log).</summary>
    IReadOnlyList<string> Log { get; }
    string StatusText { get; }
    string? PrinterName { get; }
    string? SupplyName { get; }

    /// <summary>Installed tape width in mm, if a printer is connected.</summary>
    double? TapeWidthMm { get; }

    /// <summary>True for die-cut (pre-sized) labels; this app is built around continuous tape.</summary>
    bool? IsDieCut { get; }
    int? BatteryPercent { get; }
    /// <summary>True while the printer is on its charger; null if unknown.</summary>
    bool? IsCharging { get; }
    /// <summary>Tape left, 0–100 %, as the printer reports it; null if not connected or the cartridge doesn't track it.</summary>
    int? TapePercent { get; }
    /// <summary>False when the printer rejects the loaded cartridge (missing, damaged, unknown); null if not connected.</summary>
    bool? IsSupplyValid { get; }
    /// <summary>The printer's own description of the cartridge size, for display.</summary>
    string? SupplyDimensions { get; }
    int Dpi { get; }

    IReadOnlyList<PrinterInfo> Discovered { get; }
    /// <summary>The connected printer's model (e.g. "M211"), if known.</summary>
    string? Model { get; }
    /// <summary>How much of the tape's width the printer can print (mm), if it can't print all of it.</summary>
    double? PrintableWidthMm { get; }
    /// <summary>Where the printable width comes from ("reported by the printer", "M211 limit"), if there is one.</summary>
    string? PrintableWidthSource { get; }
    /// <summary>The tape and print colours the printer reports (ARGB), for diagnosing solid-black prints.</summary>
    string? SupplyColors { get; }

    Task StartDiscoveryAsync();
    void StopDiscovery();
    Task<bool> ConnectAsync(PrinterInfo printer);
    Task<bool> ReconnectLastAsync();
    Task DisconnectAsync();
    Task<PrintResult> PrintAsync(PrintPlan plan, IProgress<string>? progress = null);
    /// <summary>
    /// Loads one image as the printer software would and returns the printer software's own preview of it (PNG),
    /// or null if it has none. For checking how the image is read before printing.
    /// </summary>
    Task<byte[]?> PrinterPreviewAsync(byte[] png);

    /// <summary>Prints ready-made images (one label each, cut after each), e.g. a test. Sizes in mm.</summary>
    Task<PrintResult> PrintImagesAsync(IReadOnlyList<byte[]> images, double bitmapWidthMm, double lengthMm);

    /// <summary>Brady's own built-in alignment label (drawn by Brady's software, not by LabelForge).</summary>
    Task<PrintResult> PrintAlignmentLabelAsync();
    Task<bool> FeedAsync();
    Task<bool> CutAsync();
    void RefreshStatus();
}
