using Microsoft.Maui.Dispatching;
using System.ComponentModel;
using LabelForge.App.Services;
using LabelForge.Core.Conditions;
using LabelForge.Core.Jobs;
using LabelForge.Core.Layout;
using LabelForge.Core.Schema;

namespace LabelForge.App.UI;

/// <summary>
/// Print screen.
///   Top bar     – template picker, save-as-template.
///   Left        – "Label details" (template fields) and one card per condition, plus "Add condition".
///   Right       – live preview with counts, tape estimate, and any problems.
///   Bottom bar  – printer status and the single primary action, "Print N labels".
/// Wide screens (≥ 900) show left and right side by side; narrow screens stack them in one scroll.
/// </summary>
public sealed class JobPage : TabView
{
    private const double PreviewDpi = 200;
    private const int MaxPreviewStrips = 30;

    private readonly TemplateRepository _repo;
    private readonly ConditionRepository _conditions;
    private readonly AppState _state;
    private readonly AppSettings _settings;
    private readonly IPrinterService _printer;
    private readonly ITextMeasurer _measurer;
    private readonly StripRenderer _renderer;

    // top bar
    private readonly Picker _templatePicker = new() { Title = "Choose a template", MinimumWidthRequest = 260 };
    // left column
    private readonly VerticalStackLayout _left = new() { Spacing = 16, Padding = new Thickness(0, 0, Theme.ScrollGutter, 24) };
    private readonly VerticalStackLayout _detailsHost = new();
    private readonly VerticalStackLayout _conditionsHost = new() { Spacing = 12 };
    private readonly Label _templateInfo = Theme.Secondary("");
    private readonly VerticalStackLayout _onLabelHost = new() { Spacing = 4 };
    private readonly Border _onLabelCard;
    // right column
    private readonly VerticalStackLayout _right = new() { Spacing = 12, Padding = new Thickness(0, 0, Theme.ScrollGutter, 24) };
    private readonly FlexLayout _stats = Theme.Wrap();
    private readonly Border _errorBox;
    private readonly VerticalStackLayout _errorLines;
    private readonly Border _warningBox;
    private readonly VerticalStackLayout _warningLines;
    private readonly VerticalStackLayout _strips = new() { Spacing = 8 };
    // bottom bar
    private readonly Label _status = Theme.Secondary("");
    private readonly Button _printButton = Theme.FilledButton("Print", Theme.Icons.Print);

    private readonly Grid _body = new() { ColumnSpacing = 24 };
    private readonly Grid _topBar = new() { ColumnSpacing = 12, RowSpacing = 6 };
    private readonly Label _pageTitle = Theme.Title("Print labels");
    private readonly Label _templateCaption = new Label { Text = "Template", VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurfaceVariant);
    private readonly Button _saveWide = Theme.Outlined("Save as template", Theme.Icons.Save);
    private readonly Button _saveIcon = Theme.Icon(Theme.Icons.Save, "Save as template (Ctrl+S)");
    private bool? _compactTop;
    // label length
    private readonly VerticalStackLayout _lengthHost = new() { Spacing = 4 };
    private readonly ScrollView _leftScroll = new();
    private readonly ScrollView _rightScroll = new();
    private readonly ScrollView _singleScroll = new();
    private readonly VerticalStackLayout _singleStack = new() { Spacing = 16 };
    private readonly IDispatcherTimer _debounce;

    private List<SchemaStore.Entry> _entries = new();
    private LabelSchema? _schema;
    private FieldValues? _values;
    private DynamicForm? _form;
    private readonly List<ConditionSection> _sections = new();
    private PrintPlan? _plan;
    private bool? _wide;
    private bool _busy;
    private bool _suppressPicker;

