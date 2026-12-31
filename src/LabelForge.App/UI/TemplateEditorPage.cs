using System.Globalization;
using LabelForge.App.Services;
using LabelForge.Core.Schema;
using LabDomain;

namespace LabelForge.App.UI;

/// <summary>
/// Edits a template. "Build" is its structure as forms (modules, fields, repeats and numbering, lines, the QR code's
/// content); "Layout" the settings people change most (tape, length, font, text sizes, margin, spacing, date format,
/// QR size); "JSON" the whole template. All three edit the same template. Save keeps it on this phone; Save &amp;
/// publish also sends it (and its modules) to the linked templates library.
/// </summary>
public sealed class TemplateEditorPage : ContentPage
{
    private static readonly double[] TapeWidths = { 6.35, 9.53, 12.7, 19.05, 25.4, 38.1 };
    private static readonly string[] DateFormats = { "yy-MM-dd", "yyyy-MM-dd", "dd/MM/yy", "MM/dd/yy", "dd.MM.yy", "yyMMdd" };

    private readonly TemplateRepository _repo;
    private readonly ConditionRepository _conditions;
    private readonly GitHubLibraryService _github;
    private readonly string? _originalId;
    private readonly Editor _editor;
    private readonly Label _result = new() { FontSize = 13 };
    private readonly VerticalStackLayout _form = new() { Spacing = 16, Padding = new Thickness(0, 0, Theme.ScrollGutter, 16) };
    private readonly ScrollView _formView;
    private readonly View _jsonView;
    private readonly Button _tabBuild = Theme.Tonal("Build", Theme.Icons.List);
    private readonly Button _tabLayout = Theme.Outlined("Layout", Theme.Icons.Tune);
    private readonly ScrollView _buildView = new();
    private bool _onBuild = true;
    private readonly Button _tabAll = Theme.Outlined("All settings", Theme.Icons.Settings);
    private readonly ScrollView _allView = new();
    private System.Text.Json.Nodes.JsonObject? _allNode;   // what All settings edits (null when not on it)
    private readonly Button _tabJson = Theme.Outlined("JSON", Theme.Icons.Edit);
    private LabelSchema? _schema;   // what the Layout form edits
    private bool _onJson;

    public event Action<string>? Saved;

    public TemplateEditorPage(TemplateRepository repo, ConditionRepository conditions, GitHubLibraryService github, string? originalId, string json)
    {
        _repo = repo; _conditions = conditions; _github = github; _originalId = originalId;
        this.Bg(Theme.Background);
        Title = originalId is null ? "New template" : $"Edit {originalId}";

        _editor = new Editor
        {
            Text = json, FontFamily = "monospace", FontSize = 13,
            AutoSize = EditorAutoSizeOption.Disabled, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
        };
        var help = Theme.TextButton("Reference", Theme.Icons.Info);
        var helpLabel = new Label { Text = Reference, FontFamily = "monospace", FontSize = 12, IsVisible = false };
        help.Clicked += (_, _) => helpLabel.IsVisible = !helpLabel.IsVisible;
        var jsonGrid = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, RowSpacing = 8 };
        jsonGrid.Add(help, 0, 0);
        jsonGrid.Add(Theme.Card(_editor, 4), 0, 1);
        jsonGrid.Add(new ScrollView { MaximumHeightRequest = 300, Content = helpLabel }, 0, 2);
        _jsonView = jsonGrid;
        _formView = new ScrollView { Content = _form };

        _tabBuild.Clicked += (_, _) => ShowBuild();
        _tabLayout.Clicked += (_, _) => ShowLayout();
        _tabAll.Clicked += (_, _) => ShowAll();
        _tabJson.Clicked += (_, _) => ShowJson();
        var check = Theme.Outlined("Check", Theme.Icons.Check);
        check.Clicked += (_, _) => Check(out _);
        var save = Theme.FilledButton("Save", Theme.Icons.Save);
        ToolTipProperties.SetText(save, "Save on this phone (Ctrl+S)");
        save.Clicked += async (_, _) => await SaveAsync(publish: false);
        var publish = Theme.Outlined("Save & publish", Theme.Icons.CloudUpload);
        ToolTipProperties.SetText(publish, "Save on this phone and publish to the templates library (its modules go to the modules library)");
        publish.Clicked += async (_, _) => await SaveAsync(publish: true);

