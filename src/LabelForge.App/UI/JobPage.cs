using Microsoft.Maui.Dispatching;
using System.ComponentModel;
using LabelForge.App.Services;
using LabelForge.Core.Conditions;
using LabelForge.Core.Jobs;
using LabelForge.Core.Layout;
using LabelForge.Core.Schema;
using LabelForge.Core.Text;
using LabDomain;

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
    private readonly GitHubLibraryService _github;
    private readonly PrintStats _printStats;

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
    private readonly Label _status = new Label { FontSize = 13, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation }.Fg(Theme.OnSurfaceVariant);
    private readonly Button _printButton = Theme.FilledButton("Print", Theme.Icons.Print);

    private readonly Grid _body = new() { ColumnSpacing = 24 };
    private readonly Grid _topBar = new() { ColumnSpacing = 12, RowSpacing = 6 };
    private readonly Label _templateCaption = new Label { Text = "Template", VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurfaceVariant);
    private readonly Button _saveWide = Theme.Outlined("Save as template", Theme.Icons.NewTemplate);
    private readonly Button _saveIcon = Theme.Icon(Theme.Icons.NewTemplate, "Save these values as a new template (Ctrl+S)");
    private readonly Button _runsWide = Theme.Outlined("Saved runs", Theme.Icons.History);
    private readonly Button _runsIcon = Theme.TextButton("Saved runs", Theme.Icons.History);
    private readonly RunRepository _runs;
    private readonly Label _notes = Theme.Secondary("");
    private readonly TapeTracker _tape;
    private IReadOnlyList<LabelRecord>? _records; // the expanded labels behind _plan (for "print only what fits")
    private double _planTapeWidth;
    private string? _currentRunId;   // the saved run this screen was opened from, if any
    private string? _currentRunName;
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
    /// <summary>Slides or tubes another program sent: one label each, instead of what the form alone would give.</summary>
    private LabDomain.Doc? _job;
    private HashSet<string> _given = new();   // the conditions and fields they fill in (not asked for here)
    private readonly Border _jobCard;
    private readonly VerticalStackLayout _jobHost = new() { Spacing = 6 };
    private DynamicForm? _form;
    private readonly List<ConditionSection> _sections = new();
    private PrintPlan? _plan;
    private bool? _wide;
    private bool _busy;
    private bool _suppressPicker;

    public JobPage(TemplateRepository repo, ConditionRepository conditions, AppState state, AppSettings settings,
                   IPrinterService printer, ITextMeasurer measurer, StripRenderer renderer, RunRepository runs, TapeTracker tape,
                   GitHubLibraryService github, PrintStats stats)
    {
        _github = github; _printStats = stats;
        _repo = repo; _conditions = conditions; _state = state; _settings = settings; _runs = runs; _tape = tape;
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
            {
                _currentRunId = _currentRunName = null; // a different template starts a new run
                LoadTemplate(_entries[_templatePicker.SelectedIndex].Id);
            }
        };
        _saveWide.Clicked += async (_, _) => await SaveAsTemplateAsync();
        _saveIcon.Clicked += async (_, _) => await SaveAsTemplateAsync();
        _runsWide.Clicked += async (_, _) => await OpenRunsAsync();
        _runsIcon.Clicked += async (_, _) => await OpenRunsAsync();
        ToolTipProperties.SetText(_runsWide, "Save this run, or open an earlier one (Ctrl+O)");
        SemanticProperties.SetDescription(_runsIcon, "Saved runs: save, open or delete (Ctrl+O)");
        ToolTipProperties.SetText(_saveWide, "Keep this layout with the values you entered (Ctrl+S)");
        _topBar.Padding = new Thickness(16, 10);
        _topBar.Bg(Theme.Surface);
        ArrangeTopBar(compact: true);
        var topBar = _topBar;

        // ----- left: details + conditions
        var addCondition = Theme.Outlined("Add condition", Theme.Icons.Add);
        addCondition.Clicked += async (_, _) => await AddConditionAsync();
        _jobCard = Theme.Card(_jobHost);
        _jobCard.IsVisible = false;
        _left.Add(_jobCard);
        // Label-wide overrides first: they apply to every label of this print (the template keeps its defaults).
        _left.Add(Theme.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Theme.SectionTitle("Label settings"),
                Theme.Secondary("For this print. The template's own values stay as defaults unless you save them to it."),
                _lengthHost,
            },
        }));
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
                previewHeader, _stats, _errorBox, _warningBox, _notes,
                new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _strips, Padding = new Thickness(0, 0, 0, Theme.ScrollGutter) },
                Theme.Secondary("Tap a label to look through them one at a time, with the Brady Printer Preview (what Brady's software will print) and LabelForge's preview. Here: red text is cut off at the label edge, blue outlines show each label, black ticks are scissor marks; the printer cuts at the ends of each strip."),
            },
        }));

        // ----- bottom bar
        _printButton.Clicked += async (_, _) => await PrintAsync();
        ToolTipProperties.SetText(_printButton, "Print (Ctrl+P)");
        var bottom = new Grid
        {
            ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
            ColumnSpacing = 12, Padding = new Thickness(20, 8, 20, 8),
        }.Bg(Theme.Surface);
        // Footer: a short status line and the Print button (tape and battery details live on the Printer tab).
        bottom.Add(_status, 0, 0);
        _status.VerticalOptions = LayoutOptions.Center;
        _printButton.VerticalOptions = LayoutOptions.Center;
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
        _state.JobReceived += job => MainThread.BeginInvokeOnMainThread(() => OpenJob(job));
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

    /// <summary>Wide: "Template" · picker · "Save as template". Narrow (phone upright): picker at full width + save icon.</summary>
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
            _topBar.ColumnDefinitions.Add(new(GridLength.Auto));
            _templatePicker.MinimumWidthRequest = 0;
            _templatePicker.HorizontalOptions = LayoutOptions.Fill;
            Grid.SetColumnSpan(_templatePicker, 1);
            _topBar.Add(_templatePicker, 0, 0);
            _topBar.Add(_runsIcon, 1, 0);
            _topBar.Add(_saveIcon, 2, 0);
        }
        else
        {
            _topBar.ColumnDefinitions.Add(new(GridLength.Auto));
            _topBar.ColumnDefinitions.Add(new(GridLength.Star));
            _topBar.ColumnDefinitions.Add(new(GridLength.Auto));
            _topBar.ColumnDefinitions.Add(new(GridLength.Auto));
            _topBar.ColumnSpacing = 8;
            _templatePicker.MinimumWidthRequest = 260;
            _templatePicker.HorizontalOptions = LayoutOptions.Start;
            Grid.SetColumnSpan(_templatePicker, 1);
            _topBar.Add(_templateCaption, 0, 0);
            _topBar.Add(_templatePicker, 1, 0);
            _topBar.Add(_runsWide, 2, 0);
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
        _refreshLibraryChoice?.Invoke(); // a label store added or linked in Library settings meanwhile
        Replan();
    }

    public override void OnHidden() => Shortcuts.Handler -= OnShortcut;

    private bool OnShortcut(string cmd)
    {
        switch (cmd)
        {
            case Shortcuts.Print: _ = PrintAsync(); return true;
            case Shortcuts.Save: _ = SaveAsTemplateAsync(); return true;
            case Shortcuts.Open: _ = OpenRunsAsync(); return true;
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
        // The open template was deleted (Templates tab): don't keep printing from it; open the first one instead.
        if (current is not null && _entries.Count > 0 && _templatePicker.SelectedIndex < 0)
            MainThread.BeginInvokeOnMainThread(() => SelectInPicker(_entries[0].Id));
    }

    private void SelectInPicker(string id)
    {
        var idx = _entries.FindIndex(e => e.Id == id);
        if (idx < 0 && _entries.Count > 0) idx = 0;
        if (idx < 0) return;
        _suppressPicker = true;
        try { _templatePicker.SelectedIndex = idx; }
        finally { _suppressPicker = false; }
        _currentRunId = _currentRunName = null; // fresh values for a template = a new run, never an update of the last one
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

        BuildJobCard();
        ApplyRememberedLength();
        var skip = _given.Concat(_schema.Qr?.ShowIf is { } qk ? new[] { qk } : Array.Empty<string>()).ToList();
        _form = new DynamicForm(_schema, _values, skipKeys: skip);
        _form.Changed += QueueReplan;
        _detailsHost.Children.Clear();
        if (_schema.Fields.Any(f => !skip.Contains(f.Key))) _detailsHost.Add(_form);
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
        if (_schema.Qr is { } qr)
        {
            // QR on/off, and below it (while on) what it holds, where it goes (beside the text or on its own piece
            // with a cut line) and its size.
            var sub = QrSubPanel(qr);
            if (qr.ShowIf is { } qrKey && _schema.Fields.FirstOrDefault(f => f.Key == qrKey) is { } qrField)
            {
                sub.IsVisible = _values[qrKey] is true;
                _onLabelHost.Add(SwitchRow(qrField.DisplayLabel, _values[qrKey] is true, on =>
                {
                    _values[qrKey] = on;
                    sub.IsVisible = on;
                    QueueReplan();
                }));
            }
            else _onLabelHost.Add(Theme.Body("QR code"));
            _onLabelHost.Add(sub);
        }
        _onLabelCard.IsVisible = _onLabelHost.Children.Count > 0;
        BuildLengthControl();
    }

    /// <summary>The QR code's options, indented under its switch: contents, placement (own piece + cut line), size.</summary>
    private View QrSubPanel(QrDef qr)
    {
        // Read the stored adjustments afresh on each change: the Text & margins panel saves its own.
        void Changed(Action<LabelOverrides> remember) { var cur = LoadOverrides(); remember(cur); SaveOverrides(cur); QueueReplan(); }
        var g = _schema!.Label;
        var library = LibraryChoice();
        library.IsVisible = qr.Content == QrDef.Contents.Link;
        var stack = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                QrControls.Content(qr, v => { library.IsVisible = v == QrDef.Contents.Link; Changed(x => x.QrContent = v); }),
                library,
                QrControls.Placement(qr, v => Changed(x => x.QrPlacement = v)),
                QrControls.Size(qr, g, v => Changed(x => { x.QrAutoSize = v is null; x.QrSize = v; })),
            },
        };
        // Indented with a rule on the left: these belong to the QR code switch above.
        var rule = new BoxView { WidthRequest = 3, CornerRadius = 1.5, HorizontalOptions = LayoutOptions.Start }.Bg(Theme.OutlineVariant);
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 12, Margin = new Thickness(8, 0, 0, 8) };
        grid.Add(rule, 0, 0);
        grid.Add(stack, 1, 0);
        return grid;
    }

    /// <summary>
    /// Where a link QR code's label pages go: one of the libraries LabelForge knows (Templates → Shared library →
    /// Library settings adds and links them). The choice is the active library, so the next print saves there.
    /// </summary>
    private Action? _refreshLibraryChoice;

    private View LibraryChoice()
    {
        var libs = new List<LibraryRepo>();
        var hint = Theme.Secondary("");
        void Explain()
        {
            hint.Text = !_github.HasStore
                ? "No label store yet: add a library that holds label pages (a label store) in Templates → Shared library → Library settings."
                : _github.CanSavePages
                    ? $"Each label gets a page in {_github.Config.StoreRepo} when printing."
                    : $"{_github.Config.StoreRepo} isn't linked: link it in Templates → Shared library → Library settings so LabelForge can save the pages.";
            hint.Fg(_github.CanSavePages ? Theme.OnSurfaceVariant : Theme.Warning);
        }
        var picker = new Picker { Title = "Library for the label pages" };
        var filling = false;
        void Fill()
        {
            // label stores only (a library holds one kind), plus the store in use if it isn't marked yet
            libs = _github.Libraries.Where(l => l.CanHold(LibraryFlag.Labels)
                || (!l.IsMarked && _github.HasStore && l.FullName.Equals(_github.Config.StoreRepo, StringComparison.OrdinalIgnoreCase))).ToList();
            filling = true;
            picker.ItemsSource = libs.Select(l => l.FullName + (_github.IsLinked(l.FullName) ? "" : "  (not linked)")).ToList();
            picker.SelectedIndex = libs.FindIndex(l => l.FullName.Equals(_github.Config.StoreRepo, StringComparison.OrdinalIgnoreCase));
            picker.IsEnabled = libs.Count > 0;
            filling = false;
            Explain();
        }
        picker.SelectedIndexChanged += (_, _) =>
        {
            if (filling || picker.SelectedIndex < 0 || picker.SelectedIndex >= libs.Count) return;
            _github.UseStore(libs[picker.SelectedIndex]);
            Explain();
            QueueReplan(); // the links in the preview follow the store
        };
        Fill();
        _refreshLibraryChoice = Fill;
        return new VerticalStackLayout { Spacing = 4, Children = { Theme.Field("Label pages go to", picker, null, out _), hint } };
    }

    // ------------------------------------------------ size, text & margins

    private string OverridesKey => $"label:{_schema?.Id}";
    private bool _layoutOpen;

    /// <summary>Per-template adjustments made on this screen (remembered on this device, kept by "Save as template").</summary>
    private sealed class LabelOverrides
    {
        public double? Length { get; set; }       // max length (auto) or the length (fixed)
        public string? Font { get; set; }
        public double? MaxFont { get; set; }
        public double? MinFont { get; set; }
        public double? Margin { get; set; }
        public double? LineSpacing { get; set; }
        public Dictionary<string, LineStyle> Lines { get; set; } = new();
        public double? QrSize { get; set; }
        public double? QrEdge { get; set; }
        public double? QrGap { get; set; }
        public bool? QrAutoSize { get; set; }
        public string? QrPlacement { get; set; }
        public string? QrContent { get; set; }
    }

    private sealed class LineStyle
    {
        public double? Scale { get; set; }
        public bool? Bold { get; set; }
        public string? Font { get; set; }
    }

    private LabelOverrides LoadOverrides()
    {
        var json = Preferences.Get(OverridesKey, (string?)null);
        LabelOverrides o;
        try { o = json is null ? new LabelOverrides() : System.Text.Json.JsonSerializer.Deserialize<LabelOverrides>(json) ?? new LabelOverrides(); }
        catch (System.Text.Json.JsonException)
        {
            // Unreadable (e.g. from a run saved by a different version): use the template's own settings, don't crash.
            Preferences.Remove(OverridesKey);
            o = new LabelOverrides();
        }
        var oldLength = Preferences.Get($"maxlen:{_schema?.Id}", -1.0); // earlier versions kept only the length
        if (o.Length is null && oldLength > 0) o.Length = oldLength;
        return o;
    }

    private void SaveOverrides(LabelOverrides o) =>
        Preferences.Set(OverridesKey, System.Text.Json.JsonSerializer.Serialize(o));

    /// <summary>Applies this device's remembered adjustments to the freshly loaded template.</summary>
    private void ApplyRememberedLength()
    {
        if (_schema is null) return;
        var g = _schema.Label;
        var o = LoadOverrides();
        if (o.Length is double len && len > 0)
        {
            if (g.LengthMode == "fixed") g.FixedLengthMm = len; else g.MaxLengthMm = Math.Max(len, g.MinLengthMm);
        }
        if (o.Font is { } f && LabelFontNames.All.Any(x => x.Id == f)) g.Font = f;
        if (o.MaxFont is double mx && mx > 0) g.MaxFontMm = mx;
        if (o.MinFont is double mn && mn > 0) g.MinFontMm = Math.Min(mn, g.MaxFontMm);
        if (o.Margin is double m && m >= 0 && m * 2 < g.TapeWidthMm) g.MarginMm = m;
        if (o.LineSpacing is double ls && ls >= 0.8) g.LineSpacing = ls;
        if (_schema.Qr is { } q)
        {
            if (o.QrAutoSize == true) q.SizeMm = null;
            else if (o.QrSize is double qs && qs >= 5) q.SizeMm = qs;
            if (o.QrPlacement is { Length: > 0 } qp && QrDef.Placements.All.Contains(qp)) q.Placement = qp;
            if (o.QrContent is QrDef.Contents.All or QrDef.Contents.Link or QrDef.Contents.Template or QrDef.Contents.Code) q.Content = o.QrContent;
            if (o.QrEdge is double qe && qe >= 0) q.EdgeMm = qe;
            if (o.QrGap is double qg && qg >= 0) q.GapMm = qg;
        }
        for (var i = 0; i < _schema.Lines.Count; i++)
        {
            if (!o.Lines.TryGetValue(FieldValues.LineId(_schema, i), out var st)) continue;
            var line = _schema.Lines[i];
            if (st.Scale is double sc && sc is >= 0.3 and <= 3) line.Scale = sc;
            if (st.Bold is bool b) line.Bold = b;
            if (st.Font is { } f2 && LabelFontNames.All.Any(x => x.Id == f2)) line.Font = f2;
        }
    }

    /// <summary>Writes this screen's size/text/margin adjustments into the template file (they no longer depend on this device).</summary>
    private async Task SaveLayoutToTemplateAsync()
    {
        if (_schema is null) return;
        if (!await DisplayAlertAsync("Save to template?",
                $"Store the current length, font, text sizes, margin, line spacing and condition text styles in '{_schema.Name}'? Everyone using this template file gets them.",
                "Save", "Cancel")) return;
        var stored = _repo.Load(_schema.Id);
        var g = _schema.Label;
        stored.Label.LengthMode = g.LengthMode;
        stored.Label.FixedLengthMm = g.FixedLengthMm;
        stored.Label.MaxLengthMm = g.MaxLengthMm;
        stored.Label.Font = g.EffectiveFont;
        stored.Label.MaxFontMm = g.MaxFontMm;
        stored.Label.MinFontMm = g.MinFontMm;
        stored.Label.MarginMm = g.MarginMm;
        stored.Label.LineSpacing = g.LineSpacing;
        if (stored.Qr is not null && _schema.Qr is { } q)
        {
            stored.Qr.SizeMm = q.SizeMm; stored.Qr.EdgeMm = q.EdgeMm; stored.Qr.GapMm = q.GapMm; stored.Qr.Placement = q.Placement;
            stored.Qr.Content = q.Content;
        }
        for (var i = 0; i < Math.Min(stored.Lines.Count, _schema.Lines.Count); i++)
        {
            stored.Lines[i].Scale = _schema.Lines[i].Scale;
            stored.Lines[i].Bold = _schema.Lines[i].Bold;
            stored.Lines[i].Font = _schema.Lines[i].Font;
        }
        var r = _repo.Save(stored);
        if (!r.IsValid) { await DisplayAlertAsync("Couldn't save", r.ToString(), "OK"); return; }
        Preferences.Remove(OverridesKey);
        Preferences.Remove($"maxlen:{_schema.Id}");
        _status.Text = $"✓ Saved to template '{_schema.Name}'.";
    }

    /// <summary>
    /// Length (always shown) plus a "Text &amp; margins" panel: font, largest and smallest text size, margin and
    /// line spacing. Changes apply to the preview at once and are remembered for this template.
    /// </summary>
    private void BuildLengthControl()
    {
        _lengthHost.Children.Clear();
        if (_schema is null) return;
        var g = _schema.Label;
        var isFixed = g.LengthMode == "fixed";
        // Read the stored adjustments afresh on each change: the QR code panel saves its own.
        void Changed(Action<LabelOverrides> remember) { var cur = LoadOverrides(); remember(cur); SaveOverrides(cur); QueueReplan(); }

        _lengthHost.Add(Theme.UnitToggle(BuildLengthControl));

        // Length
        var minLen = isFixed ? 5 : Math.Max(5, g.MinLengthMm);
        _lengthHost.Add(Theme.LengthStepper(isFixed ? "Label length" : "Maximum label length",
            isFixed ? "Every label is exactly this long."
                    : $"Labels are only as long as their text needs ({minLen:0.#} mm at least), up to this length. Longer text is set smaller.",
            () => isFixed ? g.FixedLengthMm : g.MaxLengthMm,
            v => { if (isFixed) g.FixedLengthMm = v; else g.MaxLengthMm = v; Changed(x => x.Length = v); },
            1, minLen, 150));

        // Text & margins (collapsible)
        var panel = new VerticalStackLayout { Spacing = 12, IsVisible = _layoutOpen, Margin = new Thickness(0, 4, 0, 0) };
        var toggle = Theme.TextButton(_layoutOpen ? "Hide text & margins" : "Text & margins", Theme.Icons.Tune);
        toggle.HorizontalOptions = LayoutOptions.Start;
        toggle.Clicked += (_, _) =>
        {
            _layoutOpen = !_layoutOpen;
            panel.IsVisible = _layoutOpen;
            toggle.Text = _layoutOpen ? "Hide text & margins" : "Text & margins";
        };

        var fonts = LabelFontNames.All;
        var fontPicker = new Picker { Title = "Font", ItemsSource = fonts.Select(f => f.Name).ToList() };
        fontPicker.SelectedIndex = Math.Max(0, Array.FindIndex(fonts, f => f.Id == g.EffectiveFont));
        fontPicker.SelectedIndexChanged += (_, _) =>
        {
            var id = fonts[Math.Max(0, fontPicker.SelectedIndex)].Id;
            g.Font = id;
            Changed(x => x.Font = id);
        };
        panel.Add(Theme.Field("Font", fontPicker, "Condensed fits the most text in the least tape.", out _));

        static string Pt(double mm) => $"≈ {mm * 72 / 25.4:0.#} pt";
        panel.Add(Theme.LengthStepper("Largest text size", "Text is never bigger than this. Smaller text means shorter labels.",
            () => g.MaxFontMm, v => { g.MaxFontMm = v; if (g.MinFontMm > v) g.MinFontMm = v; Changed(x => { x.MaxFont = v; x.MinFont = g.MinFontMm; }); },
            0.1, 0.8, 8, hintMm: Pt));
        panel.Add(Theme.LengthStepper("Smallest text size", "Text that doesn't fit is shrunk down to this size, then a warning is shown. Below about 1.3 mm it gets hard to read.",
            () => g.MinFontMm, v => { g.MinFontMm = Math.Min(v, g.MaxFontMm); Changed(x => x.MinFont = g.MinFontMm); },
            0.1, 0.6, 8, hintMm: Pt));
        panel.Add(Theme.LengthStepper("Margin", "Blank border on every side of each label.",
            () => g.MarginMm, v => { g.MarginMm = v; Changed(x => x.Margin = v); },
            0.1, 0, Math.Max(0.1, Math.Floor((g.TapeWidthMm / 2 - 1) * 10) / 10)));
        panel.Add(Theme.Stepper("Line spacing", "Distance between lines, relative to the text size.",
            () => g.LineSpacing, v => { g.LineSpacing = v; Changed(x => x.LineSpacing = v); },
            step: 0.05, min: 0.8, max: 1.6, unit: "×", format: "0.00"));

        // QR code spacing: the QR may use the full tape height minus its own edge space.
        if (_schema.Qr is { } qr)
        {
            panel.Add(Theme.SectionTitle("QR code spacing"));
            panel.Add(Theme.Secondary("What the QR code holds, where it goes and its size: under the QR code switch in \"On the label\"."));
            panel.Add(Theme.LengthStepper("Space around the QR code", "Between the label's edges and the QR code. Less space allows a bigger code; keep about 0.5 mm so phones can find it.",
                () => qr.EdgeMm ?? g.MarginMm, v => { qr.EdgeMm = v; Changed(x => x.QrEdge = v); }, 0.1, 0, 4));
            panel.Add(Theme.LengthStepper("Gap between QR code and text", "Space between the QR code and the first letter of each line.",
                () => qr.GapMm ?? Math.Max(g.MarginMm, 0.4), v => { qr.GapMm = v; Changed(x => x.QrGap = v); }, 0.1, 0, 5));
        }

        var reset = Theme.Outlined("Use template defaults", Theme.Icons.Restore);
        reset.HorizontalOptions = LayoutOptions.Start;
        reset.Clicked += (_, _) =>
        {
            Preferences.Remove(OverridesKey);
            Preferences.Remove($"maxlen:{_schema?.Id}");
            if (_schema is not null) LoadTemplate(_schema.Id, keepValues: true);
        };
        var saveToTemplate = Theme.Tonal("Save to template", Theme.Icons.Save);
        saveToTemplate.HorizontalOptions = LayoutOptions.Start;
        ToolTipProperties.SetText(saveToTemplate, "Store length, font, text sizes, margin and spacing in the template itself");
        saveToTemplate.Clicked += async (_, _) => await SaveLayoutToTemplateAsync();
        var buttons = Theme.Wrap(saveToTemplate, reset);
        saveToTemplate.Margin = new Thickness(0, 0, 8, 8);
        panel.Add(buttons);

        _lengthHost.Add(toggle);
        _lengthHost.Add(panel);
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
            if (_given.Contains(key)) continue; // each slide or tube has its own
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
            if (TextStyleEditor(key, def.DisplayName) is { } style) section.AddFooter(style);
            _conditionsHost.Add(section);
        }
        if (_job is not null && _sections.Count == 0)
            _conditionsHost.Add(Theme.Secondary("Each label has its own, from the list above. A condition you add here goes on every label."));
        else if (_schema.Conditions.Count == 0)
            _conditionsHost.Add(Theme.Secondary("This template doesn't use any conditions."));
    }

    /// <summary>Indexes of the template lines that show this condition (its placeholders, or a forEach over it).</summary>
    private List<int> LinesShowing(string key)
    {
        var result = new List<int>();
        if (_schema is null) return result;
        for (var i = 0; i < _schema.Lines.Count; i++)
        {
            var l = _schema.Lines[i];
            var names = TemplateString.PlaceholderNames(l.Text).ToList();
            if (l.ForEach?.StartsWith(key + ".") == true || names.Any(n => n == key || n.StartsWith(key + ".")))
                result.Add(i);
        }
        return result;
    }

    /// <summary>
    /// "Text style on the label" for one condition: size (%), bold and font for the line(s) that show it.
    /// Remembered for this template on this device; "Save to template" stores it in the template.
    /// </summary>
    private View? TextStyleEditor(string key, string conditionName)
    {
        if (_schema is null) return null;
        var indexes = LinesShowing(key);
        if (indexes.Count == 0) return null;
        var lines = indexes.Select(i => _schema.Lines[i]).ToList();
        var ids = indexes.Select(i => FieldValues.LineId(_schema, i)).ToList();
        var library = _conditions.Library;

        // Other conditions printed on the same line(s), so it's clear the style is shared.
        var others = _schema.Conditions.Where(c => c.EffectiveKey != key && lines.Any(l =>
                TemplateString.PlaceholderNames(l.Text).Any(n => n == c.EffectiveKey || n.StartsWith(c.EffectiveKey + "."))))
            .Select(c => library.Find(c.Ref)?.DisplayName ?? c.Ref).ToList();
        var lineNames = string.Join(", ", lines.Select(l => $"\u201c{l.Label ?? l.Text}\u201d"));
        var note = others.Count == 0 ? $"Applies to {lineNames}." : $"Applies to {lineNames}, which also shows {string.Join(", ", others)}.";

        var o = LoadOverrides();
        void Remember()
        {
            foreach (var (id, line) in ids.Zip(lines))
                o.Lines[id] = new LineStyle { Scale = line.Scale, Bold = line.Bold, Font = line.Font };
            SaveOverrides(o);
            QueueReplan();
        }

        var panel = new VerticalStackLayout { Spacing = 10, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
        var toggle = Theme.TextButton("Text style on the label", Theme.Icons.Tune);
        toggle.HorizontalOptions = LayoutOptions.Start;
        toggle.Clicked += (_, _) => panel.IsVisible = !panel.IsVisible;

        panel.Add(Theme.Secondary(note));
        panel.Add(Theme.Stepper("Text size", "Compared with the other lines. If the lines no longer fit the tape, all shrink together.",
            () => Math.Round(lines[0].Scale * 100), v => { foreach (var l in lines) l.Scale = v / 100; Remember(); },
            step: 10, min: 50, max: 200, unit: "%", format: "0"));

        var bold = new Switch { IsToggled = lines[0].Bold, VerticalOptions = LayoutOptions.Center };
        bold.SetAppThemeColor(Switch.OnColorProperty, Theme.Primary.L, Theme.Primary.D);
        bold.Toggled += (_, e) => { foreach (var l in lines) l.Bold = e.Value; Remember(); };
        panel.Add(SwitchRowFor("Bold", bold));

        var fonts = LabelFontNames.All;
        var fontNames = new List<string> { "Same as the label" };
        fontNames.AddRange(fonts.Select(f => f.Name));
        var font = new Picker { Title = "Font", ItemsSource = fontNames };
        font.SelectedIndex = lines[0].Font is { } lf ? Array.FindIndex(fonts, f => f.Id == lf) + 1 : 0;
        font.SelectedIndexChanged += (_, _) =>
        {
            var id = font.SelectedIndex <= 0 ? null : fonts[font.SelectedIndex - 1].Id;
            foreach (var l in lines) l.Font = id;
            Remember();
        };
        panel.Add(Theme.Field("Font", font, null, out _));

        var reset = Theme.TextButton("Normal style", Theme.Icons.Restore);
        reset.HorizontalOptions = LayoutOptions.Start;
        reset.Clicked += (_, _) =>
        {
            if (_schema is null) return;
            var stored = _repo.Load(_schema.Id);
            foreach (var (i, l) in indexes.Zip(lines))
                if (i < stored.Lines.Count) { l.Scale = stored.Lines[i].Scale; l.Bold = stored.Lines[i].Bold; l.Font = stored.Lines[i].Font; }
            foreach (var id in ids) o.Lines.Remove(id);
            SaveOverrides(o);
            BuildConditionSections();
            Replan();
        };
        panel.Add(reset);

        return new VerticalStackLayout { Spacing = 0, Children = { toggle, panel } };
    }

    private static Grid SwitchRowFor(string text, Switch sw)
    {
        SemanticProperties.SetDescription(sw, text);
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, MinimumHeightRequest = Theme.Touch };
        var l = Theme.Body(text);
        l.VerticalOptions = LayoutOptions.Center;
        g.Add(l, 0, 0);
        g.Add(sw, 1, 0);
        return g;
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
            await DisplayAlertAsync("Add condition",
                "All of this template's conditions are already in use. To offer more, add them to the template's \"conditions\" list (Templates tab → Edit), marked \"optional\": true.",
                "OK");
            return;
        }
        var choice = await DisplayActionSheetAsync("Add a condition to this batch", "Cancel", null, available.Select(a => a.Name).ToArray());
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
        _notes.IsVisible = false;
        _strips.Children.Clear();
        _stats.Children.Clear();
        if (_schema is null || _values is null || _form is null) { UpdatePrintButton(); return; }

        var expansion = _job is null
            ? JobExpander.Expand(_schema, _values, DateTime.Today, _conditions.Library)
            : JobExpander.Expand(_schema, _values, DateTime.Today, _conditions.Library, _job);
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

        // Link QR codes: the preview uses a stand-in address of the same length (the real pages are made when printing).
        var linkWarning = LinkMode ? PreviewLinks(expansion.Labels) : null;

        var tapeW = TapeWidthFor(_schema);
        _plan = PrintPlanner.Build(_schema, expansion.Labels, _values, tapeW, _measurer, _settings.LeaderMm, _settings.Limits(_printer), !_settings.SendExplicitSize);
        _records = expansion.Labels;
        _planTapeWidth = tapeW;

        var warnings = new List<string>(expansion.Warnings);
        if (linkWarning is not null) warnings.Add(linkWarning);
        if (_printer.IsConnected && _printer.TapeWidthMm is double pw && Math.Abs(pw - _schema.Label.TapeWidthMm) > 1)
            warnings.Add($"This template is designed for {_schema.Label.TapeWidthMm:0.##} mm tape, but the printer has {pw:0.##} mm loaded.");
        if (_printer.IsDieCut == true)
            warnings.Add("The printer has die-cut labels loaded; this app sizes continuous tape.");
        warnings.AddRange(_plan.Warnings.Distinct().Take(6));
        if (_plan.Warnings.Count > 6) warnings.Add($"…and {_plan.Warnings.Count - 6} more.");
        ShowProblems(Array.Empty<string>(), warnings);
        _notes.Text = string.Join("\n", _plan.Notes.Distinct());
        _notes.IsVisible = _notes.Text.Length > 0;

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
            const double scale = 6.3; // ≈ 2× real size on a typical screen
            var image = new Image
            {
                Source = ImageSource.FromStream(() => new MemoryStream(png)),
                WidthRequest = strip.LengthMm * scale,
                HeightRequest = strip.WidthMm * scale,
                Aspect = Aspect.Fill,
            };
            // Tap a label to look through all labels one at a time (Brady Printer Preview first).
            var tap = new TapGestureRecognizer();
            var thisStrip = strip;
            tap.Tapped += async (_, e) =>
            {
                var xMm = (e.GetPosition(image)?.X ?? 0) / scale;
                var hit = thisStrip.Labels.FirstOrDefault(l => xMm >= l.OffsetMm && xMm < l.OffsetMm + l.Label.LengthMm).Label
                          ?? thisStrip.Labels[0].Label;
                await OpenViewerAsync(hit);
            };
            image.GestureRecognizers.Add(tap);
            SemanticProperties.SetDescription(image, $"Strip {i + 1}. Tap to view labels one by one.");
            ToolTipProperties.SetText(image, "Click to view labels one at a time");
            _strips.Add(new Border
            {
                StrokeThickness = 1, HorizontalOptions = LayoutOptions.Start, BackgroundColor = Colors.White,
                Content = image,
            }.WithStroke(Theme.OutlineVariant));
        }
        if (_plan.Strips.Count > MaxPreviewStrips)
            _strips.Add(Theme.Secondary($"…{_plan.Strips.Count - MaxPreviewStrips} more strips not shown."));

        UpdatePrintButton();
        UpdateStatus();
    }

    /// <summary>This strip exactly as it would be sent (printer dpi, turn, image coding), previewed by Brady's software.</summary>
    private async Task<byte[]?> BradyPreviewAsync(Strip strip)
    {
        try
        {
            var dpi = _printer.Dpi;
            var rotation = _settings.RotationDegrees;
            var style = _settings.PrintImageStyle;
            var band = _printer.PrintableWidthMm;
            var format = _settings.PrintImageFormat;
            var png = await Task.Run(() => PrintJobBuilder.StripPng(strip, _renderer, dpi, rotation, style, band, out _, out _, format));
            return await _printer.PrinterPreviewAsync(png);
        }
        catch { return null; }
    }

    private async Task OpenViewerAsync(LabelLayout? start = null)
    {
        if (_plan is null || _plan.Labels.Count == 0) return;
        var ordered = _plan.Strips.SelectMany(s => s.Labels.Select(l => l.Label)).ToList();
        var index = start is null ? 0 : Math.Max(0, ordered.IndexOf(start));
        // Brady's preview needs the real printer; never while this screen is sending a job.
        Func<Strip, Task<byte[]?>>? brady = _printer.IsConnected && _printer is not SimulatedPrinterService && !_busy ? BradyPreviewAsync : null;
        await Navigation.PushModalAsync(new LabelViewerPage(_plan, _renderer, index, brady,
            PrintJobBuilder.Rotation(_settings.RotationDegrees), _printer.PrintableWidthMm), animated: false);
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
        _printButton.IsEnabled = !_busy && n > 0 && _printer.IsConnected; // greyed out without a printer
        _printButton.Opacity = _printButton.IsEnabled ? 1 : 0.5;
    }

    private (bool Connected, double? TapeWidth, bool? DieCut, int Dpi, double? Band) _layoutInputs;

    private void OnPrinterChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdateStatus();
        UpdatePrintButton();
        // Re-plan only when something the layout depends on changed (not for battery or tape-left updates).
        var now = (_printer.IsConnected, _printer.TapeWidthMm, _printer.IsDieCut, _printer.Dpi, _printer.PrintableWidthMm);
        if (now == _layoutInputs || _busy) return; // while printing, the status refresh after the job catches up
        _layoutInputs = now;
        Replan();
    }

    private void UpdateStatus()
    {
        if (!_printer.IsConnected)
        {
            _status.Text = _printer.IsConnecting ? "Connecting to the printer…" : "No printer connected: Printer tab";
            return;
        }
        var parts = new List<string> { $"● {_printer.Model ?? _printer.PrinterName ?? "Printer"}" };
        if (_printer.TapeWidthMm is { } w) parts.Add($"{w:0.##} mm");
        if (_tape.Estimate() is { Tracked: true, Percent: { } tp }) parts.Add($"tape {tp}%");
        if (_printer.BatteryPercent is { } b) parts.Add($"battery {b}%");
        _status.Text = string.Join(" · ", parts);
    }

    // =============================================================== actions

    private async Task PrintAsync()
    {
        if (_busy) return;
        if (_plan is null) { Replan(); if (_plan is null) return; }
        if (!_printer.IsConnected)
        {
            if (!await DisplayAlertAsync("No printer connected", "Reconnect to the last printer?", "Reconnect", "Cancel")) return;
            if (!await _printer.ReconnectLastAsync()) { await DisplayAlertAsync("Couldn't connect", _printer.StatusText, "OK"); return; }
            Replan();
            if (_plan is null) return;
        }

        // Tape check: never start a job that can't fit; offer to print the labels that do.
        // Work on this job's own plan and labels: the screen may re-plan while a dialog is open.
        _printer.RefreshStatus();
        var full = _plan;
        var records = _records;
        if (full is null || records is null) return;
        var plan = full;
        var check = _tape.Check(plan, _settings.LeaderMm, n => PartialTape(full, n));
        string? tapeNote = null;
        if (check.Blocks)
        {
            if (check.Verdict == TapeVerdict.NotEnough)
            {
                // A learned roll length is an estimate; let it be overridden (a typed-in length is trusted).
                var learned = _tape.Estimate().Source == TapeLengthSource.Learned;
                var fit = check.LabelsThatFit;
                var printFit = fit > 0 ? $"Print the first {fit} label{S(fit)}" : null;
                const string printAll = "Print all anyway";
                var options = new List<string>();
                if (printFit is not null) options.Add(printFit);
                if (learned) options.Add(printAll);
                var detail = check.Message + (learned ? " (The roll length was learned from earlier prints; if it's off, set it in the tape report.)" : "");
                string? choice = options.Count switch
                {
                    0 => null,
                    _ => await DisplayActionSheetAsync("Not enough tape. " + detail, "Cancel", null, options.ToArray()),
                };
                if (options.Count == 0) { await DisplayAlertAsync("Not enough tape", detail, "OK"); return; }
                if (choice == printFit && printFit is not null)
                {
                    plan = PartialPlan(records, fit);
                    tapeNote = $"Printing {fit} of {full.Labels.Count}: the rest won't fit on this cartridge.";
                }
                else if (choice == printAll) tapeNote = "The tape estimate says this job won't fit; printing anyway.";
                else return;
            }
            else
            {
                await DisplayAlertAsync(check.Verdict == TapeVerdict.Invalid ? "Tape not recognised" : "Out of tape", check.Message, "OK");
                return;
            }
        }
        else if (check.Warns)
            tapeNote = check.Message + (check.LabelsThatFit > 0 && check.LabelsThatFit < plan.Labels.Count ? $" About {check.LabelsThatFit} labels surely fit." : "");

        var est = plan.EstimatedTapeMm(_settings.LeaderMm);
        var first = plan.Labels.First().Ops.OfType<TextOp>().FirstOrDefault()?.Text ?? "";
        var last = plan.Labels.Last().Ops.OfType<TextOp>().FirstOrDefault()?.Text ?? "";
        var ok = await DisplayAlertAsync($"Print {plan.Labels.Count} label{S(plan.Labels.Count)}?",
            $"From \"{first}\" to \"{last}\".\nAbout {est / 10:0.0} cm of {plan.TapeWidthMm:0.##} mm tape, in {plan.JobGroups().Count} job{S(plan.JobGroups().Count)}." +
            (tapeNote is null ? "" : "\n\n⚠ " + tapeNote),
            check.Warns ? "Print anyway" : "Print", "Cancel");
        if (!ok) return;

        // Link QR codes: save each label's page first, then lay out with the real addresses (same length as the
        // preview's stand-in, so the labels come out exactly as previewed).
        if (LinkMode)
        {
            var linked = await SaveLabelPagesAsync(records.Take(plan.Labels.Count).ToList(), plan);
            if (linked is null) return;
            plan = linked;
            est = plan.EstimatedTapeMm(_settings.LeaderMm); // longer if it fell back to all details in the code
        }

        _busy = true; UpdatePrintButton();
        var progress = new Progress<string>(m => _status.Text = m);
        _tape.BeginPrint();
        PrintResult result;
        try { result = await _printer.PrintAsync(plan, progress); }
        finally { _busy = false; UpdatePrintButton(); }
        _printer.RefreshStatus();
        _tape.EndPrint(result.Success ? est : 0); // count this job's tape, then read the new percentage
        if (!result.Success) { UpdateStatus(); await DisplayAlertAsync("Print failed", result.Message, "OK"); }
        else
        {
            _status.Text = "✓ " + result.Message;
            _printStats.Record(plan.Labels.Count);
        }
    }

    // ------------------------------------------------ QR links (label pages on GitHub)

    /// <summary>True when this job prints QR codes that link to label pages.</summary>
    private bool LinkMode =>
        _schema?.Qr is { Content: QrDef.Contents.Link } q && _values is not null && (q.ShowIf is null || _values[q.ShowIf] is true);

    /// <summary>Gives every label the preview's stand-in address; returns a warning if links can't be made yet.</summary>
    private string? PreviewLinks(IReadOnlyList<LabelRecord> labels)
    {
        var name = LabelPages.PlaceholderName(DateTime.Now);
        var url = _github.LinkFor(name) ?? LabelPages.Url("your-account/labelforge-library", "main", false, name);
        foreach (var r in labels) r.Link = url;
        if (!_github.HasStore)
            return "QR links: choose where the label pages go under the QR code switch (add a library in Templates → Shared library → Library settings).";
        if (!_github.CanSavePages)
            return $"QR links: link {_github.Config.StoreRepo} in Templates → Shared library → Library settings, so LabelForge can save the label pages when printing.";
        return null;
    }

    /// <summary>
    /// Saves a page for each label (one commit) and returns the plan with the real addresses in the QR codes.
    /// If that can't be done, offers to print with all the details in the codes instead. Null = cancelled.
    /// </summary>
    private async Task<PrintPlan?> SaveLabelPagesAsync(List<LabelRecord> recs, PrintPlan preview)
    {
        var schema = _schema!;
        var values = _values!;
        PrintPlan Build() => PrintPlanner.Build(schema, recs, values, _planTapeWidth, _measurer, _settings.LeaderMm, _settings.Limits(_printer), !_settings.SendExplicitSize);
        async Task<PrintPlan?> OfferDetails(string title, string why)
        {
            if (!await DisplayAlertAsync(title, why + "\n\nPrint with all the details in the QR code instead? (A bigger code: it may need its own piece of label.)",
                                    "Print with details", "Cancel")) return null;
            foreach (var r in recs) r.Link = r.AllData;
            return Build();
        }

        if (!_github.CanSavePages)
            return await OfferDetails("QR links need a linked library",
                _github.HasStore
                    ? $"LabelForge saves each label's page in {_github.Config.StoreRepo}, which isn't linked yet. Link it in Templates → Shared library → Library settings."
                    : "LabelForge saves each label's page in a library on GitHub. Add and link one in Templates → Shared library → Library settings.");

        _busy = true; UpdatePrintButton();
        _status.Text = "Saving the label pages on GitHub…";
        try
        {
            if (await _github.IsPrivateAsync())
            {
                _busy = false; UpdatePrintButton();
                if (!await DisplayAlertAsync("The library repository is private",
                        "Only people with access to it on GitHub can open these labels' pages. Save them there anyway?", "Save & print", "Cancel"))
                { UpdateStatus(); return null; }
                _busy = true; UpdatePrintButton();
            }
            // Pages go in a folder for the day, numbered on from the day's last page: l/2026-12-14/007_k3q9x2ma.md
            var printed = DateTime.Now;
            var next = await _github.NextPageCountAsync(printed);
            var files = new List<(string Path, string Text)>();
            for (var i = 0; i < recs.Count; i++)
            {
                var page = LabelPages.PageName(printed, next + i, LabelPages.NewId());
                recs[i].Link = _github.LinkFor(page);
                var heading = i < preview.Labels.Count ? preview.Labels[i].Ops.OfType<TextOp>().FirstOrDefault()?.Text ?? "" : "";
                files.Add((LabelPages.PathFor(page), LabelPages.Markdown(recs[i], heading, schema.Name, printed, k => DetailName(schema, k))));
            }
            await _github.SaveFilesAsync(files, $"Label pages: {schema.Name}, {recs.Count} label{S(recs.Count)}");
        }
        catch (Exception ex)
        {
            _busy = false; UpdatePrintButton(); UpdateStatus();
            return await OfferDetails("Couldn't save the label pages", ex.Message);
        }
        finally { _busy = false; UpdatePrintButton(); }
        return Build();
    }

    /// <summary>A readable name for a detail on a label page ("Antibody stain" rather than "stain").</summary>
    private string DetailName(LabelSchema schema, string key)
    {
        if (schema.Fields.FirstOrDefault(f => f.Key == key) is { } f) return f.DisplayLabel;
        if (schema.Repeat.Counter?.Name == key) return "Number";
        var refDef = schema.Conditions.FirstOrDefault(c => (c.Key ?? c.Ref) == key);
        if (_conditions.Library.Find(refDef?.Ref ?? key) is { } def) return def.DisplayName;
        return QrData.Humanize(key);
    }

    /// <summary>The same job with only its first <paramref name="n"/> labels.</summary>
    private PrintPlan PartialPlan(IReadOnlyList<LabelRecord> records, int n) =>
        PrintPlanner.Build(_schema!, records.Take(n).ToList(), _values!, _planTapeWidth, _measurer, _settings.LeaderMm, _settings.Limits(_printer), !_settings.SendExplicitSize);

    /// <summary>
    /// Tape for the first n labels, quickly and on the safe side: their own lengths plus ALL of the full job's
    /// overhead (lead-ins, gaps), so the count it allows always fits.
    /// </summary>
    private double PartialTape(PrintPlan plan, int n)
    {
        if (n <= 0) return 0;
        var labels = plan.Labels;
        var overhead = Math.Max(0, plan.EstimatedTapeMm(_settings.LeaderMm) - labels.Sum(l => l.LengthMm));
        return labels.Take(n).Sum(l => l.LengthMm) + overhead;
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
        if (!result.IsValid) { await DisplayAlertAsync("Couldn't save", result.ToString(), "OK"); return; }
        _state.NotifyTemplatesChanged();
        _state.SelectTemplate(copy.Id);
    }

    // ------------------------------------------------ saved runs

    private async Task OpenRunsAsync()
    {
        if (Navigation.ModalStack.Count > 0) return;
        var defaultName = _currentRunName ?? $"{_schema?.Name ?? "Run"} {DateTime.Now:yyyy-MM-dd}";
        await Navigation.PushModalAsync(new RunsPage(_runs, CaptureRun, OpenRunAsync, OnRunSaved, _currentRunId, defaultName), animated: false);
    }

    private SavedRun? CaptureRun(string name)
    {
        if (_schema is null || _values is null) return null;
        LabelSchema template;
        try { template = _repo.Load(_schema.Id); } catch { template = _schema; } // the template as saved, without this screen's adjustments
        // A fresh id; the Saved runs screen gives it the open run's id only for "Update this run".
        var run = SavedRun.Capture(name, template, _values, _conditions.Library,
                                   Preferences.Get(OverridesKey, (string?)null), _plan?.Labels.Count ?? 0);
        if (_job is not null)
        {
            run.LabJob = _job.ToJson();
            run.Summary = $"{LabItems.Count(_job)} from {JobSource(_job)} · {run.Summary}".TrimEnd(' ', '·');
        }
        return run;
    }

    /// <summary>After a save: this screen now holds that run (so "Update this run" updates it next time).</summary>
    private void OnRunSaved(SavedRun run)
    {
        _currentRunId = run.Id;
        _currentRunName = run.Name;
    }

    // ------------------------------------------------ slides and tubes from another program

    private static string JobSource(LabDomain.Doc job) => (job.From ?? "another program").Split(' ')[0];

    /// <summary>Labels for the slides or tubes of a scanned job, on the template last used for that kind, else one made for it.</summary>
    private void OpenJob(LabDomain.Doc job)
    {
        if (job.Items.Count == 0) return;
        var kind = job.Items[0].What ?? "";
        var fits = new List<string>();
        foreach (var e in _entries)
            try { if (LabItems.IsFor(_repo.Load(e.Id), job)) fits.Add(e.Id); }
            catch (Exception) { /* a damaged template: the Templates tab says so */ }
        var last = Preferences.Get(JobTemplateKey(kind), (string?)null);
        var id = _entries.Any(e => e.Id == last) ? last : fits.FirstOrDefault() ?? _schema?.Id;
        if (id is null) return;
        _job = job;
        SelectInPicker(id); // (its own starting values: nothing left over from the last run)
    }

    private static string JobTemplateKey(string kind) => $"job-template:{kind}";

    /// <summary>The card that says what the labels are for, with a way back to labels from the form alone.</summary>
    private void BuildJobCard()
    {
        _jobHost.Children.Clear();
        _jobCard.IsVisible = _job is not null;
        _given = _job is null || _schema is null ? new() : LabItems.Provided(_schema, _job);
        if (_job is null || _schema is null) return;
        Preferences.Set(JobTemplateKey(_job.Items[0].What ?? ""), _schema.Id); // the template chosen for this kind, for next time
        var codes = _job.Items.Select(i => i.Code ?? "?").ToList();
        _jobHost.Add(Theme.SectionTitle($"{LabItems.Count(_job)} from {JobSource(_job)}"));
        if (_job.Name is { Length: > 0 } name) _jobHost.Add(Theme.Body(name));
        _jobHost.Add(Theme.Secondary(codes.Count <= 12 ? string.Join(", ", codes) : $"{string.Join(", ", codes.Take(10))} … {codes[^1]}"));
        _jobHost.Add(Theme.Secondary("One label each, with its own details. Choose another template above to lay them out differently."));
        var remove = Theme.TextButton("Close this list", Theme.Icons.Close);
        remove.HorizontalOptions = LayoutOptions.Start;
        remove.Clicked += (_, _) =>
        {
            _job = null;
            LoadTemplate(_schema.Id);
        };
        _jobHost.Add(remove);
    }

    private async Task OpenRunAsync(SavedRun run)
    {
        var notes = new List<string>();

        // The template: this phone's copy if it has one, otherwise (after asking) the copy in the run.
        LabelSchema? schema = null;
        try { schema = _repo.Load(run.TemplateId); }
        catch
        {
            if (run.TemplateCopy is null) { await DisplayAlertAsync("Template missing", $"This run uses the template \"{run.TemplateName}\", which isn't on this phone.", "OK"); return; }
            var install = await DisplayAlertAsync("Template missing",
                $"This run uses \"{run.TemplateName}\", which isn't on this phone. Add it from the copy saved with the run?", "Add template", "Cancel");
            if (!install) return;
        }

        // Conditions the run needs but this phone doesn't have: add them from the run's copies (after the decision
        // above, so cancelling leaves nothing behind).
        foreach (var copy in run.ConditionCopies)
        {
            var id = copy["id"]?.ToString();
            if (id is null || _conditions.Library.Find(id) is not null) continue;
            try
            {
                var r = _conditions.Save(ConditionStore.Parse(copy.ToJsonString()));
                notes.Add(r.IsValid ? $"Added the condition \"{copy["name"]}\" from the run." : $"Condition \"{id}\" from the run has problems: {string.Join("; ", r.Errors)}");
            }
            catch (Exception ex) { notes.Add($"Couldn't add condition \"{id}\": {ex.Message}"); }
        }

        if (schema is null)
        {
            schema = SchemaJson.Parse(run.TemplateCopy!.ToJsonString());
            var saved = _repo.Save(schema);
            if (!saved.IsValid) { await DisplayAlertAsync("Couldn't add the template", string.Join("\n", saved.Errors), "OK"); return; }
            notes.Add($"Added the template \"{schema.Name}\" from the run.");
            ReloadTemplateList();
        }

        var values = run.Restore(schema, _conditions.Library, DateTime.Today, out var restoreNotes);
        notes.AddRange(restoreNotes);
        // The run's label settings exactly: none saved means the template's own.
        if (run.Overrides is not null) Preferences.Set($"label:{schema.Id}", run.Overrides.ToJsonString());
        else Preferences.Remove($"label:{schema.Id}");

        _job = null;
        if (run.LabJob is not null)
            try { _job = LabDomain.Doc.FromJson(run.LabJob); }
            catch (LabDomain.LabDomainException e) { notes.Add("The run's list of slides or tubes couldn't be read: " + e.Message); }
        _values = values;
        var idx = _entries.FindIndex(e => e.Id == schema.Id);
        _suppressPicker = true;
        try { if (idx >= 0) _templatePicker.SelectedIndex = idx; }
        finally { _suppressPicker = false; }
        LoadTemplate(schema.Id, keepValues: true);
        // Only now is the screen showing this run; if the template didn't load, it isn't "the open run".
        if (_schema?.Id == schema.Id) { _currentRunId = run.Id; _currentRunName = run.Name; }
        else { _currentRunId = _currentRunName = null; return; }

        if (notes.Count > 0) await DisplayAlertAsync($"Opened \"{run.Name}\"", string.Join("\n", notes), "OK");
    }
}
