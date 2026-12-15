#if ANDROID
using LabelForge.App.Services;
using LabelForge.Core.Jobs;
using LabelForge.Core.Schema;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using ZXing.Net.Maui;
using ZXing.Net.Maui.Controls;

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

    public ScanPage(TemplateRepository templates, ConditionRepository conditions, GitHubLibraryService github)
    {
        _github = github;
        _templates = templates;
        _conditions = conditions;
        this.Bg(Theme.Background);

        _camera = new CameraBarcodeReaderView
        {
            Options = new BarcodeReaderOptions { Formats = BarcodeFormat.QrCode, AutoRotate = true, Multiple = false },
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
        top.Add(new Label { Text = "Scan a label", FontSize = 18, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurface), 1, 0);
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

        _hint = Theme.Secondary("Hold the label 5–15 cm from the camera. Small codes read best with the light on.");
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
            Children = { _hint, _result, Theme.Wrap(_again, _copy) },
        };
        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star) } };
        root.Add(top, 0, 0);
        root.Add(_cameraBox, 0, 1);
        root.Add(new ScrollView { Content = body }, 0, 2);
        Content = root;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        Shortcuts.Handler += OnShortcut;
        var status = await Permissions.CheckStatusAsync<Permissions.Camera>();
        if (status != PermissionStatus.Granted) status = await Permissions.RequestAsync<Permissions.Camera>();
        if (status != PermissionStatus.Granted)
        {
            _cameraBox.IsVisible = false;
            _hint.Text = "LabelForge needs the camera to read QR codes. Allow it in Android Settings → Apps → LabelForge → Permissions, then open Scan again.";
            return;
        }
        StartScanning();
    }

    protected override void OnDisappearing()
    {
        Shortcuts.Handler -= OnShortcut;
        _camera.IsDetecting = false;
        _camera.IsTorchOn = false;
        base.OnDisappearing();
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

    private int _handling; // 1 while a detected code is being shown

    private void StartScanning()
    {
        Interlocked.Exchange(ref _handling, 0);
        _result.Clear();
        _cameraBox.IsVisible = true;
        _again.IsVisible = _copy.IsVisible = false;
        _copy.Text = "Copy text";
        _camera.IsDetecting = true;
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

    private void Show(string text)
    {
        _lastText = text;
        _result.Clear();
        _cameraBox.IsVisible = false; // room for the details; "Scan another" brings the camera back
        _again.IsVisible = _copy.IsVisible = true;

        // A link QR code: one of this library's label pages is read here; other web addresses open in the browser.
        if (_github.PageNameFrom(text) is { } pageId) { _ = ShowPageAsync(text, pageId); return; }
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

    private async Task ShowPageAsync(string url, string id)
    {
        var loading = Theme.Secondary("Reading the label's page on GitHub…");
        _result.Add(loading);
        QrData? data = null;
        string? error = null;
        try { data = await _github.ReadPageAsync(id); }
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
        _result.Add(Theme.Card(rows));
    }
}
#endif
