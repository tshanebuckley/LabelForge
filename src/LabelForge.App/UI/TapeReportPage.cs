using System.Globalization;
using LabelForge.App.Services;
using LabelForge.Core.Layout;
using LabDomain;

namespace LabelForge.App.UI;

/// <summary>Tap the tape gauge: tape left, what it's enough for, the cartridge, the roll length and the battery.</summary>
public sealed class TapeReportPage : ContentPage
{
    private readonly IPrinterService _printer;
    private readonly TapeTracker _tape;
    private readonly PrintPlan? _plan;
    private readonly VerticalStackLayout _body = new() { Spacing = 12 };
    private readonly AppSettings? _settings = IPlatformApplication.Current?.Services.GetService(typeof(AppSettings)) as AppSettings;

    public TapeReportPage(IPrinterService printer, TapeTracker tape, PrintPlan? plan)
    {
        _printer = printer; _tape = tape; _plan = plan;
        this.Bg(Theme.Background);
        var close = Theme.Icon(Theme.Icons.Close, "Close (Esc)");
        close.Clicked += async (_, _) => await Navigation.PopModalAsync(animated: false);
        var refresh = Theme.Icon(Theme.Icons.Refresh, "Ask the printer again");
        refresh.Clicked += (_, _) => { _printer.RefreshStatus(); Build(); };
        var top = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(4, 4, 4, 0) };
        top.Add(close, 0, 0);
        top.Add(new Label { Text = "Tape and printer", FontSize = 18, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurface), 1, 0);
        top.Add(refresh, 2, 0);
        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
        root.Add(top, 0, 0);
        root.Add(new ScrollView { Content = new VerticalStackLayout { Padding = new Thickness(16, 8, 16 + Theme.ScrollGutter, 24), MaximumWidthRequest = 720, Children = { _body } } }, 0, 1);
        Content = root;
        Build();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Shortcuts.Handler += OnShortcut;
    }

    protected override void OnDisappearing()
    {
        Shortcuts.Handler -= OnShortcut;
        base.OnDisappearing();
    }

    private bool OnShortcut(string cmd)
    {
        if (cmd != Shortcuts.Close) return false;
        _ = Navigation.PopModalAsync(animated: false);
        return true;
    }

    private void Build()
    {
        _body.Children.Clear();
        if (!_printer.IsConnected)
        {
            _body.Add(Theme.Card(Theme.Body("No printer connected. Connect on the Printer tab to see the tape.")));
            return;
        }
        var e = _tape.Estimate();
        var leader = _settings?.LeaderMm ?? 12;

        // ---- Tape left
        var tape = new VerticalStackLayout { Spacing = 8, Children = { Theme.SectionTitle("Tape left") } };
        if (_printer.IsSupplyValid == false)
        {
            tape.Add(Theme.Notice(error: true, out var l));
            l.Add(Theme.Body("The printer doesn't recognise the loaded tape (missing, damaged or unknown). Printing won't work until it's reloaded or replaced."));
        }
        if (e.Percent is { } p)
        {
            tape.Add(Bar(p));
            tape.Add(new Label
            {
                Text = e.RemainingMm is { } mm ? $"{p}%  ·  about {TapeIndicator.Length(mm)}" : $"{p}%",
                FontSize = 22, FontAttributes = FontAttributes.Bold,
            }.Fg(p <= TapeGauge.LowPercent ? Theme.Error : Theme.OnSurface));
            if (e.RemainingMm is { } left && _plan is { Labels.Count: > 0 } plan)
            {
                var perRun = plan.EstimatedTapeMm(leader);
                var perLabel = plan.PrintedLengthMm / plan.Labels.Count;
                tape.Add(Theme.Body($"Enough for about {Math.Floor(left / perRun):0} more run{(Math.Floor(left / perRun) == 1 ? "" : "s")} like the one on the Print screen ({plan.Labels.Count} labels, {TapeIndicator.Length(perRun)} each), or about {Math.Floor(Math.Max(0, left - leader) / perLabel):0} labels of that size."));
            }
            else if (e.RemainingMm is null)
                tape.Add(Theme.Secondary("To show this in metres and stop prints that won't fit, LabelForge needs the roll's length: enter it below, or it learns it after you've printed a few percent of the roll."));
        }
        else tape.Add(Theme.Body("This cartridge doesn't report how much tape is left (only Brady's smart cartridges do), so LabelForge can't check whether a job fits."));
        _body.Add(Theme.Card(tape));

        // ---- Roll length
        if (_tape.Stats is { } stats)
        {
            var learned = TapeGauge.LearnedLengthMm(stats);
            var inches = Theme.Units == "in";
            var entry = new Entry
            {
                Keyboard = Keyboard.Numeric, Placeholder = inches ? "e.g. 25" : "e.g. 7.62",
                Text = stats.EnteredLengthMm is { } en ? (inches ? (en / 304.8).ToString("0.##", CultureInfo.InvariantCulture) : (en / 1000).ToString("0.##", CultureInfo.InvariantCulture)) : "",
            };
            var status = Theme.Secondary("");
            var save = Theme.Tonal("Use this length", Theme.Icons.Save);
            save.Clicked += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(entry.Text)) { _tape.SetEnteredLength(null); Build(); return; }
                // Accept "7.62" and "7,62" whatever the phone's region.
                if (!double.TryParse(entry.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v <= 0 || v > (inches ? 500 : 150))
                {
                    status.Text = inches ? "Enter the roll length in feet, e.g. 25." : "Enter the roll length in metres, e.g. 7.62.";
                    status.Fg(Theme.Error);
                    return;
                }
                _tape.SetEnteredLength(inches ? v * 304.8 : v * 1000);
                Build();
            };
            var roll = new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Theme.SectionTitle("Roll length"),
                    Theme.Body(e.Source switch
                    {
                        TapeLengthSource.Entered => $"Using the length you entered: {TapeIndicator.Length(e.RollLengthMm!.Value)}.",
                        TapeLengthSource.Learned => $"Learned from your prints: about {TapeIndicator.Length(e.RollLengthMm!.Value)} (from {TapeIndicator.Length(stats.LearnedMm)} printed over {stats.PercentDropped}%).",
                        _ => stats.PercentDropped > 0
                            ? $"Still learning: {stats.PercentDropped} of the {TapeGauge.MinDropToLearn} percent needed so far."
                            : "Not known yet.",
                    }),
                    Theme.Secondary("It's printed on the cartridge box (e.g. \"7.62 m\" / \"25 ft\"). Leave the box empty to let LabelForge learn it. It's remembered for this cartridge type."),
                    Theme.Field(inches ? "Roll length (feet)" : "Roll length (metres)", entry, null, out _),
                    Theme.Wrap(save),
                    status,
                },
            };
            if (learned is not null || stats.PercentDropped > 0)
            {
                var forget = Theme.TextButton("Forget the learned length", Theme.Icons.Restore);
                forget.Clicked += (_, _) => { _tape.ForgetLearned(); Build(); };
                roll.Add(forget);
            }
            _body.Add(Theme.Card(roll));
        }

        // ---- Cartridge
        var cart = new VerticalStackLayout { Spacing = 4, Children = { Theme.SectionTitle("Cartridge") } };
        void Row(string label, string? value) { if (!string.IsNullOrWhiteSpace(value)) cart.Add(Theme.Body($"{label}: {value}")); }
        Row("Part", _printer.SupplyName);
        Row("Size", _printer.SupplyDimensions);
        Row("Tape width", _printer.TapeWidthMm is { } w ? $"{w:0.##} mm" : null);
        Row("Type", _printer.IsDieCut switch { true => "die-cut labels (fixed size)", false => "continuous tape", _ => null });
        Row("Recognised by the printer", _printer.IsSupplyValid switch { true => "yes", false => "no", _ => null });
        _body.Add(Theme.Card(cart));

        // ---- Printer
        var printer = new VerticalStackLayout { Spacing = 4, Children = { Theme.SectionTitle("Printer") } };
        printer.Add(Theme.Body(_printer.PrinterName ?? "Connected"));
        if (_printer.BatteryPercent is { } b)
            printer.Add(Theme.Body($"Battery: {b}%{(_printer.IsCharging == true ? " (charging)" : "")}"));
        if (_printer.Alert is { } alert)
        {
            printer.Add(Theme.Notice(error: true, out var al));
            al.Add(Theme.Body(alert));
        }
        _body.Add(Theme.Card(printer));

        _body.Add(Theme.Secondary("How it's worked out: the printer reports a whole percentage. LabelForge multiplies it by the roll length and subtracts what it printed since the percentage last changed. Before printing, it checks the job against what's left and won't start a job that can't fit."));
    }

    private static View Bar(int percent)
    {
        var track = new Grid { HeightRequest = 14 };
        var bg = new BoxView { CornerRadius = 7 }.Bg(Theme.SurfaceVariant);
        var fill = new BoxView { CornerRadius = 7, HorizontalOptions = LayoutOptions.Start }.Bg(TapeIndicator.Level(percent));
        track.Add(bg);
        track.Add(fill);
        track.SizeChanged += (_, _) => fill.WidthRequest = Math.Max(percent > 0 ? 6 : 0, track.Width * percent / 100.0);
        SemanticProperties.SetDescription(track, $"{percent} percent of the tape left");
        return track;
    }
}
