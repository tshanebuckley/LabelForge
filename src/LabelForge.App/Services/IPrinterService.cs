using System.ComponentModel;
using LabelForge.Core.Layout;

namespace LabelForge.App.Services;

public sealed record PrinterInfo(string Name, string Connection, object Native);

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

    Task StartDiscoveryAsync();
    void StopDiscovery();
    Task<bool> ConnectAsync(PrinterInfo printer);
    Task<bool> ReconnectLastAsync();
    Task DisconnectAsync();
    Task<PrintResult> PrintAsync(PrintPlan plan, IProgress<string>? progress = null);
    Task<bool> FeedAsync();
    Task<bool> CutAsync();
    void RefreshStatus();
}
