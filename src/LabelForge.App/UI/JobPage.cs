using Microsoft.Maui.Dispatching;
using System.ComponentModel;
using LabelForge.App.Services;
using LabelForge.Core.Jobs;
using LabelForge.Core.Layout;
using LabelForge.Core.Schema;

namespace LabelForge.App.UI;

/// <summary>
/// Main screen: pick a template, fill in the generated form, watch the live preview, print.
/// On a wide screen (docked monitor) the form and preview sit side by side.
/// </summary>
public sealed class JobPage : ContentPage
{
    private const double PreviewDpi = 200;
    private const int MaxPreviewStrips = 30;

    private readonly TemplateRepository _repo;
    private readonly AppState _state;
    private readonly AppSettings _settings;
    private readonly IPrinterService _printer;
    private readonly ITextMeasurer _measurer;
    private readonly StripRenderer _renderer;

    private readonly Picker _templatePicker = new() { Title = "Template", MinimumWidthRequest = 220 };
    private readonly ContentView _formHost = new();
    private readonly VerticalStackLayout _previewStack = new() { Spacing = 6 };
    private readonly Label _summary = new() { FontAttributes = FontAttributes.Bold };
    private readonly Label _messages = new() { FontSize = 13 };
    private readonly Label _printerLine = new() { FontSize = 12, TextColor = Colors.Gray };
    private readonly Button _printButton = new() { Text = "Print  (Ctrl+P)" };
    private readonly Grid _body = new() { ColumnSpacing = 16, RowSpacing = 8 };
    private readonly ScrollView _formScroll;
    private readonly View _previewPanel;
    private readonly IDispatcherTimer _debounce;

    private List<SchemaStore.Entry> _entries = new();
    private LabelSchema? _schema;
    private DynamicForm? _form;
    private PrintPlan? _plan;
    private bool _wide;
    private bool _busy;
    private bool _suppressPicker;

