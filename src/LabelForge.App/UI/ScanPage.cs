#if ANDROID
using LabelForge.App.Services;
using LabelForge.Core.Jobs;
using LabelForge.Core.Schema;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using ZXing.Net.Maui;
using ZXing.Net.Maui.Controls;
using LabelForge.Core.Conditions;

namespace LabelForge.App.UI;

/// <summary>
/// Reads a label's QR code with the camera and shows what it holds as plain text, with field names spelled out.
/// Phone camera apps treat the plain text as a web search; this screen doesn't.
/// </summary>
public sealed class ScanPage : ContentPage
{
    private readonly TemplateRepository _templates;
    private readonly ConditionRepository _conditions;
    private readonly GitHubLibraryService _github;
    private readonly CameraBarcodeReaderView _camera;
    private readonly VerticalStackLayout _result = new() { Spacing = 10 };
    private readonly Label _hint;
    private readonly Button _again, _copy, _torch;
    private readonly Grid _cameraBox;
    private string _lastText = "";
    private readonly Label _title = new Label { Text = "Scan a label", FontSize = 18, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurface);
    // lablink: the link to a desktop program (started by scanning its code), shown above the camera.
    private readonly ContentView _linkHost = new() { Margin = new Thickness(16, 4, 16, 0) };
    private static LinkService Link => LinkService.Current;

    // Slides or tubes to print labels for: sent by another program (labtrack) as one or more codes, or looked up by
    // the code on a label that is already stuck on. Scanning goes on until "Print these", so a series goes in one run.
    private readonly Action<LabDomain.Doc> _openJob;

    /// <summary>labtrack's own record of a thing with this code, from the runs saved here; null if there is none.</summary>
    private readonly Func<string, LabDomain.Doc?>? _findLabItem;
    private readonly LabDomain.Parts _parts = new();
    private readonly DataRepos _data;
    private readonly List<(LabDomain.Item Item, string Where)> _basket = new();
    private readonly ContentView _basketHost = new() { Margin = new Thickness(16, 4, 16, 0) };