    public JobPage(TemplateRepository repo, ConditionRepository conditions, AppState state, AppSettings settings,
                   IPrinterService printer, ITextMeasurer measurer, StripRenderer renderer)
    {
        _repo = repo; _conditions = conditions; _state = state; _settings = settings;
        _printer = printer; _measurer = measurer; _renderer = renderer;
        Title = "Print";
        this.Bg(Theme.Background);

        _errorBox = Theme.Notice(error: true, out _errorLines);
        _warningBox = Theme.Notice(error: false, out _warningLines);

        // ----- top bar
        SemanticProperties.SetDescription(_templatePicker, "Template");
        _templatePicker.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressPicker) return;
            if (_templatePicker.SelectedIndex >= 0 && _templatePicker.SelectedIndex < _entries.Count)
                LoadTemplate(_entries[_templatePicker.SelectedIndex].Id);
        };
        _saveWide.Clicked += async (_, _) => await SaveAsTemplateAsync();
        _saveIcon.Clicked += async (_, _) => await SaveAsTemplateAsync();
        ToolTipProperties.SetText(_saveWide, "Keep this layout with the values you entered (Ctrl+S)");
        _topBar.Padding = new Thickness(16, 10);
        _topBar.Bg(Theme.Surface);
        ArrangeTopBar(compact: true);
        var topBar = _topBar;

        // ----- left: details + conditions
        var addCondition = Theme.Outlined("Add condition", Theme.Icons.Add);
        addCondition.Clicked += async (_, _) => await AddConditionAsync();
        _left.Add(Theme.Card(new VerticalStackLayout
        {
            Spacing = 12,
            Children = { Theme.SectionTitle("Label details"), _templateInfo, _detailsHost },
        }));
        _onLabelCard = Theme.Card(new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                Theme.SectionTitle("On the label"),
                _lengthHost,
                Theme.Secondary("Choose what's printed. Lines you switch off are still saved in the QR code when it's on."),
                _onLabelHost,
            },
        });
        _left.Add(_onLabelCard);
        _left.Add(new Grid
        {
            ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
            Children = { Theme.SectionTitle("Conditions") },
        });
        ((Grid)_left.Children[^1]).Add(addCondition, 1, 0);
        _left.Add(Theme.Secondary("Each value of a set condition gets its own labels; sets multiply (e.g. 2 genotypes × 4 timepoints = 8 labels)."));
        _left.Add(_conditionsHost);

        // ----- right: preview
        var refresh = Theme.Icon(Theme.Icons.Refresh, "Refresh preview (F5)");
        refresh.Clicked += (_, _) => Replan();
        var previewHeader = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        previewHeader.Add(Theme.SectionTitle("Preview"), 0, 0);
        previewHeader.Add(refresh, 1, 0);
        _right.Add(Theme.Card(new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                previewHeader, _stats, _errorBox, _warningBox,
                new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _strips, Padding = new Thickness(0, 0, 0, Theme.ScrollGutter) },
                Theme.Secondary("Blue outlines show each label. Black ticks are scissor marks; the printer cuts at the ends of each strip."),
            },
        }));

        // ----- bottom bar
        _printButton.Clicked += async (_, _) => await PrintAsync();
        ToolTipProperties.SetText(_printButton, "Print (Ctrl+P)");
        var bottom = new Grid
        {
            ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
            ColumnSpacing = 16, Padding = new Thickness(20, 10),
        }.Bg(Theme.Surface);
        bottom.Add(_status, 0, 0);
        _status.VerticalOptions = LayoutOptions.Center;
        bottom.Add(_printButton, 1, 0);

        var divider1 = new BoxView { HeightRequest = 1 }.Bg(Theme.OutlineVariant);
        var divider2 = new BoxView { HeightRequest = 1 }.Bg(Theme.OutlineVariant);
        _body.Padding = new Thickness(20, 16, 20, 0);
        var root = new Grid
        {
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) },
        };
        root.Add(topBar, 0, 0);
        root.Add(divider1, 0, 1);
        root.Add(_body, 0, 2);
        root.Add(divider2, 0, 3);
        root.Add(bottom, 0, 4);
        Content = root;
        ArrangeBody(wide: false);

        _debounce = Dispatcher.CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(300);
        _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => Replan();

        _state.TemplatesChanged += () => MainThread.BeginInvokeOnMainThread(ReloadTemplateList);
        _state.TemplateSelected += id => MainThread.BeginInvokeOnMainThread(() => { ReloadTemplateList(); SelectInPicker(id); });
        _conditions.Changed += () => MainThread.BeginInvokeOnMainThread(() => { if (_schema is not null) LoadTemplate(_schema.Id, keepValues: true); });
        _printer.PropertyChanged += OnPrinterChanged;

        ReloadTemplateList();
        SelectInPicker(_state.CurrentTemplateId ?? TemplateRepository.BuiltIn[0]);
        UpdateStatus();
    }

    // ================================================================ layout

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        var wide = width >= 900;
        if (wide != _wide) ArrangeBody(wide);
        var compact = width < 700;
        if (compact != _compactTop) ArrangeTopBar(compact);
    }

    /// <summary>Wide: title · template picker · "Save as template". Narrow (phone upright): title + save icon, picker below at full width.</summary>
    private void ArrangeTopBar(bool compact)
    {
        _compactTop = compact;
        _topBar.Children.Clear();
        _topBar.RowDefinitions.Clear();
        _topBar.ColumnDefinitions.Clear();
        if (compact)
        {
            _topBar.ColumnDefinitions.Add(new(GridLength.Star));
            _topBar.ColumnDefinitions.Add(new(GridLength.Auto));
            _topBar.RowDefinitions.Add(new(GridLength.Auto));
            _topBar.RowDefinitions.Add(new(GridLength.Auto));
            _templatePicker.MinimumWidthRequest = 0;
            _templatePicker.HorizontalOptions = LayoutOptions.Fill;
            _pageTitle.VerticalOptions = LayoutOptions.Center;
            _topBar.Add(_pageTitle, 0, 0);
            _topBar.Add(_saveIcon, 1, 0);
            _topBar.Add(_templatePicker, 0, 1);
            Grid.SetColumnSpan(_templatePicker, 2);
        }
        else
        {
            _topBar.ColumnDefinitions.Add(new(GridLength.Auto));
            _topBar.ColumnDefinitions.Add(new(GridLength.Auto));
            _topBar.ColumnDefinitions.Add(new(GridLength.Star));
            _topBar.ColumnDefinitions.Add(new(GridLength.Auto));
            _templatePicker.MinimumWidthRequest = 260;
            _templatePicker.HorizontalOptions = LayoutOptions.Start;
            Grid.SetColumnSpan(_templatePicker, 1);
            _topBar.Add(_pageTitle, 0, 0);
            _topBar.Add(_templateCaption, 1, 0);
            _topBar.Add(_templatePicker, 2, 0);
            _topBar.Add(_saveWide, 3, 0);
        }
    }

    private void ArrangeBody(bool wide)
    {
        _wide = wide;
        // Detach both panels from wherever they are before re-parenting them (WinUI throws on a second parent).
        _leftScroll.Content = null; _rightScroll.Content = null; _singleScroll.Content = null;
        _singleStack.Children.Clear();
        _body.Children.Clear();
        _body.ColumnDefinitions.Clear();
        if (wide)
        {
            _body.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(5, GridUnitType.Star)));
            _body.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(6, GridUnitType.Star)));
            _leftScroll.Content = _left;
            _rightScroll.Content = _right;
            _body.Add(_leftScroll, 0, 0);
            _body.Add(_rightScroll, 1, 0);
        }
        else
        {
            _singleStack.Children.Add(_left);
            _singleStack.Children.Add(_right);
            _singleScroll.Content = _singleStack;
            _body.Add(_singleScroll, 0, 0);
        }
    }

    public override void OnShown()
    {
        Shortcuts.Handler += OnShortcut;
        Replan();
    }

    public override void OnHidden() => Shortcuts.Handler -= OnShortcut;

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

    // ============================================================= templates

    private void ReloadTemplateList()
    {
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

    private void LoadTemplate(string id, bool keepValues = false)
    {
        try { _schema = _repo.Load(id); }
        catch (Exception ex)
        {
            ShowProblems(new[] { $"Couldn't open template '{id}': {ex.Message}" }, Array.Empty<string>());
            return;
        }
        _settings.LastTemplateId = id;
        var library = _conditions.Library;
        if (!keepValues || _values is null) _values = FieldValues.FromDefaults(_schema, library, DateTime.Today);

        var g = _schema.Label;
        var length = g.LengthMode == "fixed" ? $"{g.FixedLengthMm:0.#} mm long" : $"{g.MinLengthMm:0.#}–{g.MaxLengthMm:0.#} mm long, as short as the text allows";
        _templateInfo.Text = (string.IsNullOrWhiteSpace(_schema.Description) ? "" : _schema.Description + "\n") +
                             $"{g.TapeWidthMm:0.##} mm tape · {length}";

        ApplyRememberedLength();
        _form = new DynamicForm(_schema, _values, skipKeys: _schema.Qr?.ShowIf is { } qk ? new[] { qk } : null);
        _form.Changed += QueueReplan;
        _detailsHost.Children.Clear();
        if (_schema.Fields.Count > 0) _detailsHost.Add(_form);
        else _detailsHost.Add(Theme.Secondary("This template has no other inputs."));

        BuildConditionSections();
        BuildOnLabel();
        Replan();
    }

    /// <summary>Switches for toggleable lines and the QR code.</summary>
    private void BuildOnLabel()
    {
        _onLabelHost.Children.Clear();
        if (_schema is null || _values is null) return;
        for (var i = 0; i < _schema.Lines.Count; i++)
        {
            var line = _schema.Lines[i];
            if (!line.Toggle) continue;
            var id = FieldValues.LineId(_schema, i);
            _onLabelHost.Add(SwitchRow(line.Label ?? line.Text, !_values.HiddenLines.Contains(id), on =>
            {
                if (on) _values.HiddenLines.Remove(id); else _values.HiddenLines.Add(id);
                QueueReplan();
            }));
        }
        if (_schema.Qr?.ShowIf is { } qrKey && _schema.Fields.FirstOrDefault(f => f.Key == qrKey) is { } qrField)
        {
            var note = _schema.Qr.Content == "all" ? " (all details)" : "";
            _onLabelHost.Add(SwitchRow(qrField.DisplayLabel + note, _values[qrKey] is true, on => { _values[qrKey] = on; QueueReplan(); }));
        }
        _onLabelCard.IsVisible = true; // the length control is always there
        BuildLengthControl();
    }

    private string LengthPrefKey => $"maxlen:{_schema?.Id}";

    /// <summary>Applies a length remembered for this template (set with the control below) to the loaded template.</summary>
    private void ApplyRememberedLength()
    {
        if (_schema is null) return;
        var saved = Preferences.Get(LengthPrefKey, -1.0);
        if (saved <= 0) return;
        if (_schema.Label.LengthMode == "fixed") _schema.Label.FixedLengthMm = saved;
        else _schema.Label.MaxLengthMm = Math.Max(saved, _schema.Label.MinLengthMm);
    }

    /// <summary>
    /// "Maximum label length" stepper (or "Label length" for fixed-length templates). Labels stay as short as their
    /// text allows; text that doesn't fit is shrunk, down to the template's minimum text size. Remembered per template.
    /// </summary>
    private void BuildLengthControl()
    {
        _lengthHost.Children.Clear();
        if (_schema is null) return;
        var g = _schema.Label;
        var isFixed = g.LengthMode == "fixed";
        double Current() => isFixed ? g.FixedLengthMm : g.MaxLengthMm;
        var min = isFixed ? 5 : Math.Max(5, g.MinLengthMm);
        const double max = 150;

        var entry = new Entry
        {
            Text = Current().ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
            Keyboard = Keyboard.Numeric, HorizontalTextAlignment = TextAlignment.Center, MinimumWidthRequest = 80,
        };
        SemanticProperties.SetDescription(entry, isFixed ? "Label length in millimetres" : "Maximum label length in millimetres");
        void Set(double v)
        {
            v = Math.Clamp(Math.Round(v, 1), min, max);
            if (isFixed) g.FixedLengthMm = v; else g.MaxLengthMm = v;
            Preferences.Set(LengthPrefKey, v);
            QueueReplan();
        }
        entry.TextChanged += (_, a) =>
        {
            if (double.TryParse(a.NewTextValue, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= min && v <= max)
                Set(v);
        };
        var minus = Theme.Icon("\ue15b", "1 mm shorter");
        var plus = Theme.Icon(Theme.Icons.Add, "1 mm longer");
        minus.Clicked += (_, _) => entry.Text = Math.Clamp(Current() - 1, min, max).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        plus.Clicked += (_, _) => entry.Text = Math.Clamp(Current() + 1, min, max).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

        var row = Theme.Wrap(minus, entry, plus, new Label { Text = "mm", VerticalOptions = LayoutOptions.Center, Margin = new Thickness(4, 0, 12, 0) }.Fg(Theme.OnSurfaceVariant));
        var reset = Theme.TextButton("Template default");
        reset.Clicked += (_, _) =>
        {
            Preferences.Remove(LengthPrefKey);
            if (_schema is null) return;
            var original = _repo.Load(_schema.Id).Label;
            entry.Text = (isFixed ? original.FixedLengthMm : original.MaxLengthMm).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            Preferences.Remove(LengthPrefKey);
        };
        row.Children.Add(reset);

        _lengthHost.Add(Theme.FieldLabel(isFixed ? "Label length" : "Maximum label length"));
        _lengthHost.Add(row);
        _lengthHost.Add(Theme.Secondary(isFixed
            ? "Every label is exactly this long."
            : $"Labels are only as long as their text needs ({min:0.#} mm at least), up to this length. Longer text is set smaller."));
    }

    private static Grid SwitchRow(string text, bool on, Action<bool> changed)
    {
        var sw = new Switch { IsToggled = on, VerticalOptions = LayoutOptions.Center };
        sw.SetAppThemeColor(Switch.OnColorProperty, Theme.Primary.L, Theme.Primary.D);
        SemanticProperties.SetDescription(sw, text);
        sw.Toggled += (_, e) => changed(e.Value);
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, MinimumHeightRequest = Theme.Touch };
        var label = Theme.Body(text);
        label.VerticalOptions = LayoutOptions.Center;
        g.Add(label, 0, 0);
        g.Add(sw, 1, 0);
        return g;
    }

    private void BuildConditionSections()
    {
        _sections.Clear();
        _conditionsHost.Children.Clear();
        if (_schema is null || _values is null) return;
        var library = _conditions.Library;

        foreach (var r in _schema.Conditions)
        {
            var key = r.EffectiveKey;
            if (r.Optional && !_values.IsEnabled(key)) continue;
            var def = library.Find(r.Ref);
            if (def is null)
            {
                _conditionsHost.Add(Theme.Card(new VerticalStackLayout
                {
                    Spacing = 6,
                    Children =
                    {
                        Theme.SectionTitle(r.Ref),
                        new Label { Text = $"This template uses the condition '{r.Ref}', which isn't in your condition library. Add it on the Conditions tab or restore the built-ins." }.Fg(Theme.Error),
                    },
                }));
                continue;
            }
            var section = new ConditionSection(def, key, _values, removable: r.Optional, library: library);
            section.Changed += QueueReplan;
            section.RemoveRequested += k =>
            {
                _values.Disabled.Add(k);
                BuildConditionSections();
                Replan();
            };
            _sections.Add(section);
            _conditionsHost.Add(section);
        }
        if (_schema.Conditions.Count == 0)
            _conditionsHost.Add(Theme.Secondary("This template doesn't use any conditions."));
    }

    private async Task AddConditionAsync()
    {
        if (_schema is null || _values is null) return;
        var library = _conditions.Library;
        var available = _schema.Conditions
            .Where(r => r.Optional && !_values.IsEnabled(r.EffectiveKey))
            .Select(r => (Ref: r, Name: library.Find(r.Ref)?.DisplayName ?? r.Ref))
            .ToList();
        if (available.Count == 0)
        {
            await DisplayAlert("Add condition",
                "All of this template's conditions are already in use. To offer more, add them to the template's \"conditions\" list (Templates tab → Edit), marked \"optional\": true.",
                "OK");
            return;
        }
        var choice = await DisplayActionSheet("Add a condition to this batch", "Cancel", null, available.Select(a => a.Name).ToArray());
        var pick = available.FirstOrDefault(a => a.Name == choice);
        if (pick.Ref is null) return;
        _values.Disabled.Remove(pick.Ref.EffectiveKey);
        BuildConditionSections();
        Replan();
    }

    // ======================================================== plan & preview

    private void QueueReplan() { _debounce.Stop(); _debounce.Start(); }

    private double TapeWidthFor(LabelSchema s) =>
        s.Label.UsePrinterTapeWidth && _printer.IsConnected && _printer.TapeWidthMm is double w ? w : s.Label.TapeWidthMm;

    private void Replan()
    {
        _plan = null;
        _strips.Children.Clear();
        _stats.Children.Clear();
        if (_schema is null || _values is null || _form is null) { UpdatePrintButton(); return; }

        var expansion = JobExpander.Expand(_schema, _values, DateTime.Today, _conditions.Library);
        _form.ShowErrors(expansion.FieldErrors);
        foreach (var s in _sections) s.ShowError(expansion.FieldErrors.TryGetValue(s.Key, out var m) ? m : null);

        if (!expansion.Ok)
        {
            ShowProblems(expansion.Errors.Distinct().ToList(), expansion.Warnings);
            _stats.Children.Add(Theme.Tag("Nothing to print yet"));
            UpdatePrintButton();
            UpdateStatus();
            return;
        }

        var tapeW = TapeWidthFor(_schema);
        _plan = PrintPlanner.Build(_schema, expansion.Labels, _values, tapeW, _measurer, _settings.LeaderMm);

        var warnings = new List<string>(expansion.Warnings);
        if (_printer.IsConnected && _printer.TapeWidthMm is double pw && Math.Abs(pw - _schema.Label.TapeWidthMm) > 1)
            warnings.Add($"This template is designed for {_schema.Label.TapeWidthMm:0.##} mm tape, but the printer has {pw:0.##} mm loaded.");
        if (_printer.IsDieCut == true)
            warnings.Add("The printer has die-cut labels loaded; this app sizes continuous tape.");
        warnings.AddRange(_plan.Warnings.Distinct().Take(6));
        if (_plan.Warnings.Count > 6) warnings.Add($"…and {_plan.Warnings.Count - 6} more.");
        ShowProblems(Array.Empty<string>(), warnings);

        var est = _plan.EstimatedTapeMm(_settings.LeaderMm);
        var naive = _plan.NaiveTapeMm(_settings.DefaultAppLabelMm, _settings.LeaderMm);
        _stats.Children.Add(Stat($"{_plan.Labels.Count}", _plan.Labels.Count == 1 ? "label" : "labels"));
        _stats.Children.Add(Stat($"{_plan.Strips.Count}", _plan.Strips.Count == 1 ? "strip" : "strips"));
        _stats.Children.Add(Stat($"{est / 10:0.0} cm", "tape incl. lead-in"));
        if (naive > est * 1.01) _stats.Children.Add(Stat($"{(1 - est / naive) * 100:0}%", "less than 1 label per job"));

        foreach (var (strip, i) in _plan.Strips.Take(MaxPreviewStrips).Select((s, i) => (s, i)))
        {
            using var bmp = _renderer.Render(strip, PreviewDpi, showLabelOutlines: true);
            var png = StripRenderer.ToPng(bmp);
            _strips.Add(Theme.Secondary($"Strip {i + 1} · {strip.Labels.Count} label{S(strip.Labels.Count)} · {strip.LengthMm:0.#} mm", 12));
            _strips.Add(new Border
            {
                StrokeThickness = 1, HorizontalOptions = LayoutOptions.Start, BackgroundColor = Colors.White,
                Content = new Image
                {
                    Source = ImageSource.FromStream(() => new MemoryStream(png)),
                    WidthRequest = strip.LengthMm * 6.3,   // ≈ 2× real size on a typical screen
                    HeightRequest = strip.WidthMm * 6.3,
                    Aspect = Aspect.Fill,
                },
            }.WithStroke(Theme.OutlineVariant));
        }
        if (_plan.Strips.Count > MaxPreviewStrips)
            _strips.Add(Theme.Secondary($"…{_plan.Strips.Count - MaxPreviewStrips} more strips not shown."));

        UpdatePrintButton();
        UpdateStatus();
    }

    private static View Stat(string value, string caption) =>
        new Border
        {
            Padding = new Thickness(12, 8), Margin = new Thickness(0, 0, 8, 8), StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            Content = new VerticalStackLayout
            {
                Children =
                {
                    new Label { Text = value, FontSize = 20, FontAttributes = FontAttributes.Bold }.Fg(Theme.OnPrimaryContainer),
                    new Label { Text = caption, FontSize = 12 }.Fg(Theme.OnPrimaryContainer),
                },
            },
        }.Bg(Theme.PrimaryContainer);

    private void ShowProblems(IReadOnlyList<string> errors, IReadOnlyList<string> warnings)
    {
        Fill(_errorBox, _errorLines, errors, errors.Count == 1 ? "Fix this before printing:" : $"Fix these {errors.Count} things before printing:", Theme.OnErrorContainer);
        Fill(_warningBox, _warningLines, warnings, "Check:", Theme.OnWarningContainer);

        static void Fill(Border box, VerticalStackLayout lines, IReadOnlyList<string> items, string heading, (Color L, Color D) color)
        {
            lines.Children.Clear();
            box.IsVisible = items.Count > 0;
            if (items.Count == 0) return;
            lines.Add(new Label { Text = heading, FontAttributes = FontAttributes.Bold }.Fg(color));
            foreach (var i in items) lines.Add(new Label { Text = "• " + i, LineBreakMode = LineBreakMode.WordWrap }.Fg(color));
        }
    }

    private static string S(int n) => n == 1 ? "" : "s";

    private void UpdatePrintButton()
    {
        var n = _plan?.Labels.Count ?? 0;
        _printButton.Text = n > 0 ? $"Print {n} label{S(n)}" : "Print";
        _printButton.IsEnabled = !_busy && n > 0;
        _printButton.Opacity = _printButton.IsEnabled ? 1 : 0.5;
    }

    private void OnPrinterChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdateStatus();
        if (e.PropertyName is "" or nameof(IPrinterService.TapeWidthMm) or nameof(IPrinterService.IsConnected)) Replan();
    }

    private void UpdateStatus()
    {
        var printer = _printer.IsConnected ? $"● {_printer.PrinterName ?? "Printer"} · {_printer.TapeWidthMm:0.##} mm tape" : "○ No printer connected (Printer tab)";
        _status.Text = printer;
    }

    // =============================================================== actions

    private async Task PrintAsync()
    {
        if (_busy) return;
        if (_plan is null) { Replan(); if (_plan is null) return; }
        if (!_printer.IsConnected)
        {
            if (!await DisplayAlert("No printer connected", "Reconnect to the last printer?", "Reconnect", "Cancel")) return;
            if (!await _printer.ReconnectLastAsync()) { await DisplayAlert("Couldn't connect", _printer.StatusText, "OK"); return; }
            Replan();
            if (_plan is null) return;
        }

        var est = _plan.EstimatedTapeMm(_settings.LeaderMm);
        var first = _plan.Labels.First().Ops.OfType<TextOp>().FirstOrDefault()?.Text ?? "";
        var last = _plan.Labels.Last().Ops.OfType<TextOp>().FirstOrDefault()?.Text ?? "";
        var ok = await DisplayAlert($"Print {_plan.Labels.Count} label{S(_plan.Labels.Count)}?",
            $"From \"{first}\" to \"{last}\".\nAbout {est / 10:0.0} cm of {_plan.TapeWidthMm:0.##} mm tape, in {_plan.JobGroups().Count} job{S(_plan.JobGroups().Count)}.",
            "Print", "Cancel");
        if (!ok) return;

        _busy = true; UpdatePrintButton();
        var progress = new Progress<string>(m => _status.Text = m);
        var result = await _printer.PrintAsync(_plan, progress);
        _busy = false; UpdatePrintButton();
        if (!result.Success) { UpdateStatus(); await DisplayAlert("Print failed", result.Message, "OK"); }
        else _status.Text = "✓ " + result.Message;
    }

    private async Task SaveAsTemplateAsync()
    {
        if (_schema is null || _values is null) return;
        var name = await DisplayPromptAsync("Save as template",
            "Keeps this layout and uses what you entered (including conditions) as the new defaults.",
            "Save", "Cancel", initialValue: _schema.Name + " (copy)");
        if (string.IsNullOrWhiteSpace(name)) return;

        var copy = SchemaJson.Clone(_schema);
        copy.Name = name.Trim();
        copy.Id = _repo.Store.UniqueId(name);
        foreach (var f in copy.Fields) f.Default = FieldValues.ToDefaultNode(f, _values[f.Key]);
        _values.ApplyToConditionRefs(copy);

        var result = _repo.Save(copy);
        if (!result.IsValid) { await DisplayAlert("Couldn't save", result.ToString(), "OK"); return; }
        _state.NotifyTemplatesChanged();
        _state.SelectTemplate(copy.Id);
    }
}