    public JobPage(TemplateRepository repo, AppState state, AppSettings settings, IPrinterService printer,
                   ITextMeasurer measurer, StripRenderer renderer)
    {
        _repo = repo; _state = state; _settings = settings; _printer = printer; _measurer = measurer; _renderer = renderer;
        Title = "Print";

        var previewButton = new Button { Text = "Preview  (F5)" };
        previewButton.Clicked += (_, _) => Replan();
        var saveButton = new Button { Text = "Save as template  (Ctrl+S)" };
        saveButton.Clicked += async (_, _) => await SaveAsTemplateAsync();
        _printButton.Clicked += async (_, _) => await PrintAsync();
        _templatePicker.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressPicker) return;
            if (_templatePicker.SelectedIndex >= 0 && _templatePicker.SelectedIndex < _entries.Count)
                LoadTemplate(_entries[_templatePicker.SelectedIndex].Id);
        };

        var toolbar = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            Children = { _templatePicker, previewButton, saveButton, _printButton },
        };
        foreach (var child in toolbar.Children.OfType<View>()) child.Margin = new Thickness(0, 0, 8, 4);

        _formScroll = new ScrollView { Content = _formHost };
        _previewPanel = new ScrollView
        {
            Orientation = ScrollOrientation.Both,
            Content = new VerticalStackLayout { Spacing = 6, Children = { _summary, _messages, _previewStack } },
        };

        Content = new Grid
        {
            Padding = new Thickness(12),
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) },
            Children = { toolbar, _printerLine, _body },
        };
        Grid.SetRow(_printerLine, 1);
        Grid.SetRow(_body, 2);
        ArrangeBody(wide: false);

        _debounce = Dispatcher.CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(350);
        _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => Replan();

        _state.TemplatesChanged += () => MainThread.BeginInvokeOnMainThread(ReloadTemplateList);
        _state.TemplateSelected += id => MainThread.BeginInvokeOnMainThread(() => { ReloadTemplateList(); SelectInPicker(id); });
        _printer.PropertyChanged += OnPrinterChanged;

        ReloadTemplateList();
        SelectInPicker(_state.CurrentTemplateId ?? TemplateRepository.BuiltIn[0]);
        UpdatePrinterLine();
    }

    // ---------- layout ----------

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        var wide = width >= 900;
        if (wide != _wide) ArrangeBody(wide);
    }

    private void ArrangeBody(bool wide)
    {
        _wide = wide;
        _body.Children.Clear();
        _body.RowDefinitions.Clear();
        _body.ColumnDefinitions.Clear();
        if (wide)
        {
            _body.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(2, GridUnitType.Star)));
            _body.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(3, GridUnitType.Star)));
            _body.Add(_formScroll, 0, 0);
            _body.Add(_previewPanel, 1, 0);
        }
        else
        {
            _body.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
            _body.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
            _body.Add(_formScroll, 0, 0);
            _body.Add(_previewPanel, 0, 1);
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Shortcuts.Handler += OnShortcut;
        Replan();
    }

    protected override void OnDisappearing()
    {
        Shortcuts.Handler -= OnShortcut;
        base.OnDisappearing();
    }

    private bool OnShortcut(string cmd)
    {
        switch (cmd)
        {
            case Shortcuts.Print: _ = PrintAsync(); return true;
            case Shortcuts.Save: _ = SaveAsTemplateAsync(); return true;
            case Shortcuts.Preview: Replan(); return true;
            default: return false;
        }
    }

    // ---------- templates ----------

    private void ReloadTemplateList()
    {
        // Refresh names without reloading the open template (that would wipe the form).
        var current = _schema?.Id;
        _suppressPicker = true;
        try
        {
            _entries = _repo.List().Where(e => e.LoadError is null).ToList();
            _templatePicker.ItemsSource = _entries.Select(e => e.Name).ToList();
            _templatePicker.SelectedIndex = current is null ? -1 : _entries.FindIndex(e => e.Id == current);
        }
        finally { _suppressPicker = false; }
    }

    private void SelectInPicker(string id)
    {
        var idx = _entries.FindIndex(e => e.Id == id);
        if (idx < 0 && _entries.Count > 0) idx = 0;
        if (idx < 0) return;
        _suppressPicker = true;
        try { _templatePicker.SelectedIndex = idx; }
        finally { _suppressPicker = false; }
        LoadTemplate(_entries[idx].Id);
    }

    private void LoadTemplate(string id)
    {
        try
        {
            _schema = _repo.Load(id);
        }
        catch (Exception ex)
        {
            _messages.Text = $"Couldn't open template '{id}': {ex.Message}";
            return;
        }
        _settings.LastTemplateId = id;
        var values = FieldValues.FromDefaults(_schema, DateTime.Today);
        _form = new DynamicForm(_schema, values);
        _form.Changed += () => { _debounce.Stop(); _debounce.Start(); };
        var header = new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                new Label { Text = _schema.Name, FontSize = 18, FontAttributes = FontAttributes.Bold },
                new Label { Text = _schema.Description ?? "", FontSize = 12, TextColor = Colors.Gray, IsVisible = !string.IsNullOrWhiteSpace(_schema.Description) },
                _form,
            },
        };
        _formHost.Content = header;
        Replan();
    }

    // ---------- plan & preview ----------

    private double TapeWidthFor(LabelSchema s) =>
        s.Label.UsePrinterTapeWidth && _printer.IsConnected && _printer.TapeWidthMm is double w ? w : s.Label.TapeWidthMm;

    private void Replan()
    {
        _plan = null;
        _previewStack.Children.Clear();
        if (_schema is null || _form is null) { _summary.Text = "No template selected."; UpdatePrintButton(); return; }

        var expansion = JobExpander.Expand(_schema, _form.Values, DateTime.Today);
        if (!expansion.Ok)
        {
            _summary.Text = "Fix these before printing:";
            _messages.TextColor = Colors.Firebrick;
            _messages.Text = string.Join("\n", expansion.Errors.Select(e => "• " + e));
            UpdatePrintButton();
            return;
        }

        var tapeW = TapeWidthFor(_schema);
        _plan = PrintPlanner.Build(_schema, expansion.Labels, _form.Values, tapeW, _measurer, _settings.LeaderMm);

        var notes = new List<string>();
        notes.AddRange(expansion.Warnings);
        if (_printer.IsConnected && _printer.TapeWidthMm is double pw && Math.Abs(pw - _schema.Label.TapeWidthMm) > 1)
            notes.Add($"Template is designed for {_schema.Label.TapeWidthMm:0.##} mm tape; the printer has {pw:0.##} mm loaded.");
        if (_printer.IsDieCut == true)
            notes.Add("The printer has die-cut labels loaded. This app sizes continuous tape; die-cut labels keep their own length.");
        notes.AddRange(_plan.Warnings.Distinct().Take(8));
        if (_plan.Warnings.Count > 8) notes.Add($"…and {_plan.Warnings.Count - 8} more warnings.");
        _messages.TextColor = notes.Count > 0 ? Colors.DarkOrange : Colors.Gray;
        _messages.Text = string.Join("\n", notes.Select(n => "• " + n));

        var est = _plan.EstimatedTapeMm(_settings.LeaderMm);
        var naive = _plan.NaiveTapeMm(_settings.DefaultAppLabelMm, _settings.LeaderMm);
        var saved = naive > 0 ? (1 - est / naive) * 100 : 0;
        _summary.Text =
            $"{_plan.Labels.Count} label{S(_plan.Labels.Count)} · {_plan.Strips.Count} strip{S(_plan.Strips.Count)} · " +
            $"{_plan.PrintedLengthMm / 10:0.0} cm printed · ≈{est / 10:0.0} cm of tape with lead-in" +
            (saved > 1 ? $" ({saved:0}% less than one {_settings.DefaultAppLabelMm:0.#} mm label per job)" : "");

        foreach (var (strip, i) in _plan.Strips.Take(MaxPreviewStrips).Select((s, i) => (s, i)))
        {
            using var bmp = _renderer.Render(strip, PreviewDpi, showLabelOutlines: true);
            var png = StripRenderer.ToPng(bmp);
            _previewStack.Add(new Label
            {
                Text = $"Strip {i + 1}: {strip.Labels.Count} label{S(strip.Labels.Count)}, {strip.LengthMm:0.#} mm",
                FontSize = 12, TextColor = Colors.Gray,
            });
            _previewStack.Add(new Border
            {
                Stroke = Colors.LightGray,
                HorizontalOptions = LayoutOptions.Start,
                Content = new Image
                {
                    Source = ImageSource.FromStream(() => new MemoryStream(png)),
                    // Show at roughly real size × 2 on a ~160 dpi screen.
                    WidthRequest = strip.LengthMm * 6.3,
                    HeightRequest = strip.WidthMm * 6.3,
                    Aspect = Aspect.Fill,
                },
            });
        }
        if (_plan.Strips.Count > MaxPreviewStrips)
            _previewStack.Add(new Label { Text = $"…{_plan.Strips.Count - MaxPreviewStrips} more strips not shown." });

        UpdatePrintButton();
    }

    private static string S(int n) => n == 1 ? "" : "s";

    private void UpdatePrintButton() => _printButton.IsEnabled = !_busy && _plan is not null && _plan.Strips.Count > 0;

    private void OnPrinterChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdatePrinterLine();
        if (e.PropertyName is "" or nameof(IPrinterService.TapeWidthMm) or nameof(IPrinterService.IsConnected)) Replan();
    }

    private void UpdatePrinterLine() => _printerLine.Text = _printer.StatusText;

    // ---------- actions ----------

    private async Task PrintAsync()
    {
        if (_busy) return;
        if (_plan is null) { Replan(); if (_plan is null) return; }
        if (!_printer.IsConnected)
        {
            if (!await DisplayAlert("No printer", "No printer is connected. Reconnect to the last printer?", "Reconnect", "Cancel")) return;
            if (!await _printer.ReconnectLastAsync()) { await DisplayAlert("No printer", _printer.StatusText, "OK"); return; }
            Replan();
            if (_plan is null) return;
        }

        var est = _plan.EstimatedTapeMm(_settings.LeaderMm);
        var first = _plan.Labels.First().Ops.OfType<TextOp>().FirstOrDefault()?.Text ?? "";
        var last = _plan.Labels.Last().Ops.OfType<TextOp>().FirstOrDefault()?.Text ?? "";
        var ok = await DisplayAlert("Print?",
            $"{_plan.Labels.Count} label{S(_plan.Labels.Count)} from \"{first}\" to \"{last}\".\n" +
            $"About {est / 10:0.0} cm of {_plan.TapeWidthMm:0.##} mm tape, in {_plan.JobGroups().Count} job{S(_plan.JobGroups().Count)}.",
            "Print", "Cancel");
        if (!ok) return;

        _busy = true; UpdatePrintButton();
        var progress = new Progress<string>(m => _printerLine.Text = m);
        var result = await _printer.PrintAsync(_plan, progress);
        _busy = false; UpdatePrintButton();
        UpdatePrinterLine();
        if (!result.Success) await DisplayAlert("Print failed", result.Message, "OK");
        else _printerLine.Text = result.Message;
    }

    /// <summary>Saves the current form values as the defaults of a new template, e.g. "Tubes – mutant screen".</summary>
    private async Task SaveAsTemplateAsync()
    {
        if (_schema is null || _form is null) return;
        var name = await DisplayPromptAsync("Save as template",
            "Name for the new template. It keeps this layout and uses the values you entered as defaults.",
            "Save", "Cancel", initialValue: _schema.Name + " (copy)");
        if (string.IsNullOrWhiteSpace(name)) return;

        var copy = SchemaJson.Clone(_schema);
        copy.Name = name.Trim();
        copy.Id = _repo.Store.UniqueId(name);
        foreach (var f in copy.Fields) f.Default = FieldValues.ToDefaultNode(f, _form.Values[f.Key]);

        var result = _repo.Save(copy);
        if (!result.IsValid) { await DisplayAlert("Couldn't save", result.ToString(), "OK"); return; }
        _state.NotifyTemplatesChanged();
        _state.SelectTemplate(copy.Id);
    }
}
