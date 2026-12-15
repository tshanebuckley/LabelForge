using System.ComponentModel;
using System.Globalization;
using LabelForge.App.Services;
using LabelForge.Core.Jobs;
using LabelForge.Core.Layout;

namespace LabelForge.App.UI;

/// <summary>Find and connect the Brady printer, check the loaded tape, and set print calibration.</summary>
public sealed class PrinterPage : TabView
{
    private readonly IPrinterService _printer;
    private readonly AppSettings _settings;
    private readonly TemplateRepository _repo;
    private readonly ITextMeasurer _measurer;
    private readonly StripRenderer _renderer;
    private readonly VerticalStackLayout _compareHost = new() { Spacing = 8 };
    private readonly Picker _rotation = new() { Title = "Rotation" };
    private readonly Picker _format = new() { Title = "Image file format" };
    private readonly VerticalStackLayout _formatHost = new() { Spacing = 8 };
    private static readonly int[] Rotations = { 0, 180, 90, 270 };

    private readonly VerticalStackLayout _connection = new() { Spacing = 10 };
    private readonly Label _logText = new() { FontFamily = "monospace", FontSize = 12, LineBreakMode = LineBreakMode.WordWrap };

    private readonly TapeIndicator _tapeGauge;

    public PrinterPage(IPrinterService printer, AppSettings settings, TemplateRepository repo, ITextMeasurer measurer, TapeTracker tape,
                       StripRenderer renderer)
    {
        _printer = printer; _settings = settings; _repo = repo; _measurer = measurer; _renderer = renderer;
        _tapeGauge = new TapeIndicator(printer, tape, () => null) { HorizontalOptions = LayoutOptions.Start };
        Title = "Printer";
        this.Bg(Theme.Background);

        var calibrate = Theme.Outlined("Print calibration label (30 mm)");
        calibrate.Clicked += async (_, _) => await PrintCalibrationAsync();

        // Settings
        var rotation = _rotation;
        rotation.ItemsSource = Rotations.Select(r => r == 0 ? "0° (as read, recommended)" : $"{r}°").ToList();
        rotation.SelectedIndex = Math.Max(0, Array.IndexOf(Rotations, _settings.RotationDegrees));
        rotation.SelectedIndexChanged += (_, _) => { if (rotation.SelectedIndex >= 0) _settings.RotationDegrees = Rotations[rotation.SelectedIndex]; };

        var styles = StripRenderer.ImageStyles.All;
        var style = new Picker { Title = "Image coding", ItemsSource = styles.Select(x => x.Label).ToList() };
        style.SelectedIndex = Math.Max(0, Array.FindIndex(styles, x => x.Value == _settings.PrintImageStyle));
        style.SelectedIndexChanged += (_, _) => { if (style.SelectedIndex >= 0) _settings.PrintImageStyle = styles[style.SelectedIndex].Value; };
        var formats = StripRenderer.ImageFormats.All;
        _format.ItemsSource = formats.Select(x => x.Label).ToList();
        _format.SelectedIndex = Math.Max(0, Array.FindIndex(formats, x => x.Value == _settings.PrintImageFormat));
        _format.SelectedIndexChanged += (_, _) => { if (_format.SelectedIndex >= 0) _settings.PrintImageFormat = formats[_format.SelectedIndex].Value; };
        var formatTest = Theme.Tonal("Print the image format test (5 short labels)", Theme.Icons.Print);
        formatTest.Clicked += async (_, _) => await PrintFormatTestAsync();
        var alignment = Theme.Outlined("Brady's alignment label");
        alignment.Clicked += async (_, _) =>
        {
            if (!_printer.IsConnected) { await DisplayAlert("No printer", "Connect to the printer first.", "OK"); return; }
            var r = await _printer.PrintAlignmentLabelAsync();
            await DisplayAlert(r.Success ? "Sent" : "Failed", r.Message + (r.Success ? "\n\nIf this label prints properly, the printer is fine and the problem is in how pictures are printed." : ""), "OK");
        };
        var blank = Theme.Outlined("Blank label (all white)");
        blank.Clicked += async (_, _) => await PrintBlankAsync();
        var compare = Theme.Tonal("Compare with the printer's preview", Theme.Icons.Search);
        compare.Clicked += async (_, _) => await CompareAsync();

        var explicitSize = new CheckBox { IsChecked = _settings.SendExplicitSize };
        explicitSize.CheckedChanged += (_, e) => _settings.SendExplicitSize = e.Value;

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 16, 20 + Theme.ScrollGutter, 16), Spacing = 10, MaximumWidthRequest = 900,
                Children =
                {
                    _connection,
                    ConnectionLog(),

                    SimulatorSettings(),

                    Header("Calibration"),
                    Note("Print this once after setup. It should read upright with TOP EDGE at the top of the tape and measure 30 mm. If it's upside down, switch Rotation between 0° and 180° and print again. If it's small, squashed or sideways, use Compare below. If it isn't 30 mm long, try switching \"Send explicit size\" on."),
                    calibrate,
                    Labeled("Turn the image before sending (0° = as read; Brady lays the picture's width along the tape)", rotation),
                    Labeled("Send explicit size (mm) with each job", new HorizontalStackLayout { Children = { explicitSize, new Label { Text = "On", VerticalOptions = LayoutOptions.Center } } }),
                    Labeled("Resolution override (dpi, 0 = printer's own: M211 203, M511 300)", NumberEntry(_settings.DpiOverride, v => _settings.DpiOverride = (int)v)),

                    Header("Brady Printer Preview"),
                    Note("Brady's printer software sizes and turns LabelForge's picture of the label by its own rules. A print that is only a small black block means the picture was turned a quarter turn and shrunk to fit (Brady works out the label length from the picture's width ÷ height): use 0° or 180°. \"Compare\" shows Brady's own preview of the calibration label for each way of turning it, without printing: tap \"Use this\" under the one that reads TOP EDGE along the label and fills it, then print the calibration label. If every preview is black, try another image coding. Copy the connection log above if nothing works."),
                    Note("Labels that print as one solid black block, whatever they contain, mean Brady's software reads every pixel as ink — usually a matter of the image file format. The format test prints 5 short labels, numbered 1–5, each in a different format. Pick the number whose label shows a frame and its number, then print the calibration label."),
                    Note("Diagnostic prints: Brady's alignment label is drawn entirely by Brady's software (tests the printer). The blank label is an all-white 30 mm picture from LabelForge: it should come out blank; if it comes out black, the content of the picture doesn't matter to the result."),
                    Theme.Wrap(alignment, blank),
                    formatTest,
                    _formatHost,
                    Labeled("Image file format", _format),
                    Labeled("Image coding", style),
                    compare,
                    _compareHost,

                    Header("Tape estimate"),
                    Note("Used only for the estimate on the Print tab. To measure lead-in: print the calibration label and subtract 30 mm from the length of tape that came out."),
                    Labeled("Lead-in/trailer per job (mm)", NumberEntry(_settings.LeaderMm, v => _settings.LeaderMm = v)),
                    Labeled("Label length the stock app would use (mm), for comparison", NumberEntry(_settings.DefaultAppLabelMm, v => _settings.DefaultAppLabelMm = v)),
                },
            },
        };

        _printer.PropertyChanged += OnPrinterChanged;
        Update();
    }

    private void OnPrinterChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A new log line only changes the log; rebuilding the card for it could swallow a tap on "Connect".
        if (e.PropertyName == nameof(IPrinterService.Log)) { _logText.Text = string.Join("\n", _printer.Log.TakeLast(80)); return; }
        Update();
    }

    /// <summary>
    /// The connection card shows one state at a time: not connected (Find / Reconnect + checklist), searching
    /// (printers as they're found, each with Connect), connecting, or connected (details + Disconnect, Feed, Cut).
    /// </summary>
    private void Update()
    {
        _logText.Text = string.Join("\n", _printer.Log.TakeLast(80));
        _connection.Children.Clear();
        var card = new VerticalStackLayout { Spacing = 10 };
        var status = Theme.Body(_printer.StatusText);

        if (_printer.IsConnected)
        {
            card.Add(Heading(Theme.Icons.Check, $"Connected to {_printer.PrinterName ?? "the printer"}", Theme.Primary));
            var facts = new List<string>();
            if (_printer.TapeWidthMm is { } w) facts.Add($"Tape: {_printer.SupplyName ?? "loaded"}, {w:0.##} mm wide");
            if (_printer.SupplyColors is { } colors) facts.Add($"Reported {colors}");
            if (_printer.PrintableWidthMm is { } pw) facts.Add($"Prints the middle {pw:0.##} mm ({_printer.PrintableWidthSource}); labels are sized to fit it.");
            else if (_printer.TapeWidthMm is null) facts.Add("The printer didn't report the tape width: labels use the template's tape width.");
            if (_printer.IsDieCut == true) facts.Add("Die-cut labels are loaded: their size is set by the label, not this app.");
            if (_printer.BatteryPercent is { } b) facts.Add($"Battery: {b}%");
            foreach (var f in facts) card.Add(Theme.Body(f));
            if (_tapeGauge.Parent is Layout old) old.Remove(_tapeGauge);
            card.Add(_tapeGauge);
            card.Add(Theme.Secondary("Tap the tape gauge for the full report and the roll length."));
            if (_printer.Alert is { Length: > 0 } alert)
            {
                card.Add(Theme.Notice(error: true, out var lines));
                lines.Add(Theme.Body(alert));
            }
            var disconnect = Theme.Outlined("Disconnect", Theme.Icons.LinkOff);
            disconnect.Clicked += async (_, _) => await _printer.DisconnectAsync();
            var refresh = Theme.TextButton("Refresh", Theme.Icons.Refresh);
            refresh.Clicked += (_, _) => _printer.RefreshStatus();
            var feed = Theme.TextButton("Feed tape");
            feed.Clicked += async (_, _) => await _printer.FeedAsync();
            var cut = Theme.TextButton("Cut");
            cut.Clicked += async (_, _) => await _printer.CutAsync();
            card.Add(Theme.Wrap(disconnect, refresh, feed, cut));
        }
        else if (_printer.IsConnecting)
        {
            card.Add(Heading(Theme.Icons.Bluetooth, "Connecting…", Theme.OnSurface));
            card.Add(new ActivityIndicator { IsRunning = true, HorizontalOptions = LayoutOptions.Start });
            card.Add(status);
        }
        else if (_printer.IsDiscovering || _printer.Discovered.Count > 0)
        {
            card.Add(Heading(Theme.Icons.Search, _printer.IsDiscovering ? "Searching for printers…" : "Printers found", Theme.OnSurface));
            if (_printer.IsDiscovering) card.Add(new ActivityIndicator { IsRunning = true, HorizontalOptions = LayoutOptions.Start });
            card.Add(status);
            foreach (var p in _printer.Discovered)
            {
                var connect = Theme.FilledButton("Connect", Theme.Icons.Bluetooth);
                connect.Clicked += async (_, _) => await _printer.ConnectAsync(p);
                var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
                var info = new VerticalStackLayout
                {
                    Spacing = 0, VerticalOptions = LayoutOptions.Center,
                    Children = { new Label { Text = p.Name, FontSize = 16, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface), Theme.Secondary(p.Connection) },
                };
                if (p.OnePhoneAtATime)
                    info.Add(Theme.Secondary("Connects to one phone or app at a time. If it was used with Brady's app or another phone: " + PrinterModels.ReleaseOwnership));
                row.Add(info, 0, 0);
                row.Add(connect, 1, 0);
                card.Add(Theme.Card(row, 10));
            }
            if (_printer.IsDiscovering && _printer.Discovered.Count == 0)
                card.Add(Theme.Secondary("Nothing yet. Printers usually appear within 10 seconds; the name starts with the model (e.g. M211-…, M511-…)."));
            var stop = _printer.IsDiscovering ? Theme.Outlined("Stop searching", Theme.Icons.Close) : Theme.Outlined("Search again", Theme.Icons.Search);
            stop.Clicked += async (_, _) => { if (_printer.IsDiscovering) _printer.StopDiscovery(); else await _printer.StartDiscoveryAsync(); };
            card.Add(stop);
        }
        else
        {
            card.Add(Heading(Theme.Icons.LinkOff, "No printer connected", Theme.OnSurface));
            card.Add(status);
            // One main action: reconnecting to the known printer if there is one, otherwise searching.
            var last = _printer.LastPrinterName is { Length: > 0 } n ? n : null;
            var find = last is null ? Theme.FilledButton("Find printer", Theme.Icons.Search) : Theme.Outlined("Find another printer", Theme.Icons.Search);
            find.Clicked += async (_, _) => await _printer.StartDiscoveryAsync();
            var buttons = new List<View>();
            if (last is not null)
            {
                var again = Theme.FilledButton($"Reconnect to {last}", Theme.Icons.Bluetooth);
                again.Clicked += async (_, _) => await _printer.ReconnectLastAsync();
                buttons.Add(again);
            }
            buttons.Add(find);
            card.Add(Theme.Wrap(buttons.ToArray()));
            card.Add(Checklist());
        }
        _connection.Add(Theme.Card(card));
    }

    private static View Heading(string icon, string text, (Color L, Color D) color)
    {
        var glyph = new Label { Text = icon, FontFamily = Theme.IconFont, FontSize = 22, VerticalOptions = LayoutOptions.Center, FontAutoScalingEnabled = false }.Fg(color);
        var label = new Label { Text = text, FontSize = 18, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface);
        return new HorizontalStackLayout { Spacing = 8, Children = { glyph, label } };
    }

    private static View Checklist() => new VerticalStackLayout
    {
        Spacing = 2,
        Children =
        {
            Theme.Secondary("Before searching:"),
            Theme.Secondary("•  Turn the printer on (press the power button; on the M511 hold it for one second). Its Bluetooth light pulses when it's ready to connect."),
            Theme.Secondary("•  M211 / M610: these belong to the first phone or app that connects, even after it disconnects. If it was used with Brady's Express Labels app or another phone, hold the power button for 5 seconds until the light pulses, then connect here."),
            Theme.Secondary("•  M511: if Brady's Express Labels app is open on screen on any phone, switch away from it; while it's in front it keeps the printer busy."),
            Theme.Secondary("•  Turn on Bluetooth and Location, and allow \"Nearby devices\" and \"Location\" when LabelForge asks."),
            Theme.Secondary("•  Don't pair the printer in Android's Bluetooth settings (Brady advises against it). If it's listed there, tap it → Forget."),
        },
    };

    private View ConnectionLog()
    {
        var body = new VerticalStackLayout { Spacing = 8, IsVisible = false };
        var toggle = Theme.TextButton("Connection log (for troubleshooting)", Theme.Icons.List);
        toggle.Clicked += (_, _) => body.IsVisible = !body.IsVisible;
        var copy = Theme.Outlined("Copy log", Theme.Icons.Copy);
        copy.Clicked += async (_, _) =>
        {
            await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default.SetTextAsync(string.Join("\n", _printer.Log));
            copy.Text = "Copied";
        };
        _logText.Fg(Theme.OnSurfaceVariant);
        body.Add(Theme.Secondary("Every step of searching and connecting. If the printer won't connect, copy this and send it."));
        body.Add(Theme.Card(_logText, 10));
        body.Add(copy);
        return new VerticalStackLayout { Spacing = 4, Children = { toggle, body } };
    }

    private async Task PrintCalibrationAsync()
    {
        if (!_printer.IsConnected) { await DisplayAlert("No printer", "Connect to the printer first.", "OK"); return; }
        var schema = _repo.LoadPackaged("calibration");
        var values = FieldValues.FromDefaults(schema, DateTime.Today);
        var exp = JobExpander.Expand(schema, values, DateTime.Today);
        var width = _printer.TapeWidthMm ?? schema.Label.TapeWidthMm;
        var plan = PrintPlanner.Build(schema, exp.Labels, values, width, _measurer, _settings.LeaderMm, _settings.Limits(_printer));
        var r = await _printer.PrintAsync(plan);
        await DisplayAlert(r.Success ? "Sent" : "Failed", r.Message, "OK");
    }

    /// <summary>
    /// Brady's own preview of the calibration label for each way of turning it (current coding), with "Use this".
    /// </summary>
    private bool _comparing, _compareAgain;

    private async Task CompareAsync()
    {
        // One comparison at a time (two would mix their cards); a request meanwhile runs once it's done.
        if (_comparing) { _compareAgain = true; return; }
        _comparing = true;
        try
        {
            do
            {
                _compareAgain = false;
                _compareHost.Children.Clear();
                await CompareCoreAsync();
            } while (_compareAgain);
        }
        finally { _comparing = false; }
    }

    private async Task CompareCoreAsync()
    {
        if (!_printer.IsConnected) { _compareHost.Add(Theme.Secondary("Connect to the printer first.")); return; }
        try
        {
            var schema = _repo.LoadPackaged("calibration");
            var values = FieldValues.FromDefaults(schema, DateTime.Today);
            var exp = JobExpander.Expand(schema, values, DateTime.Today);
            var width = _printer.TapeWidthMm ?? schema.Label.TapeWidthMm;
            var plan = PrintPlanner.Build(schema, exp.Labels, values, width, _measurer, _settings.LeaderMm, _settings.Limits(_printer));
            var style = _settings.PrintImageStyle;
            foreach (var rot in Rotations)
            {
                var jobs = await Task.Run(() => PrintJobBuilder.Build(plan, _renderer, _printer.Dpi, rot, style, _printer.PrintableWidthMm, _settings.PrintImageFormat));
                var png = jobs[0].PngImages[0];
                var preview = await _printer.PrinterPreviewAsync(png);
                var use = Theme.Outlined(_settings.RotationDegrees == rot ? "In use" : "Use this", Theme.Icons.Check);
                use.HorizontalOptions = LayoutOptions.Start;
                var turn = rot;
                use.Clicked += (_, _) =>
                {
                    _settings.RotationDegrees = turn;
                    _rotation.SelectedIndex = Array.IndexOf(Rotations, turn);
                    _ = CompareAsync(); // refreshes "In use" (after the running comparison, if any)
                };
                var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Start };
                row.Add(Picture("Sent", png, 120));
                row.Add(preview is null ? Theme.Secondary("No preview from the printer software (see the connection log).") : Picture("Brady's preview", preview, 160));
                _compareHost.Add(Theme.Card(new VerticalStackLayout
                {
                    Spacing = 6,
                    Children = { Theme.SectionTitle(rot == 0 ? "Turned 0° (as read)" : $"Turned {rot}°"), row, use },
                }));
            }
        }
        catch (Exception ex) { _compareHost.Add(Theme.Secondary("Couldn't compare: " + ex.Message)); }
    }

    /// <summary>
    /// Five short labels, each with a frame, a big number and a stripe, in the five image formats (1–5, in order),
    /// sized and turned like real labels. The one that prints correctly names the format to use.
    /// </summary>
    private async Task PrintFormatTestAsync()
    {
        _formatHost.Children.Clear();
        if (!_printer.IsConnected) { _formatHost.Add(Theme.Secondary("Connect to the printer first.")); return; }
        if (!await DisplayAlert("Image format test", "Prints 5 labels of 18 mm, numbered 1 to 5, each sent in a different image format.", "Print", "Cancel")) return;
        const double lengthMm = 18;
        var dpi = _printer.Dpi;
        var across = _printer.PrintableWidthMm ?? _printer.TapeWidthMm ?? 12.7;
        var rotation = PrintJobBuilder.Rotation(_settings.RotationDegrees);
        var images = await Task.Run(() =>
        {
            var list = new List<byte[]>();
            var formats = StripRenderer.ImageFormats.All;
            for (var i = 0; i < formats.Length; i++)
            {
                using var bmp = TestImage(i + 1, formats[i].Value, lengthMm, across, dpi);
                using var turned = StripRenderer.Rotate(bmp, rotation);
                list.Add(StripRenderer.Encode(turned, formats[i].Value));
            }
            return list;
        });
        var bitmapWidth = rotation is 0 or 180 ? lengthMm : across;
        var r = await _printer.PrintImagesAsync(images, bitmapWidth, lengthMm);
        if (!r.Success) { _formatHost.Add(Theme.Secondary(r.Message)); return; }
        _formatHost.Add(Theme.Body("Which label shows a frame and its number (not a solid block)? Tap it:"));
        var row = Theme.Wrap();
        var all = StripRenderer.ImageFormats.All;
        for (var i = 0; i < all.Length; i++)
        {
            var value = all[i].Value;
            var b = Theme.Outlined($"{i + 1}");
            b.Clicked += (_, _) =>
            {
                _settings.PrintImageFormat = value;
                _format.SelectedIndex = Array.FindIndex(all, x => x.Value == value);
                _formatHost.Children.Clear();
                _formatHost.Add(Theme.Body($"Using format {all[_format.SelectedIndex].Label}. Now print the calibration label."));
            };
            row.Add(b);
        }
        _formatHost.Add(row);
        _formatHost.Add(Theme.Secondary("None of them? Copy the connection log and send it with a photo."));
    }

    /// <summary>An all-white 30 mm picture, sent like a real label.</summary>
    private async Task PrintBlankAsync()
    {
        if (!_printer.IsConnected) { await DisplayAlert("No printer", "Connect to the printer first.", "OK"); return; }
        const double lengthMm = 30;
        var dpi = _printer.Dpi;
        var across = _printer.PrintableWidthMm ?? _printer.TapeWidthMm ?? 12.7;
        var rotation = PrintJobBuilder.Rotation(_settings.RotationDegrees);
        var format = _settings.PrintImageFormat;
        var png = await Task.Run(() =>
        {
            var pxPerMm = dpi / 25.4;
            using var bmp = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo((int)Math.Round(lengthMm * pxPerMm), (int)Math.Round(across * pxPerMm), SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque));
            bmp.Erase(SkiaSharp.SKColors.White);
            using var turned = StripRenderer.Rotate(bmp, rotation);
            return StripRenderer.Encode(turned, format);
        });
        var r = await _printer.PrintImagesAsync(new[] { png }, rotation is 0 or 180 ? lengthMm : across, lengthMm);
        await DisplayAlert(r.Success ? "Sent" : "Failed", r.Message, "OK");
    }

    /// <summary>Test label: frame, big number on the left, stripes on the right (readable, before turning).</summary>
    private static SkiaSharp.SKBitmap TestImage(int number, string format, double lengthMm, double acrossMm, int dpi)
    {
        var pxPerMm = dpi / 25.4f;
        var w = (int)Math.Round(lengthMm * pxPerMm);
        var h = (int)Math.Round(acrossMm * pxPerMm);
        var bmp = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque));
        using var canvas = new SkiaSharp.SKCanvas(bmp);
        canvas.Clear(SkiaSharp.SKColors.White);
        using var ink = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Black, IsAntialias = false, Style = SkiaSharp.SKPaintStyle.Stroke, StrokeWidth = Math.Max(2, pxPerMm * 0.6f) };
        var inset = ink.StrokeWidth / 2 + 1;
        canvas.DrawRect(inset, inset, w - 2 * inset, h - 2 * inset, ink);
        ink.Style = SkiaSharp.SKPaintStyle.Fill;
        for (var x = w * 0.6f; x < w - pxPerMm * 1.5f; x += pxPerMm * 1.6f)
            canvas.DrawRect(x, h * 0.25f, pxPerMm * 0.8f, h * 0.5f, ink);
        using var font = new SkiaSharp.SKFont(SkiaSharp.SKTypeface.FromFamilyName(null, SkiaSharp.SKFontStyle.Bold), h * 0.7f) { Edging = SkiaSharp.SKFontEdging.Alias };
        canvas.DrawText(number.ToString(), w * 0.12f, h * 0.78f, font, ink);
        return bmp;
    }

    private static View Picture(string caption, byte[] png, double height = 220)
    {
        var image = new Image { Source = ImageSource.FromStream(() => new MemoryStream(png)), HeightRequest = height, Aspect = Aspect.AspectFit, HorizontalOptions = LayoutOptions.Start };
        SemanticProperties.SetDescription(image, caption);
        // A light frame so a white image is visible on the white card.
        var frame = new Border { Content = image, Padding = 4, StrokeThickness = 1, HorizontalOptions = LayoutOptions.Start, BackgroundColor = Colors.LightGray };
        return new VerticalStackLayout { Spacing = 4, Margin = new Thickness(0, 0, 12, 8), Children = { Theme.Secondary(caption), frame } };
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
        var newRoll = Theme.Outlined("Load a new roll (simulated)");
        newRoll.Clicked += (_, _) => ((SimulatedPrinterService)_printer).LoadNewRoll();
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
                Note("Brady's SDK only runs on Android and iOS, so this build saves the exact images and PrintAsync arguments the printer would receive, one folder per print."),
                Labeled("Simulated tape width", picker),
                Theme.Wrap(newRoll, open),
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
            if (double.TryParse((a.NewTextValue ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0) set(v);
        };
        return e;
    }
}
