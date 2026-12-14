using System.ComponentModel;
using System.Globalization;
using LabelForge.App.Services;
using LabelForge.Core.Jobs;
using LabelForge.Core.Layout;

namespace LabelForge.App.UI;

/// <summary>Find and connect the M511, check the loaded tape, and set print calibration.</summary>
public sealed class PrinterPage : TabView
{
    private readonly IPrinterService _printer;
    private readonly AppSettings _settings;
    private readonly TemplateRepository _repo;
    private readonly ITextMeasurer _measurer;

    private readonly Label _status = Theme.Body("");
    private readonly Button _search = new() { Text = "Search for printers" };
    private readonly VerticalStackLayout _found = new() { Spacing = 6 };

    public PrinterPage(IPrinterService printer, AppSettings settings, TemplateRepository repo, ITextMeasurer measurer,
                       CloudConfig cloud, GoogleDriveService drive, GitHubLibraryService github)
    {
        _printer = printer; _settings = settings; _repo = repo; _measurer = measurer;
        Title = "Printer";
        this.Bg(Theme.Background);

        _search.Clicked += async (_, _) =>
        {
            if (_printer.IsDiscovering) _printer.StopDiscovery();
            else await _printer.StartDiscoveryAsync();
        };
        var reconnect = Theme.Outlined("Reconnect last");
        reconnect.Clicked += async (_, _) => await _printer.ReconnectLastAsync();
        var disconnect = Theme.Outlined("Disconnect");
        disconnect.Clicked += async (_, _) => await _printer.DisconnectAsync();
        var refresh = Theme.Outlined("Refresh status");
        refresh.Clicked += (_, _) => _printer.RefreshStatus();
        var feed = Theme.Outlined("Feed");
        feed.Clicked += async (_, _) => await _printer.FeedAsync();
        var cut = Theme.Outlined("Cut");
        cut.Clicked += async (_, _) => await _printer.CutAsync();
        var calibrate = Theme.Outlined("Print calibration label (30 mm)");
        calibrate.Clicked += async (_, _) => await PrintCalibrationAsync();

        // Settings
        var rotations = new[] { 90, 270 };
        var rotation = new Picker { Title = "Rotation", ItemsSource = rotations.Select(r => $"{r}°").ToList() };
        rotation.SelectedIndex = Math.Max(0, Array.IndexOf(rotations, _settings.RotationDegrees));
        rotation.SelectedIndexChanged += (_, _) => _settings.RotationDegrees = rotations[Math.Max(0, rotation.SelectedIndex)];

        var explicitSize = new CheckBox { IsChecked = _settings.SendExplicitSize };
        explicitSize.CheckedChanged += (_, e) => _settings.SendExplicitSize = e.Value;

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 16, 20 + Theme.ScrollGutter, 16), Spacing = 10, MaximumWidthRequest = 900,
                Children =
                {
                    Theme.Card(_status),
                    Row(_search, reconnect, disconnect, refresh),
                    _found,
                    Row(feed, cut),

                    SimulatorSettings(),

                    Header("Calibration"),
                    Note("Print this once after setup. It should read upright with TOP EDGE at the top of the tape and measure 30 mm. If it's upside down, switch Rotation between 90° and 270° and print again. If it isn't 30 mm long, try turning off \"Send explicit size\"."),
                    calibrate,
                    Labeled("Turn the image before sending (Brady expects its width across the tape)", rotation),
                    Labeled("Send explicit size (mm) with each job", new HorizontalStackLayout { Children = { explicitSize, new Label { Text = "On", VerticalOptions = LayoutOptions.Center } } }),
                    Labeled("Resolution override (dpi, 0 = printer's own; M511 is 300)", NumberEntry(_settings.DpiOverride, v => _settings.DpiOverride = (int)v)),

                    Header("Tape estimate"),
                    Note("Used only for the estimate on the Print tab. To measure lead-in: print the calibration label and subtract 30 mm from the length of tape that came out."),
                    Labeled("Lead-in/trailer per job (mm)", NumberEntry(_settings.LeaderMm, v => _settings.LeaderMm = v)),
                    Labeled("Label length the stock app would use (mm), for comparison", NumberEntry(_settings.DefaultAppLabelMm, v => _settings.DefaultAppLabelMm = v)),

                    Header("Accounts & sharing"),
                    new AccountsView(cloud, drive, github),
                },
            },
        };

        _printer.PropertyChanged += OnPrinterChanged;
        Update();
    }

    private void OnPrinterChanged(object? sender, PropertyChangedEventArgs e) => Update();

    private void Update()
    {
        _status.Text = _printer.StatusText;
        _search.Text = _printer.IsDiscovering ? "Stop searching" : "Search for printers";
        _found.Children.Clear();
        foreach (var p in _printer.Discovered)
        {
            var connect = Theme.Tonal("Connect", Theme.Icons.Bluetooth);
            connect.Clicked += async (_, _) => await _printer.ConnectAsync(p);
            _found.Add(new HorizontalStackLayout
            {
                Spacing = 10,
                Children = { connect, new Label { Text = $"{p.Name}  ({p.Connection})", VerticalOptions = LayoutOptions.Center } },
            });
        }
        if (_printer.IsDiscovering && _printer.Discovered.Count == 0)
            _found.Add(Theme.Secondary("No printers found yet…"));
    }

    private async Task PrintCalibrationAsync()
    {
        if (!_printer.IsConnected) { await DisplayAlert("No printer", "Connect to the printer first.", "OK"); return; }
        var schema = _repo.LoadPackaged("calibration");
        var values = FieldValues.FromDefaults(schema, DateTime.Today);
        var exp = JobExpander.Expand(schema, values, DateTime.Today);
        var width = _printer.TapeWidthMm ?? schema.Label.TapeWidthMm;
        var plan = PrintPlanner.Build(schema, exp.Labels, values, width, _measurer, _settings.LeaderMm);
        var r = await _printer.PrintAsync(plan);
        await DisplayAlert(r.Success ? "Sent" : "Failed", r.Message, "OK");
    }

    /// <summary>Only on the desktop test build: choose the simulated tape width.</summary>
    private View SimulatorSettings()
    {
        if (_printer is not SimulatedPrinterService) return new ContentView { IsVisible = false };
        var widths = new[] { 6.35, 9.53, 12.7, 19.05, 25.4, 38.1 };
        var picker = new Picker { Title = "Tape width", ItemsSource = widths.Select(w => $"{w:0.##} mm ({w / 25.4:0.###} in)").ToList() };
        picker.SelectedIndex = Math.Max(0, Array.IndexOf(widths, _settings.SimTapeWidthMm));
        picker.SelectedIndexChanged += (_, _) =>
        {
            _settings.SimTapeWidthMm = widths[Math.Max(0, picker.SelectedIndex)];
            _printer.RefreshStatus();
        };
        var open = Theme.Outlined("Open prints folder");
        open.Clicked += async (_, _) =>
        {
            Directory.CreateDirectory(SimulatedPrinterService.OutputRoot);
#if WINDOWS
            System.Diagnostics.Process.Start("explorer.exe", SimulatedPrinterService.OutputRoot);
            await Task.CompletedTask;
#else
            await DisplayAlert("Prints folder", SimulatedPrinterService.OutputRoot, "OK");
#endif
        };
        return new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                Header("Simulated printer (desktop test build)"),
                Note("Brady's SDK only runs on Android and iOS, so this build saves the exact images and PrintAsync arguments the M511 would receive, one folder per print."),
                Labeled("Simulated tape width", picker),
                open,
            },
        };
    }

    private static Label Header(string text) { var l = Theme.SectionTitle(text); l.Margin = new Thickness(0, 16, 0, 0); return l; }
    private static Label Note(string text) => Theme.Secondary(text);

    private static View Row(params View[] views)
    {
        var flex = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var v in views) { v.Margin = new Thickness(0, 0, 8, 6); flex.Children.Add(v); }
        return flex;
    }

    private static View Labeled(string label, View control) =>
        new VerticalStackLayout { Spacing = 2, Children = { new Label { Text = label }, control } };

    private static Entry NumberEntry(double initial, Action<double> set)
    {
        var e = new Entry { Text = initial.ToString(CultureInfo.InvariantCulture), Keyboard = Keyboard.Numeric, WidthRequest = 120, HorizontalOptions = LayoutOptions.Start };
        e.TextChanged += (_, a) =>
        {
            if (double.TryParse(a.NewTextValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0) set(v);
        };
        return e;
    }
}
