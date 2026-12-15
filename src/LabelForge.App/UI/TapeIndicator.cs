using LabelForge.App.Services;
using LabelForge.Core.Layout;

namespace LabelForge.App.UI;

/// <summary>
/// A battery-style gauge of tape left ("▮▮▮▯ 62%"). Tap it for the full tape and printer report.
/// Hidden when no printer is connected or the cartridge doesn't report tape.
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

    public const double GaugeWidth = 30;

    public TapeIndicator(IPrinterService printer, TapeTracker tape, Func<PrintPlan?> currentPlan)
    {
        _printer = printer; _tape = tape; _currentPlan = currentPlan;
        var inner = new Grid { WidthRequest = GaugeWidth - 4, HeightRequest = 10 };
        inner.Add(_fill);
        _shell = new Border
        {
            WidthRequest = GaugeWidth, HeightRequest = 16, Padding = 2, StrokeThickness = 1.5, VerticalOptions = LayoutOptions.Center,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 3 }, Content = inner,
        };
        var nub = new BoxView { WidthRequest = 2, HeightRequest = 6, VerticalOptions = LayoutOptions.Center }.Bg(Theme.OnSurfaceVariant);
        var visual = new HorizontalStackLayout
        {
            Spacing = 6, Padding = new Thickness(6, 0), VerticalOptions = LayoutOptions.Center, InputTransparent = true,
            Children = { new HorizontalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center, Children = { _shell, nub } }, _text },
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