    public ScanPage(TemplateRepository templates, ConditionRepository conditions, GitHubLibraryService github, DataRepos data, Action<LabDomain.Doc> openJob,
                    Func<string, LabDomain.Doc?>? findLabItem = null)
    {
        _openJob = openJob;
        _findLabItem = findLabItem;
        _data = data;
        _github = github;
        _templates = templates;
        _conditions = conditions;
        this.Bg(Theme.Background);

        _camera = new CameraBarcodeReaderView
        {
            Options = new BarcodeReaderOptions { Formats = BarcodeFormat.QrCode, AutoRotate = true, Multiple = false, TryHarder = true },
            CameraLocation = CameraLocation.Rear,
            IsDetecting = false,
        };
        _camera.BarcodesDetected += OnDetected;
        SemanticProperties.SetDescription(_camera, "Camera view. Point it at a label's QR code.");

        var close = Theme.Icon(Theme.Icons.Close, "Close (Esc)");
        close.Clicked += async (_, _) => await CloseAsync();
        _torch = Theme.Icon(Theme.Icons.Flash, "Light on or off");
        _torch.Clicked += (_, _) => _camera.IsTorchOn = !_camera.IsTorchOn;
        var top = new Grid
        {
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) },
            Padding = new Thickness(4, 4, 4, 0),
        };
        top.Add(close, 0, 0);
        top.Add(_title, 1, 0);
        top.Add(_torch, 2, 0);

        // Square-ish camera area with a frame to aim with.
        var frame = new Border
        {
            WidthRequest = 200, HeightRequest = 200, StrokeThickness = 3, BackgroundColor = Colors.Transparent,
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, InputTransparent = true,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
        };
        frame.Stroke = Colors.White;
        _cameraBox = new Grid { HeightRequest = 300, BackgroundColor = Colors.Black, Margin = new Thickness(16, 8) };
        _cameraBox.Add(_camera);
        _cameraBox.Add(frame);
        // Tap the picture to focus there.
        var tapFocus = new TapGestureRecognizer();
        tapFocus.Tapped += (_, e) =>
        {
            if (e.GetPosition(_cameraBox) is { } p && _cameraBox.Width > 0 && _cameraBox.Height > 0)
                FocusAt((float)(p.X / _cameraBox.Width), (float)(p.Y / _cameraBox.Height));
        };
        _cameraBox.GestureRecognizers.Add(tapFocus);

        // Zoom: phone cameras can't focus closer than about 10 cm, which makes a 16 mm code small in the picture.
        // Zooming in lets you hold the label further away, where the camera can focus.
        _zoom = new Slider { Minimum = 0, Maximum = 1, Value = Preferences.Get("scan.zoom", 0.3) };
        _zoom.ValueChanged += (_, e) => { Preferences.Set("scan.zoom", e.NewValue); SetZoom((float)e.NewValue); };
        SemanticProperties.SetDescription(_zoom, "Camera zoom");
        var photo = Theme.Outlined("Take a photo instead", Theme.Icons.Scan);
        photo.Clicked += async (_, _) => await ScanFromPhotoAsync();

        _hint = Theme.Secondary("Hold the label about 15–20 cm away and zoom in until the code fills the frame; tap the picture to focus. Still blurry? \"Take a photo instead\" uses your camera app, which focuses close up. A handheld barcode scanner works too: pull its trigger while this screen is open.");
        _again = Theme.Tonal("Scan another", Theme.Icons.Scan);
        _again.Clicked += (_, _) => StartScanning();
        _copy = Theme.Outlined("Copy text", Theme.Icons.Copy);
        _copy.Clicked += async (_, _) =>
        {
            await Clipboard.Default.SetTextAsync(_lastText);
            _copy.Text = "Copied";
        };
        _again.IsVisible = _copy.IsVisible = false;

        var body = new VerticalStackLayout
        {
            Padding = new Thickness(16, 0, 16 + Theme.ScrollGutter, 24), Spacing = 12,
            Children = { _result, Theme.Wrap(_again, _copy) },
        };

        // Footer while scanning: tips, zoom and the camera-app fallback. Hidden while a result is shown.
        _zoomRow = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 12 };
        _zoomRow.Add(new Label { Text = "Zoom", VerticalOptions = LayoutOptions.Center, FontSize = 14 }.Fg(Theme.OnSurfaceVariant), 0, 0);
        _zoomRow.Add(_zoom, 1, 0);
        photo.HorizontalOptions = LayoutOptions.Start;
        _footer = new VerticalStackLayout
        {
            Spacing = 6, Padding = new Thickness(16, 8, 16, 10),
            Children = { new BoxView { HeightRequest = 1, Margin = new Thickness(-16, -8, -16, 4) }.Bg(Theme.OutlineVariant), _hint, _zoomRow, photo },
        }.Bg(Theme.Surface);

        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } };
        root.Add(top, 0, 0);
        root.Add(new VerticalStackLayout { Children = { _linkHost, _basketHost } }, 0, 1);
        root.Add(_cameraBox, 0, 2);
        root.Add(new ScrollView { Content = body }, 0, 3);
        root.Add(_footer, 0, 4);
        Content = root;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        Shortcuts.Handler += OnShortcut;
        Link.Changed += UpdateLink;
        Link.Ticked += UpdateLinkClock;
        UpdateLink();
#if ANDROID
        ScannerInput.Listen(OnScanner); // a handheld barcode scanner works here with or without the camera
