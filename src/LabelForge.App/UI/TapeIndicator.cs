using LabelForge.App.Services;
using LabelForge.Core.Layout;

namespace LabelForge.App.UI;

/// <summary>
/// A plain bar of tape left ("Tape ▬▬▬▭ 62% · 4.7 m"). Tap it for the full tape and printer report.
/// Hidden when no printer is connected or the cartridge doesn't report tape. (The printer's battery has its own
/// battery icon: <see cref="BatteryIndicator"/>.)
/// </summary>
public sealed class TapeIndicator : ContentView
{
    private readonly IPrinterService _printer;
    private readonly TapeTracker _tape;
    private readonly Func<PrintPlan?> _currentPlan;
    private readonly BoxView _fill = new() { CornerRadius = 1, HorizontalOptions = LayoutOptions.Start };
    private readonly Label _text = new() { FontSize = 13, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center };
    private readonly Border _shell;
    private readonly Button _button;

    public const double GaugeWidth = 40;

    public TapeIndicator(IPrinterService printer, TapeTracker tape, Func<PrintPlan?> currentPlan)
    {
        _printer = printer; _tape = tape; _currentPlan = currentPlan;
        var inner = new Grid { WidthRequest = GaugeWidth - 4, HeightRequest = 6 };
        inner.Add(_fill);
        _shell = new Border
        {
            WidthRequest = GaugeWidth, HeightRequest = 10, Padding = 1, StrokeThickness = 1, VerticalOptions = LayoutOptions.Center,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 2 }, Content = inner,
        };
        var caption = new Label { Text = "Tape", FontSize = 13, VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurfaceVariant);
        var visual = new HorizontalStackLayout
        {
            Spacing = 6, Padding = new Thickness(6, 0), VerticalOptions = LayoutOptions.Center, InputTransparent = true,
            Children = { caption, _shell, _text },
        };
        // A real (transparent) button on top: reachable with Tab on a docked keyboard and announced as a button.
        _button = new Button { BackgroundColor = Colors.Transparent, BorderWidth = 0, Text = "", Padding = 0, MinimumHeightRequest = Theme.Touch };
        _button.Clicked += async (_, _) => await OpenReportAsync();
        ToolTipProperties.SetText(_button, "Tape left: tap for details");
        var grid = new Grid { MinimumHeightRequest = Theme.Touch, VerticalOptions = LayoutOptions.Center };
        grid.Add(visual);
        grid.Add(_button);
        Content = grid;

        _printer.PropertyChanged += (_, _) => MainThread.BeginInvokeOnMainThread(Update);
        _tape.Changed += () => MainThread.BeginInvokeOnMainThread(Update);
        Update();
    }

    private async Task OpenReportAsync()
    {
        var nav = Application.Current?.Windows[0].Page?.Navigation;
        if (nav is null || nav.ModalStack.Count > 0) return;
        await nav.PushModalAsync(new TapeReportPage(_printer, _tape, _currentPlan()), animated: false);
    }

    private void Update()
    {
        var e = _tape.Estimate();
        IsVisible = _printer.IsConnected && (e.Tracked || _printer.IsSupplyValid == false);
        if (!IsVisible) return;
        if (_printer.IsSupplyValid == false)
        {
            _fill.WidthRequest = 0;
            _text.Text = "Tape?";
            _text.Fg(Theme.Error);
            _shell.SetAppThemeColor(Border.StrokeProperty, Theme.Error.L, Theme.Error.D);
            SemanticProperties.SetDescription(_button, "The printer doesn't recognise the tape. Tap for details.");
            return;
        }
        var p = e.Percent ?? 0;
        var color = Level(p);
        _fill.WidthRequest = Math.Max(p > 0 ? 2 : 0, (GaugeWidth - 4) * p / 100.0);
        _fill.Bg(color);
        _shell.SetAppThemeColor(Border.StrokeProperty, Theme.OnSurfaceVariant.L, Theme.OnSurfaceVariant.D);
        _text.Text = e.RemainingMm is { } mm ? $"{p}% · {Length(mm)}" : $"{p}%";
        _text.Fg(p <= TapeGauge.LowPercent ? Theme.Error : Theme.OnSurface);
        SemanticProperties.SetDescription(_button, $"Tape left: {p} percent{(e.RemainingMm is { } m ? ", about " + Length(m) : "")}. Tap for details.");
    }

    public static (Color L, Color D) Level(int percent) =>
        percent <= TapeGauge.LowPercent ? Theme.Error : percent <= 20 ? Theme.Warning : Theme.Primary;

    /// <summary>"4.7 m", "38 cm" or, in inch mode, "15.4 ft", "14 in".</summary>
    public static string Length(double mm)
    {
        if (Theme.Units == "in")
        {
            var inches = mm / 25.4;
            return inches >= 36 ? $"{inches / 12:0.#} ft" : $"{inches:0} in";
        }
        return mm >= 1000 ? $"{mm / 1000:0.0} m" : $"{mm / 10:0} cm";
    }
}

