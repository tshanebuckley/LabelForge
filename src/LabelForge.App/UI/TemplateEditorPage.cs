using LabelForge.App.Services;
using LabelForge.Core.Schema;

namespace LabelForge.App.UI;

/// <summary>Edits a template's JSON with validation and a built-in reference.</summary>
public sealed class TemplateEditorPage : ContentPage
{
    private readonly TemplateRepository _repo;
    private readonly ConditionRepository _conditions;
    private readonly string? _originalId;
    private readonly Editor _editor;
    private readonly Label _result = new() { FontSize = 13 };

    public event Action<string>? Saved;

    public TemplateEditorPage(TemplateRepository repo, ConditionRepository conditions, string? originalId, string json)
    {
        _repo = repo; _conditions = conditions; _originalId = originalId;
        this.Bg(Theme.Background);
        Title = originalId is null ? "New template" : $"Edit {originalId}";

        _editor = new Editor
        {
            Text = json,
            FontFamily = "monospace",
            FontSize = 13,
            AutoSize = EditorAutoSizeOption.Disabled,
            IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false,
        };

        var validate = Theme.Outlined("Check", Theme.Icons.Check);
        validate.Clicked += (_, _) => Check(out _);
        var save = Theme.FilledButton("Save", Theme.Icons.Save);
        ToolTipProperties.SetText(save, "Save (Ctrl+S)");
        save.Clicked += async (_, _) => await SaveAsync();
        var help = Theme.TextButton("Reference", Theme.Icons.Info);
        var helpLabel = new Label { Text = Reference, FontFamily = "monospace", FontSize = 12, IsVisible = false };
        help.Clicked += (_, _) => helpLabel.IsVisible = !helpLabel.IsVisible;

        var grid = new Grid
        {
            Padding = 12, RowSpacing = 8,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
            },
        };
        grid.Add(new HorizontalStackLayout { Spacing = 8, Children = { validate, save, help } }, 0, 0);
        grid.Add(Theme.Card(_editor, 4), 0, 1);
        grid.Add(new ScrollView { MaximumHeightRequest = 320, Content = new VerticalStackLayout { Children = { _result, helpLabel } } }, 0, 2);
        Content = grid;
    }

    protected override void OnAppearing() { base.OnAppearing(); Shortcuts.Handler += OnShortcut; }
    protected override void OnDisappearing() { Shortcuts.Handler -= OnShortcut; base.OnDisappearing(); }
    private bool OnShortcut(string cmd) { if (cmd != Shortcuts.Save) return false; _ = SaveAsync(); return true; }

    private bool Check(out LabelSchema? schema)
    {
        schema = null;
        try
        {
            schema = SchemaJson.Parse(_editor.Text ?? "");
        }
        catch (Exception ex)
        {
            Show(false, "JSON error: " + ex.Message);
            return false;
        }
        var r = SchemaValidator.Validate(schema, _conditions.Library);
        Show(r.IsValid, r.IsValid ? "Template is valid." + (r.Warnings.Count > 0 ? "\n" + r : "") : r.ToString());
        return r.IsValid;
    }

    private void Show(bool ok, string text)
    {
        _result.SetAppThemeColor(Label.TextColorProperty, ok ? Theme.Success.L : Theme.Error.L, ok ? Theme.Success.D : Theme.Error.D);
        _result.Text = text;
    }

    private async Task SaveAsync()
    {
        if (!Check(out var schema) || schema is null) return;
        schema.Id = SchemaStore.MakeId(schema.Id);
        if (schema.Id != _originalId && _repo.Store.Exists(schema.Id)
            && !await DisplayAlert("Replace template?", $"A template with id '{schema.Id}' already exists. Replace it?", "Replace", "Cancel"))
            return;

        var r = _repo.Save(schema);
        if (!r.IsValid) { Show(false, r.ToString()); return; }
        Saved?.Invoke(schema.Id);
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
          condensed          narrow font (saves ~20% length)
          uniformLength      all labels as long as the longest
          cutGuides          "ticks" | "dashed" | "none"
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
          format: "000" for numbers, "yyMMdd" for dates

        repeat:
          axes: outermost first; last changes fastest
            { "name": "cond", "field": "conditions" }
            { "name": "rep", "from": 1, "to": "replicates", "step": 1 }
            { "name": "side", "values": ["L", "R"] }
          counter:    { "name": "n", "start": "start", "step": 1 }
          copiesEach: 2 or "copies"

        lines: [{ text, size, bold, align, showIf }]
          size: relative height; align: left|center|right
          showIf: a bool field key
        qr: { text, showIf }   (square on the left of the label)

        PLACEHOLDERS
          {condition} {field} {axis} {n}  plus built-ins {index} {total} {copy} {today}
          {n:000}  {date:yyMMdd}  {cond|upper}  {{ and }} for braces
        """;
}