        var tabs = Theme.Wrap(_tabBuild, _tabLayout, _tabAll, _tabJson);
        _tabBuild.Margin = _tabLayout.Margin = _tabAll.Margin = new Thickness(0, 0, 8, 0);
        var actions = Theme.Wrap(check, publish, save);
        check.Margin = publish.Margin = new Thickness(0, 0, 8, 0);
        var top = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        top.Add(tabs, 0, 0);
        top.Add(actions, 1, 0);

        var body = new ContentView();
        var root = new Grid
        {
            Padding = 12, RowSpacing = 8,
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star) },
        };
        root.Add(top, 0, 0);
        root.Add(_result, 0, 1);
        root.Add(body, 0, 2);
        Content = root;
        _body = body;

        if (!ShowBuild()) ShowJson(); // unreadable JSON opens straight in the JSON view
    }

    private readonly ContentView _body;

    protected override void OnAppearing() { base.OnAppearing(); Shortcuts.Handler += OnShortcut; }
    protected override void OnDisappearing() { Shortcuts.Handler -= OnShortcut; base.OnDisappearing(); }
    private bool OnShortcut(string cmd) { if (cmd != Shortcuts.Save) return false; _ = SaveAsync(publish: false); return true; }

    // ------------------------------------------------------------ switching

    /// <summary>Reads the JSON into the schema the forms edit, when coming from the JSON view (or opening).</summary>
    private bool LoadSchema(string form)
    {
        if (_allNode is not null)
        {
            // leaving All settings: its JSON becomes the template the forms edit
            try { _schema = SchemaJson.Parse(_allNode.ToJsonString()); _allNode = null; return true; }
            catch (Exception ex) { Show(false, $"A setting can't be read ({ex.Message}). Fix it in All settings or JSON."); return false; }
        }
        if (!_onJson && _schema is not null) return true;
        try { _schema = SchemaJson.Parse(_editor.Text ?? ""); return true; }
        catch (Exception ex) { Show(false, $"Fix the JSON before using the {form} form: " + ex.Message); return false; }
    }

    /// <summary>Every setting of the template, from the JSON itself (so settings added later can be edited too).</summary>
    private void ShowAll()
    {
        if (_allNode is not null) return;
        string json;
        if (_onJson) json = _editor.Text ?? "";
        else json = _schema is null ? _editor.Text ?? "" : SchemaJson.Serialize(_schema);
        try { _allNode = System.Text.Json.Nodes.JsonNode.Parse(json, documentOptions: new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true }) as System.Text.Json.Nodes.JsonObject; }
        catch (Exception ex) { Show(false, "Fix the JSON first: " + ex.Message); return; }
        if (_allNode is null) { Show(false, "The template isn't a JSON object."); return; }
        _onJson = false; _onBuild = false;
        _allView.Content = new JsonFormView(_allNode);
        _body.Content = _allView;
        Highlight();
    }

    private bool ShowBuild()
    {
        if (!LoadSchema("Build")) return false;
        _onJson = false; _onBuild = true;
        _buildView.Content = new TemplateBuilderView(_schema!, _conditions.Library);
        _body.Content = _buildView;
        Highlight();
        return true;
    }

    private bool ShowLayout()
    {
        if (!LoadSchema("Layout")) return false;
        _onJson = false; _onBuild = false;
        BuildForm();
        _body.Content = _formView;
        Highlight();
        return true;
    }

    private void ShowJson()
    {
        if (_allNode is not null) { _editor.Text = _allNode.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }); _allNode = null; }
        else if (!_onJson && _schema is not null) _editor.Text = SchemaJson.Serialize(_schema);
        _onJson = true; _onBuild = false;
        _body.Content = _jsonView;
        Highlight();
    }

    private void Highlight()
    {
        // Selected view: tonal; the other: outlined. Instant, no animation.
        Style(_tabBuild, !_onJson && _allNode is null && _onBuild);
        Style(_tabLayout, !_onJson && _allNode is null && !_onBuild);
        Style(_tabAll, _allNode is not null);
        Style(_tabJson, _onJson);
        static void Style(Button b, bool on)
        {
            b.BorderWidth = on ? 0 : 1;
            var bg = on ? Theme.PrimaryContainer : (Colors.Transparent, Colors.Transparent);
            b.SetAppThemeColor(Button.BackgroundColorProperty, bg.Item1, bg.Item2);
            b.FontAttributes = on ? FontAttributes.Bold : FontAttributes.None;
        }
    }

    private string CurrentJson() =>
        _allNode is not null ? _allNode.ToJsonString() : _onJson || _schema is null ? _editor.Text ?? "" : SchemaJson.Serialize(_schema);

    // ----------------------------------------------------------- layout form

    private void BuildForm()
    {
        _form.Children.Clear();
        if (_schema is null) return;
        var s = _schema;
        var g = s.Label;
        var inv = CultureInfo.InvariantCulture;

        _form.Add(Theme.UnitToggle(BuildForm));

        // About
        var name = new Entry { Text = s.Name, Placeholder = "Template name" };
        name.TextChanged += (_, e) => s.Name = e.NewTextValue ?? "";
        var desc = new Entry { Text = s.Description, Placeholder = "Optional: shown above the form" };
        desc.TextChanged += (_, e) => s.Description = string.IsNullOrWhiteSpace(e.NewTextValue) ? null : e.NewTextValue;
        _form.Add(Theme.Card(new VerticalStackLayout
        {
            Spacing = 12,
            Children = { Theme.Field("Name", name, null, out _, required: true), Theme.Field("Description", desc, null, out _) },
        }));

        // Tape & length
        var tape = new Picker { Title = "Tape width", ItemsSource = TapeWidths.Select(w => $"{w:0.##} mm ({w / 25.4:0.###} in)").ToList() };
        var tapeIdx = Array.FindIndex(TapeWidths, w => Math.Abs(w - g.TapeWidthMm) < 0.05);
        if (tapeIdx < 0) { ((List<string>)tape.ItemsSource).Add($"{g.TapeWidthMm:0.##} mm (custom)"); tapeIdx = TapeWidths.Length; }
        tape.SelectedIndex = tapeIdx;
        tape.SelectedIndexChanged += (_, _) => { if (tape.SelectedIndex >= 0 && tape.SelectedIndex < TapeWidths.Length) g.TapeWidthMm = TapeWidths[tape.SelectedIndex]; };
        var usePrinter = new Switch { IsToggled = g.UsePrinterTapeWidth };
        usePrinter.Toggled += (_, e) => g.UsePrinterTapeWidth = e.Value;

        var auto = new RadioButton { Content = "As short as the text allows", GroupName = "len", IsChecked = g.LengthMode != "fixed" };
        var fixd = new RadioButton { Content = "Always the same length", GroupName = "len", IsChecked = g.LengthMode == "fixed" };
        var lengthHost = new VerticalStackLayout { Spacing = 12 };
        void BuildLength()
        {
            lengthHost.Children.Clear();
            if (g.LengthMode == "fixed")
                lengthHost.Add(Theme.LengthStepper("Label length", "Every label is exactly this long.",
                    () => g.FixedLengthMm, v => g.FixedLengthMm = v, 1, 5, 150));
            else
            {
                lengthHost.Add(Theme.LengthStepper("Shortest label", "Labels are never shorter than this.",
                    () => g.MinLengthMm, v => { g.MinLengthMm = v; if (g.MaxLengthMm < v) g.MaxLengthMm = v; }, 1, 3, 150));
                lengthHost.Add(Theme.LengthStepper("Longest label", "Text that would go past this is set smaller.",
                    () => g.MaxLengthMm, v => g.MaxLengthMm = Math.Max(v, g.MinLengthMm), 1, 5, 150));
            }
        }
        auto.CheckedChanged += (_, e) => { if (e.Value) { g.LengthMode = "auto"; BuildLength(); } };
        fixd.CheckedChanged += (_, e) => { if (e.Value) { g.LengthMode = "fixed"; BuildLength(); } };
        BuildLength();
        _form.Add(Theme.Card(new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                Theme.SectionTitle("Tape & length"),
                Theme.Field("Tape width", tape, "The width of the tape this template is designed for.", out _),
                SwitchRow(usePrinter, "Use the loaded tape's width when a printer is connected"),
                Theme.FieldLabel("Length"), auto, fixd, lengthHost,
            },
        }));

        // Text & margins
        var fonts = LabelFontNames.All;
        var font = new Picker { Title = "Font", ItemsSource = fonts.Select(f => f.Name).ToList() };
        font.SelectedIndex = Math.Max(0, Array.FindIndex(fonts, f => f.Id == g.EffectiveFont));
        font.SelectedIndexChanged += (_, _) => g.Font = fonts[Math.Max(0, font.SelectedIndex)].Id;
        static string Pt(double mm) => $"≈ {mm * 72 / 25.4:0.#} pt";
        _form.Add(Theme.Card(new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                Theme.SectionTitle("Text & margins"),
                Theme.Field("Font", font, "Condensed fits the most text in the least tape.", out _),
                Theme.LengthStepper("Largest text size", "Text is never bigger than this. Smaller text means shorter labels.",
                    () => g.MaxFontMm, v => { g.MaxFontMm = v; if (g.MinFontMm > v) g.MinFontMm = v; }, 0.1, 0.8, 8, Pt),
                Theme.LengthStepper("Smallest text size", "Text that doesn't fit shrinks down to this, then a warning is shown.",
                    () => g.MinFontMm, v => g.MinFontMm = Math.Min(v, g.MaxFontMm), 0.1, 0.6, 8, Pt),
                Theme.LengthStepper("Margin", "Blank border on every side of each label (and between the QR code and the text).",
                    () => g.MarginMm, v => g.MarginMm = v, 0.1, 0, 5),
                Theme.Stepper("Line spacing", "Distance between lines, relative to the text size.",
                    () => g.LineSpacing, v => g.LineSpacing = v, 0.05, 0.8, 1.6, "×", "0.00"),
            },
        }));

        // Dates
        var dateFields = s.Fields.Where(f => f.Type == FieldTypes.Date).ToList();
        if (dateFields.Count > 0)
        {
            var dates = new VerticalStackLayout { Spacing = 12, Children = { Theme.SectionTitle("Dates") } };
            foreach (var f in dateFields)
            {
                var options = DateFormats.ToList();
                if (f.Format is { } cur && !options.Contains(cur)) options.Add(cur);
                var picker = new Picker
                {
                    Title = f.DisplayLabel,
                    ItemsSource = options.Select(o => $"{DateTime.Today.ToString(o, inv)}   ({o}{(o == "yyMMdd" ? ", no separators" : "")})").ToList(),
                };
                picker.SelectedIndex = Math.Max(0, options.IndexOf(f.Format ?? "yyyy-MM-dd"));
                var field = f;
                picker.SelectedIndexChanged += (_, _) => field.Format = options[Math.Max(0, picker.SelectedIndex)];
                dates.Add(Theme.Field($"{f.DisplayLabel} format", picker, "How the date prints. The QR code always uses yyyy-MM-dd.", out _));
            }
            _form.Add(Theme.Card(dates));
        }

        // QR code
        if (s.Qr is { } qr)
        {
            var innerH = g.TapeWidthMm - 2 * (qr.EdgeMm ?? g.MarginMm);
            _form.Add(Theme.Card(new VerticalStackLayout
            {
                Spacing = 12,
                Children =
                {
                    Theme.SectionTitle("QR code"),
                    QrControls.Content(qr, _ => { }),
                    Theme.LengthStepper("Space around the QR code", "Between the label's edges and the QR code (default: the label margin).",
                        () => qr.EdgeMm ?? g.MarginMm, v => qr.EdgeMm = v, 0.1, 0, 4),
                    Theme.LengthStepper("Gap between QR code and text", "Default: the label margin.",
                        () => qr.GapMm ?? Math.Max(g.MarginMm, 0.4), v => qr.GapMm = v, 0.1, 0, 5),
                    QrControls.Placement(qr, _ => { }),
                    QrControls.Size(qr, g, _ => { }),
                },
            }));
        }

        _form.Add(Theme.Secondary("Modules, fields, repeats, numbering and lines are in Build."));
    }

    private static Grid SwitchRow(Switch sw, string text)
    {
        sw.SetAppThemeColor(Switch.OnColorProperty, Theme.Primary.L, Theme.Primary.D);
        SemanticProperties.SetDescription(sw, text);
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, MinimumHeightRequest = Theme.Touch };
        var l = Theme.Body(text);
        l.VerticalOptions = LayoutOptions.Center;
        g.Add(l, 0, 0);
        g.Add(sw, 1, 0);
        return g;
    }

    // ------------------------------------------------------- check and save

    private bool Check(out LabelSchema? schema)
    {
        schema = null;
        try { schema = SchemaJson.Parse(CurrentJson()); }
        catch (Exception ex) { Show(false, "JSON error: " + ex.Message); return false; }
        var r = SchemaValidator.Validate(schema, _conditions.Library);
        Show(r.IsValid, r.IsValid ? "Template is valid." + (r.Warnings.Count > 0 ? "\n" + r : "") : r.ToString());
        return r.IsValid;
    }

    private void Show(bool ok, string text)
    {
        _result.SetAppThemeColor(Label.TextColorProperty, ok ? Theme.Success.L : Theme.Error.L, ok ? Theme.Success.D : Theme.Error.D);
        _result.Text = text;
    }

    private async Task SaveAsync(bool publish)
    {
        if (!Check(out var schema) || schema is null) return;
        schema.Id = SchemaStore.MakeId(schema.Id);
        if (schema.Id != _originalId && _repo.Store.Exists(schema.Id)
            && !await DisplayAlertAsync("Replace template?", $"A template with id '{schema.Id}' already exists. Replace it?", "Replace", "Cancel"))
            return;

        var r = _repo.Save(schema);
        if (!r.IsValid) { Show(false, r.ToString()); return; }
        Saved?.Invoke(schema.Id);
        if (publish) await LibraryPage.PublishTemplateAsync(_github, _repo, _conditions, schema.Id);
        await Navigation.PopAsync();
    }

    private const string Reference = """
        TEMPLATE REFERENCE (schemaVersion 1)

        id, name, description
        label:
          tapeWidthMm        tape width when no printer is connected
          usePrinterTapeWidth  true = use the loaded tape's width
          lengthMode         "auto" (shortest that fits) | "fixed"
          fixedLengthMm, minLengthMm, maxLengthMm
          marginMm           blank border on every side
          maxFontMm          cap on text size; smaller = shorter labels
          minFontMm          warn below this
          lineSpacing        line height / font size (1.0-1.2)
          font               "condensed" | "sans" | "mono" | "serif"
          uniformLength      all labels as long as the longest
          cutGuides          "line" | "ticks" | "dashed" | "none"  (at the start of every label)
          cutBetween         "none" | "each" | <axis name>
          maxStripMm         split strips longer than this

        conditions: [{ ref, key, optional, enabled, default }]
          ref: a condition id from the Conditions tab
          sets become repeat axes (outermost first, in this order,
          before repeat.axes); singles are one value per batch
          optional: can be removed/added back in the form
          placeholders: {treatment}  {treatment|short}

        fields: [{ key, type, label, help, default, required,
                   min, max, maxLength, options, format }]
          type: text | integer | choice | list | date | bool
          list default: ["a","b"]   date default: "today"
          format: "000" for numbers, "yy-MM-dd" for dates

        repeat:
          axes: outermost first; last changes fastest
            { "name": "cond", "field": "conditions" }
            { "name": "rep", "from": 1, "to": "replicates", "step": 1 }
            { "name": "side", "values": ["L", "R"] }
          counter:    { "name": "n", "start": "start", "step": 1 }
          copiesEach: 2 or "copies"

        lines: [{ text, size, bold, align, showIf, forEach, id, label, toggle, visible }]
          size: relative height; align: left|center|right
          showIf: a bool field key
        qr: { content, text, showIf, sizeMm }   (square on the left)
          content: "all" (every value) | "template" (uses text) | "link" (web page with every value)

        PLACEHOLDERS
          {condition} {field} {axis} {n}  plus built-ins {index} {total} {copy} {today}
          {n:000}  {date:yy-MM-dd}  {cond|upper}  {{ and }} for braces
        """;
}