/// <summary>
/// The printer's battery, with the battery icon for its level (or charging). Tap it for the printer report.
/// Hidden when no printer is connected or it doesn't report a battery level.
/// </summary>
public sealed class BatteryIndicator : ContentView
{
    private readonly IPrinterService _printer;
    private readonly Label _icon = new() { FontFamily = Theme.IconFont, FontSize = 20, VerticalOptions = LayoutOptions.Center, Rotation = 90 };
    private readonly Label _text = new() { FontSize = 13, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center };
    private readonly Button _button;

    public BatteryIndicator(IPrinterService printer, TapeTracker tape, Func<PrintPlan?> currentPlan)
    {
        _printer = printer;
        var visual = new HorizontalStackLayout { Spacing = 2, Padding = new Thickness(4, 0), VerticalOptions = LayoutOptions.Center, InputTransparent = true, Children = { _icon, _text } };
        _button = new Button { BackgroundColor = Colors.Transparent, BorderWidth = 0, Text = "", Padding = 0, MinimumHeightRequest = Theme.Touch };
        _button.Clicked += async (_, _) =>
        {
            var nav = Application.Current?.Windows[0].Page?.Navigation;
            if (nav is null || nav.ModalStack.Count > 0) return;
            await nav.PushModalAsync(new TapeReportPage(_printer, tape, currentPlan()), animated: false);
        };
        ToolTipProperties.SetText(_button, "Printer battery: tap for details");
        var grid = new Grid { MinimumHeightRequest = Theme.Touch, VerticalOptions = LayoutOptions.Center };
        grid.Add(visual);
        grid.Add(_button);
        Content = grid;
        _printer.PropertyChanged += (_, _) => MainThread.BeginInvokeOnMainThread(Update);
        Update();
    }

    private void Update()
    {
        IsVisible = _printer.IsConnected && _printer.BatteryPercent is not null;
        if (!IsVisible) return;
        var p = Math.Clamp(_printer.BatteryPercent ?? 0, 0, 100);
        var charging = _printer.IsCharging == true;
        // Material battery_0_bar … battery_6_bar, battery_full, battery_charging_full, battery_alert.
        string[] bars = { "\uebdc", "\uebd9", "\uebe0", "\uebdd", "\uebe2", "\uebd4", "\uebd2" };
        _icon.Text = charging ? "\ue1a3" : p <= 10 ? "\ue19c" : p >= 95 ? "\ue1a4" : bars[Math.Clamp((int)Math.Round(p / 100.0 * 6), 0, 6)];
        var color = p <= 10 && !charging ? Theme.Error : p <= 20 && !charging ? Theme.Warning : Theme.OnSurfaceVariant;
        _icon.Fg(color);
        _text.Text = $"{p}%";
        _text.Fg(p <= 10 && !charging ? Theme.Error : Theme.OnSurface);
        SemanticProperties.SetDescription(_button, $"Printer battery {p} percent{(charging ? ", charging" : "")}. Tap for details.");
    }
}
