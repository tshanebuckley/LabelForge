namespace LabelForge.App.Services;

/// <summary>Device settings kept in Android preferences.</summary>
public sealed class AppSettings
{
    /// <summary>
    /// Clockwise turn applied to each strip image before sending: 90 or 270 (Brady's documented sizing puts the
    /// bitmap's width across the tape), or 0 (sent as read). A print that comes out small, squashed or sideways means
    /// the wrong one; Printer tab → Compare shows Brady's preview for each. Upside down: switch 90 ↔ 270.
    /// </summary>
    public int RotationDegrees
    {
        // v1.0.9: new key with 0° default. Brady's SDK lays a bitmap's width along the tape and its height across it
        // (page length = width / height × printable width), so the readable picture goes unturned. Earlier versions
        // turned it 90°, which the SDK squeezed into a tiny block; the old setting is deliberately not carried over.
        get => Preferences.Get("RotationDegrees.v2", 0);
        set => Preferences.Set("RotationDegrees.v2", value);
    }

    /// <summary>
    /// Blank tape at the start of each print run: the distance from the printhead to the cutter (the M211 cuts the
    /// previous run's last label there, so the next run starts that far back). It can't be printed on; LabelForge
    /// keeps it to once per run by sending a whole batch as one job. Used for tape estimates (and to decide whether
    /// padding short strips to join them into one job saves tape). 1.0.12: measured ≈ 9 mm on the M211.
    /// </summary>
    public double LeaderMm
    {
        get => Preferences.Get("LeaderMm.v2", 9.0);
        set => Preferences.Set("LeaderMm.v2", value);
    }

    /// <summary>Label length the stock app would use per label, for the savings comparison.</summary>
    public double DefaultAppLabelMm
    {
        get => Preferences.Get(nameof(DefaultAppLabelMm), 25.4);
        set => Preferences.Set(nameof(DefaultAppLabelMm), value);
    }

    /// <summary>The last connected printer's resolution and printable band (0 = unknown / whole tape), so the
    /// preview matches that printer even before connecting.</summary>
    public int LastPrinterDpi
    {
        get => Preferences.Get(nameof(LastPrinterDpi), 0);
        set => Preferences.Set(nameof(LastPrinterDpi), value);
    }
    public double LastPrintableWidthMm
    {
        get => Preferences.Get(nameof(LastPrintableWidthMm), 0.0);
        set => Preferences.Set(nameof(LastPrintableWidthMm), value);
    }

    /// <summary>Layout limits for the current (or last) printer.</summary>
    public LabelForge.Core.Layout.PrinterLimits Limits(IPrinterService printer)
    {
        var dpi = DpiOverride > 0 ? DpiOverride
                : printer.IsConnected && printer.Dpi > 0 ? printer.Dpi
                : LastPrinterDpi > 0 ? LastPrinterDpi : 300;
        double? band = printer.IsConnected ? printer.PrintableWidthMm : LastPrintableWidthMm > 0 ? LastPrintableWidthMm : null;
        return new LabelForge.Core.Layout.PrinterLimits(band, dpi);
    }

    /// <summary>0 = use the printer's reported resolution (M211: 203 dpi, M511: 300 dpi).</summary>
    /// <summary>How images are coded for the printer (<see cref="StripRenderer.ImageStyles"/>).</summary>
    public string PrintImageStyle
    {
        get => Preferences.Get(nameof(PrintImageStyle), StripRenderer.ImageStyles.Standard);
        set => Preferences.Set(nameof(PrintImageStyle), value);
    }

    /// <summary>File format of the images handed to Brady's SDK (<see cref="StripRenderer.ImageFormats"/>).</summary>
    public string PrintImageFormat
    {
        // Default: PNG with an explicit, fully opaque alpha channel. A PNG without alpha (format 1, used up to 1.0.9)
        // printed as one solid block on the M211: Brady's raster code only leaves exactly 0xFFFFFFFF unprinted.
        // New key in 1.0.12, so phones that tried format 1 while testing start again from the working default.
        get => Preferences.Get("PrintImageFormat.v2", StripRenderer.ImageFormats.PngRgba);
        set => Preferences.Set("PrintImageFormat.v2", value);
    }

    public int DpiOverride
    {
        get => Preferences.Get(nameof(DpiOverride), 0);
        set => Preferences.Set(nameof(DpiOverride), value);
    }

    /// <summary>Send explicit sizes (mm) to PrintAsync. Turn off to let the SDK size the label from the printer's settings.</summary>
    public bool SendExplicitSize
    {
        // v1.0.9: off by default (new key). Brady's own sizing derives the label length from the picture's shape, which
        // is exact once the picture is cropped to the printable band; the explicit-size call's meaning is unclear.
        get => Preferences.Get("SendExplicitSize.v2", false);
        set => Preferences.Set("SendExplicitSize.v2", value);
    }

    /// <summary>Tape width of the desktop simulated printer (mm). 12.7 = 1/2 in, 19.05 = 3/4 in, 25.4 = 1 in.</summary>
    public double SimTapeWidthMm
    {
        get => Preferences.Get(nameof(SimTapeWidthMm), 19.05);
        set => Preferences.Set(nameof(SimTapeWidthMm), value);
    }

    public string? LastTemplateId
    {
        get => Preferences.Get(nameof(LastTemplateId), (string?)null);
        set => Preferences.Set(nameof(LastTemplateId), value);
    }
}