#endif
        var status = await Permissions.CheckStatusAsync<Permissions.Camera>();
        if (status != PermissionStatus.Granted) status = await Permissions.RequestAsync<Permissions.Camera>();
        if (status != PermissionStatus.Granted)
        {
            _cameraBox.IsVisible = false;
            _zoomRow.IsVisible = false; // the tip and "Take a photo instead" stay
            _hint.Text = "LabelForge needs the camera to read QR codes. Allow it in Android Settings → Apps → LabelForge → Permissions, then open Scan again.";
            return;
        }
        StartScanning();
    }

    protected override void OnDisappearing()
    {
        Shortcuts.Handler -= OnShortcut;
        Link.Changed -= UpdateLink;
        Link.Ticked -= UpdateLinkClock;
#if ANDROID
        ScannerInput.Stop(OnScanner);
#endif
        _camera.IsDetecting = false;
        _camera.IsTorchOn = false;
        _focusTimer?.Stop();
        base.OnDisappearing();
    }

    /// <summary>A handheld barcode scanner (keyboard mode) read a code: the same as the camera reading it.</summary>
    private void OnScanner(string text)
    {
        _camera.IsDetecting = false;
        if (Link.IsActive) LinkLog.Add($"Barcode scanner read a code ({text.Length} characters).");
        Show(text);
    }

    private bool OnShortcut(string cmd)
    {
        if (cmd != Shortcuts.Close) return false;
        _ = CloseAsync();
        return true;
    }

    private async Task CloseAsync()
    {
        _camera.IsDetecting = false;
        await Navigation.PopModalAsync(animated: false);
    }

    private readonly Slider _zoom;
    private readonly Grid _zoomRow;
    private readonly VerticalStackLayout _footer;
    private Microsoft.Maui.Dispatching.IDispatcherTimer? _focusTimer;

    private static View Labeled(string label, View v) =>
        new VerticalStackLayout { Spacing = 0, Children = { Theme.Secondary(label), v } };

    /// <summary>
    /// The CameraX camera behind ZXing's view. ZXing.Net.Maui's own AutoFocus/Focus do nothing on Android (0.6.0),
    /// so LabelForge drives focus and zoom through CameraX directly.
    /// </summary>
    private AndroidX.Camera.Core.ICamera? CameraX()
    {
        try
        {
            var handler = _camera.Handler;
            var manager = handler?.GetType().GetField("cameraManager", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(handler);
            return manager?.GetType().GetField("_camera", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(manager)
                as AndroidX.Camera.Core.ICamera;
        }
        catch { return null; }
    }

    private void SetZoom(float linear)
    {
        try { CameraX()?.CameraControl.SetLinearZoom(Math.Clamp(linear, 0f, 1f)); } catch { /* camera not ready */ }
    }

    /// <summary>Focuses (and meters) at a point of the picture, 0–1 across and down; stays until the next call.</summary>
    private void FocusAt(float x, float y)
    {
        try
        {
            if (CameraX() is not { } cam) return;
            using var factory = new AndroidX.Camera.Core.SurfaceOrientedMeteringPointFactory(1f, 1f);
            using var point = factory.CreatePoint(x, y, 0.15f);
            using var builder = new AndroidX.Camera.Core.FocusMeteringAction.Builder(point, AndroidX.Camera.Core.FocusMeteringAction.FlagAf);
            builder.DisableAutoCancel();
            using var action = builder.Build();
            cam.CameraControl.StartFocusAndMetering(action);
        }
        catch { /* camera not ready, or no autofocus */ }
    }

    /// <summary>While scanning: apply the zoom once the camera is up, then refocus on the frame every 2.5 s.</summary>
    private void StartFocusLoop()
    {
        _focusTimer?.Stop();
        var zoomApplied = false;
        _focusTimer = Dispatcher.CreateTimer();
        _focusTimer.Interval = TimeSpan.FromMilliseconds(2500);
        _focusTimer.Tick += (_, _) =>
        {
            if (!_camera.IsDetecting) return;
            if (!zoomApplied && CameraX() is not null) { SetZoom((float)_zoom.Value); zoomApplied = true; }
            FocusAt(0.5f, 0.5f);
        };
        _focusTimer.Start();
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(800), () => { SetZoom((float)_zoom.Value); FocusAt(0.5f, 0.5f); });
    }

    /// <summary>Takes a photo with the phone's camera app (sharp close-ups) and reads the QR code in it.</summary>
    private async Task ScanFromPhotoAsync()
    {
        try
        {
            if (!MediaPicker.Default.IsCaptureSupported) { _hint.Text = "This phone has no camera app LabelForge can use."; return; }
            _camera.IsDetecting = false;
            var file = await MediaPicker.Default.CapturePhotoAsync();
            if (file is null) { StartScanning(); return; }
            _hint.Text = "Reading the photo…";
            string? text;
            await using (var stream = await file.OpenReadAsync())
                text = await Task.Run(() => DecodeQr(stream));
            if (text is null)
            {
                _hint.Text = "No QR code found in the photo. Fill more of the picture with the code, keep it sharp, and try again.";
                StartScanning();
                return;
            }
            _hint.Text = "Read from a photo.";
            Interlocked.Exchange(ref _handling, 1);
            _cameraBox.IsVisible = false;
            Show(text);
        }
        catch (Exception ex)
        {
            _hint.Text = "Couldn't use the camera app: " + ex.Message;
            StartScanning();
        }
    }

    /// <summary>The first QR code in an image, or null. Large photos are scaled down to 2400 px first (faster, still sharp).</summary>
    private static string? DecodeQr(Stream stream)
    {
        using var original = SkiaSharp.SKBitmap.Decode(stream);
        if (original is null) return null;
        var scale = Math.Min(1.0, 2400.0 / Math.Max(original.Width, original.Height));
        using var bmp = scale < 1
            ? original.Resize(new SkiaSharp.SKImageInfo((int)(original.Width * scale), (int)(original.Height * scale), SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear))
            : original.Copy(SkiaSharp.SKColorType.Rgba8888);
        if (bmp is null) return null;
        var source = new ZXing.RGBLuminanceSource(bmp.Bytes, bmp.Width, bmp.Height, ZXing.RGBLuminanceSource.BitmapFormat.RGBA32);
        var reader = new ZXing.BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = { TryHarder = true, PossibleFormats = new[] { ZXing.BarcodeFormat.QR_CODE } },
        };
        return reader.Decode(source)?.Text;
    }

    private int _handling; // 1 while a detected code is being shown

    private void StartScanning()
    {
        Interlocked.Exchange(ref _handling, 0);
        _result.Clear();
        UpdateBasket();
        _cameraBox.IsVisible = true;
        _footer.IsVisible = _zoomRow.IsVisible = true;
        _again.IsVisible = _copy.IsVisible = false;
        _again.Text = "Scan another";
        _copy.Text = "Copy text";
        _camera.IsDetecting = true;
        StartFocusLoop();
    }

    private void OnDetected(object? sender, BarcodeDetectionEventArgs e)
    {
        // Runs on the camera's thread: take the first code only, and touch the screen only on the main thread.
        var text = e.Results?.FirstOrDefault()?.Value;
        if (string.IsNullOrEmpty(text) || Interlocked.Exchange(ref _handling, 1) == 1) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _camera.IsDetecting = false; // one code at a time
            try { HapticFeedback.Default.Perform(HapticFeedbackType.Click); } catch { /* no vibration motor */ }
            Show(text);
        });
    }

    // ------------------------------------------------ lablink

    /// <summary>The link card above the camera: what the link is doing, and a way to end it.</summary>
    private void UpdateLink()
    {
        _title.Text = Link.IsActive && Link.App.Length > 0 ? $"Scan a label for {Link.App}" : "Scan a label";
        if (Link.Phase == LinkPhase.None && Link.Status.Length == 0) { _linkHost.Content = null; return; }
        var (icon, color) = Link.Phase switch
        {
            LinkPhase.Connected or LinkPhase.Sending => (Theme.Icons.Link, Theme.Primary),
            LinkPhase.Waiting => (Theme.Icons.Bluetooth, Theme.OnSurfaceVariant),
            _ => (Theme.Icons.LinkOff, Theme.OnSurfaceVariant),
        };
        var head = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        head.Add(new Label { Text = icon, FontFamily = Theme.IconFont, FontSize = 20, VerticalOptions = LayoutOptions.Center }.Fg(color), 0, 0);
        var lines = new VerticalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center };
        lines.Add(new Label { Text = Link.Status, FontSize = 14, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface));
        _linkClock = null;
        if (Link.IsActive)
        {
            _linkClock = Theme.Secondary("", 12);
            lines.Add(_linkClock);
            UpdateLinkClock();
        }
        head.Add(lines, 1, 0);
        var buttons = new HorizontalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center };
        var log = Theme.TextButton("Log", null);
        log.Clicked += async (_, _) => await Navigation.PushModalAsync(new LinkLogPage(), animated: false);
        buttons.Add(log);
        var end = Theme.TextButton(Link.IsActive ? "Unlink" : "OK", null);
        end.Clicked += (_, _) => { if (Link.IsActive) Link.Close(); else { Link.Close(); _linkHost.Content = null; } };
        buttons.Add(end);
        head.Add(buttons, 2, 0);
        _linkHost.Content = new Border { Padding = new Thickness(12, 6), StrokeThickness = 1, Content = head }
            .WithStroke(Link.Phase is LinkPhase.Connected or LinkPhase.Sending ? Theme.Primary : Theme.OutlineVariant);
    }

    private Label? _linkClock;

    /// <summary>The card's second line, every second: how long the link has been waiting or open, and what Bluetooth
    /// sees, so a link that never connects is plain to see instead of looking like a hang.</summary>
    private void UpdateLinkClock()
    {
        if (_linkClock is null || !Link.IsActive) return;
        var now = DateTimeOffset.Now;
        static string Span(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        var left = Link.Expires - now;
        var code = left > TimeSpan.Zero ? $"code valid {Span(left)} more" : "code expired";
        if (Link.Phase == LinkPhase.Waiting)
        {
            var bt = Link.BluetoothConnections.Count == 0
                ? $"nothing has connected over Bluetooth yet: start the link on {Link.App} if it isn't searching"
                : "Bluetooth connections: " + string.Join("; ", Link.BluetoothConnections) + " (the desktop is checking the code)";
            _linkClock.Text = $"Waiting {Span(now - Link.StartedAt)} · {bt} · {code}.";
        }
        else
        {
            var open = Link.ConnectedAt is { } c ? Span(now - c) : "";
            _linkClock.Text = $"Linked {open} · sent {Link.Sent} · {code}. Scan a slide's label, then \"Send to {Link.App}\". The link closes after a minute without messages.";
        }
    }

    /// <summary>A desktop program's lablink code was scanned: link to it, then go on scanning labels.</summary>
    private async Task StartLinkAsync(string code)
    {
        if (Link.IsCurrentCode(code))
        {
            // The camera still sees the desktop's code: keep the link, and look again in a moment (pointing at a label).
            await Link.StartAsync(code); // only logs it
            _hint.Text = $"Already linking to {Link.App}. Point the camera at a slide's label.";
            await Task.Delay(1500);
            StartScanning();
            return;
        }
        var problem = await Link.StartAsync(code);
        UpdateLink();
        if (problem is not null) await DisplayAlertAsync("Couldn't link", problem, "OK");
        else _hint.Text = $"Desktop code read. Now point the camera at a slide's label.";
        await Task.Delay(1500); // time to move the camera off the desktop's screen
        StartScanning();
    }

    /// <summary>Under a scanned label's details while linked: send them to the desktop program.</summary>
    private View SendPanel(QrData data, LabelSchema? schema)
    {
        var lib = _conditions.Library;
        LinkLog.Add($"Label scanned (template {data.TemplateId}, {data.Entries.Count} details) while the link is {Link.Phase.ToString().ToLowerInvariant()}.");
        // labtrack's own record of this thing, kept since the labels were made. The slide's QR code holds its code
        // and the details someone needs at the microscope; the record itself travels this way, so what the desktop
        // gets is what labtrack wrote rather than what fitted on a label.
        var code = data.Entries.FirstOrDefault(e => string.Equals(e.Key, "code", StringComparison.OrdinalIgnoreCase)).Value ?? "";
        var record = code.Length > 0 ? _findLabItem?.Invoke(code) : null;
        if (record is not null && LinkFields.DocumentKindOf(Link.Kinds) is { } takes)
            LinkLog.Add($"{Link.App} takes \"{takes}\", and labtrack's record of {code} is here: sending that instead of the label's details.");
        else if (record is not null)
            LinkLog.Add($"labtrack's record of {code} is here, but {Link.App} takes no labdomain document: sending the label's details.");
        var send = Theme.FilledButton($"Send to {Link.App}", Theme.Icons.Send);
        send.HorizontalOptions = LayoutOptions.Start;
        var outcome = new Label { FontSize = 14, LineBreakMode = LineBreakMode.WordWrap, IsVisible = false };
        var yaml = new Label { FontFamily = "monospace", FontSize = 12, LineBreakMode = LineBreakMode.WordWrap, IsVisible = false }.Fg(Theme.OnSurface);
        var showYaml = Theme.TextButton("Show the message (YAML)", Theme.Icons.Code);
        showYaml.HorizontalOptions = LayoutOptions.Start;
        showYaml.Clicked += (_, _) =>
        {
            yaml.IsVisible = !yaml.IsVisible;
            if (yaml.IsVisible) yaml.Text = Link.Message(data, schema, lib, record);
            showYaml.Text = yaml.IsVisible ? "Hide the message" : "Show the message (YAML)";
        };
        void Refresh()
        {
            send.IsEnabled = Link.CanSend;
            if (Link.Phase == LinkPhase.Waiting) send.Text = $"Waiting for {Link.App} to connect…";
            else if (Link.Phase == LinkPhase.Connected) send.Text = $"Send to {Link.App}";
        }
        Refresh();
        Link.Changed += Refresh;
        send.Unloaded += (_, _) => Link.Changed -= Refresh;
        send.Clicked += async (_, _) =>
        {
            send.IsEnabled = false;
            send.Text = "Sending…";
            var (accepted, note) = await Link.SendAsync(data, schema, lib, record);
            outcome.IsVisible = true;
            outcome.Text = (accepted ? "✓ " + Link.App + " accepted it" : "✗ Not accepted") + (note.Length > 0 ? ": " + note : ".");
            outcome.Fg(accepted ? Theme.Primary : Theme.Error);
            if (accepted)
            {
                send.IsVisible = false;
                _again.Text = "Scan the next label";
            }
            else Refresh();
        };
        return Theme.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Theme.Secondary($"Linked to {Link.App}: sends these details as \"{Link.Kind}\", each with what it means."),
                send, outcome, showYaml, yaml,
            },
        });
    }

    /// <summary>
    /// A labdomain code: slides or tubes to print labels for. A long list comes as several codes; they are gathered here, in
    /// any order, and then opened together.
    /// </summary>
    private async Task ReadJobAsync(string text)
    {
        LabDomain.Doc? job;
        try
        {
            var doc = LabDomain.Doc.Read(text);
            if (doc.Kind != LabDomain.Doc.Labels)
            {
                await DisplayAlertAsync("Nothing to print", $"This code from {doc.From ?? "another program"} asks for \"{doc.Kind}\", which LabelForge doesn't do.", "OK");
                StartScanning();
                return;
            }
            job = _parts.Add(doc);
        }
        catch (LabDomain.LabDomainException e)
        {
            await DisplayAlertAsync("Couldn't read the code", e.Message, "OK");
            StartScanning();
            return;
        }
        if (job is null)
        {
            _hint.Text = $"Code read: {_parts.Have} of {_parts.Of}. Show the next one on the other screen and point the camera at it.";
            await Task.Delay(1200); // time to go to the next code
            StartScanning();
            return;
        }
        Add(job.Items, job.Name is { Length: > 0 } name ? name : job.From ?? "labtrack");
        await Task.Delay(900); // time to show the next code
        StartScanning();
    }

    // ------------------------------------------------ the list to print

    /// <summary>Slides and coverslips go on one kind of label, tubes and blocks on another: one list holds one of them.</summary>
    private static bool Flat(LabDomain.Item item) => item.What is "slide" or "coverslip";

    /// <summary>Adds what was scanned to the list, and says what happened.</summary>
    private void Add(IReadOnlyList<LabDomain.Item> items, string where)
    {
        var (added, again, other) = (0, 0, 0);
        foreach (var item in items)
        {
            if (_basket.Count > 0 && Flat(_basket[0].Item) != Flat(item)) { other++; continue; }
            if (_basket.Any(b => b.Item.Code == item.Code && item.Code is { Length: > 0 }))
            {
                // Scanned twice, or recorded again since: the newer details win, and it is still one label.
                _basket[_basket.FindIndex(b => b.Item.Code == item.Code)] = (item, where);
                again++;
                continue;
            }
            _basket.Add((item, where));
            added++;
        }
        var said = added > 0 ? $"{added} added." : "";
        if (again > 0) said += $" {again} {(again == 1 ? "was" : "were")} in the list already.";
        if (other > 0) said += $" {other} left out: {(Flat(_basket[0].Item) ? "slides and tubes don't go on the same label" : "tubes and slides don't go on the same label")}. Print these first.";
        _hint.Text = said.Trim() + " Scan the next code, or print them.";
        UpdateBasket();
    }

    /// <summary>The card above the camera: what is in the list, and the way to print it.</summary>
    private void UpdateBasket()
    {
        if (_basket.Count == 0) { _basketHost.Content = null; return; }
        var codes = _basket.Select(b => b.Item.Code).Where(c => c is { Length: > 0 }).ToList();
        var shown = codes.Count <= 8 ? string.Join(", ", codes) : string.Join(", ", codes.Take(7)) + $" … {codes[^1]}";
        var what = Flat(_basket[0].Item) ? "slide" : "tube";
        var print = Theme.FilledButton($"Print these {_basket.Count}", Theme.Icons.Print);
        print.Clicked += async (_, _) => await PrintBasketAsync();
        var clear = Theme.TextButton("Clear", Theme.Icons.Close);
        clear.Clicked += (_, _) => { _basket.Clear(); UpdateBasket(); StartScanning(); };
        _basketHost.Content = Theme.Card(new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                new Label { Text = $"{_basket.Count} {what}{(_basket.Count == 1 ? "" : "s")} to print", FontAttributes = FontAttributes.Bold, FontSize = 15 }.Fg(Theme.OnSurface),
                Theme.Secondary(shown),
                Theme.Wrap(print, clear),
            },
        });
    }

    private async Task PrintBasketAsync()
    {
        if (_basket.Count == 0) return;
        var where = _basket.Select(b => b.Where).Distinct().ToList();
        var job = new LabDomain.Doc
        {
            Kind = LabDomain.Doc.Labels,
            From = "LabelForge",
            Name = string.Join(", ", where.Take(3)) + (where.Count > 3 ? ", …" : ""),
            Items = _basket.Select(b => b.Item).ToList(),
        };
        _basket.Clear();
        await CloseAsync();
        _openJob(job);
    }

    /// <summary>
    /// A code on a label that is stuck on already (SL-A0004): what it stands for is looked up in the data repositories
    /// labtrack pushes to, so a new label is printed with what is recorded now (its stains, where it is kept).
    /// </summary>
    private async Task LookUpCodeAsync(string code)
    {
        code = code.Trim();
        if (!_data.Any)
        {
            await DisplayAlertAsync("Nothing to look it up in",
                $"\"{code}\" is the code on a label. To print it again with what is recorded now, add the repository labtrack pushes to: "
                + "Templates → Shared library → Library settings → Data repositories.", "OK");
            StartScanning();
            return;
        }
        _hint.Text = $"Looking up {code} on GitHub…";
        var (found, problems) = await _data.LookUpAsync(code);
        if (found.Count == 0)
        {
            var why = problems.Count > 0 ? "\n\n" + string.Join("\n", problems) : "";
            await DisplayAlertAsync("Not found", $"No sample with the code {code} has been pushed to the repositories this phone knows.{why}", "OK");
            StartScanning();
            return;
        }
        var one = found[0];
        if (found.Count > 1)
        {
            // Two computers gave the same code before they had letters: the study tells them apart.
            var pick = await DisplayActionSheetAsync($"{code} is in {found.Count} studies", "Cancel", null,
                found.Select(f => f.What.Study).ToArray());
            var at = found.FindIndex(f => f.What.Study == pick);
            if (at < 0) { StartScanning(); return; }
            one = found[at];
        }
        Add(new[] { one.What.Item }, one.What.Study);
        StartScanning();
    }

    private void Show(string text)
    {
        // A desktop program's lablink code: link to it instead of showing the text.
        if (LinkService.IsLinkCode(text)) { _ = StartLinkAsync(text); return; }
        // Slides or tubes from another program: open their labels on the Print tab.
        if (LabDomain.Doc.IsCode(text)) { _ = ReadJobAsync(text); return; }
        // The code on a label: look up what it is now, and print it again.
        if (DataRepos.LooksLikeCode(text) && QrData.Parse(text) is null) { _ = LookUpCodeAsync(text); return; }

        _lastText = text;
        _result.Clear();
        _cameraBox.IsVisible = false; // room for the details; "Scan another" brings the camera back
        _footer.IsVisible = false;
        _again.IsVisible = _copy.IsVisible = true;

        // A link QR code: a label page of the active library (or of another library this phone knows, for labels
        // printed before switching) is read here; other web addresses open in the browser.
        if (_github.PageFrom(text) is { } page) { _ = ShowPageAsync(text, page.Repo, page.Page); return; }
        if (Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            var open = Theme.Tonal("Open in the browser", Theme.Icons.OpenInNew);
            open.HorizontalOptions = LayoutOptions.Start;
            open.Clicked += async (_, _) => await Launcher.Default.OpenAsync(uri);
            _result.Add(Theme.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Theme.Secondary("This code is a web address:"),
                    new Label { Text = text, FontSize = 15, LineBreakMode = LineBreakMode.CharacterWrap }.Fg(Theme.OnSurface),
                    open,
                },
            }));
            return;
        }
        ShowDetails(QrData.Parse(text), text);
    }

    private async Task ShowPageAsync(string url, LibraryRepo repo, string page)
    {
        var active = repo.FullName.Equals(_github.Config.StoreRepo, StringComparison.OrdinalIgnoreCase);
        var loading = Theme.Secondary(active ? "Reading the label's page on GitHub…" : $"Reading the label's page in {repo.FullName} on GitHub…");
        _result.Add(loading);
        QrData? data = null;
        string? error = null;
        try { data = await _github.ReadPageAsync(repo, page); }
        catch (Exception ex) { error = ex.Message; }
        if (_lastText != url) return; // scanned something else meanwhile
        _result.Clear();
        if (data is not null) { ShowDetails(data, url); return; }
        var open = Theme.Tonal("Open in the browser", Theme.Icons.OpenInNew);
        open.HorizontalOptions = LayoutOptions.Start;
        open.Clicked += async (_, _) => await Launcher.Default.OpenAsync(new Uri(url));
        _result.Add(Theme.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Theme.Secondary(error is null
                    ? "This label links to a page that isn't in the library (it may have been deleted, or the label was printed with another library)."
                    : "Couldn't read the label's page: " + error),
                new Label { Text = url, FontSize = 15, LineBreakMode = LineBreakMode.CharacterWrap }.Fg(Theme.OnSurface),
                open,
            },
        }));
    }

    private void ShowDetails(QrData? data, string text)
    {
        if (data is null)
        {
            _result.Add(Theme.Card(new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    Theme.Secondary("This code isn't from a LabelForge label. Its text:"),
                    new Label { Text = text, FontSize = 15, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface),
                },
            }));
            return;
        }

        LabelSchema? schema = null;
        try { schema = _templates.Load(data.TemplateId); } catch { /* template not on this phone: use plain names */ }
        var lib = _conditions.Library;
        string Name(string key)
        {
            if (schema?.Fields.FirstOrDefault(f => f.Key == key) is { } f) return f.DisplayLabel;
            if (schema?.Repeat.Counter?.Name == key) return "Number";
            var refDef = schema?.Conditions.FirstOrDefault(c => (c.Key ?? c.Ref) == key);
            if (lib.Find(refDef?.Ref ?? key) is { } def) return def.DisplayName;
            return QrData.Humanize(key);
        }

        var rows = new VerticalStackLayout { Spacing = 10 };
        foreach (var (key, value) in data.Entries)
        {
            rows.Add(new VerticalStackLayout
            {
                Spacing = 0,
                Children =
                {
                    Theme.Secondary(Name(key)),
                    // Several records (e.g. sections) come as "; "-separated parts: one per line reads better.
                    new Label { Text = value.Replace("; ", "\n"), FontSize = 16, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface),
                },
            });
        }
        _result.Add(Theme.Secondary(schema is null ? $"Template: {data.TemplateId} (not on this phone)" : $"Template: {schema.Name}"));
        if (Link.IsActive) _result.Add(SendPanel(data, schema)); // linked: sending comes first, the details below
        _result.Add(Theme.Card(rows));
    }
}
#endif
