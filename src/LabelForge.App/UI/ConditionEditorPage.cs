using System.Text.Json.Nodes;
using LabelForge.App.Services;
using LabelForge.Core.Conditions;
using LabDomain;

namespace LabelForge.App.UI;

/// <summary>Form editor for one condition (a module): name, set/single, dropdown/free text, values or parts,
/// defaults, limits. Save keeps it on this phone; Save &amp; publish also sends it to the linked modules library.</summary>
public sealed class ConditionEditorPage : ContentPage
{
    private readonly ConditionRepository _repo;
    private readonly GitHubLibraryService _github;
    private readonly Condition _def;
    private readonly bool _isNew;

    private readonly Entry _name = new() { Placeholder = "e.g. Treatment" };
    private readonly Label _idLine = Theme.Secondary("");
    private readonly Entry _description = new() { Placeholder = "Optional: shown above the condition in the form" };
    private readonly RadioButton _kindSet = new() { Content = "Set: each value gets its own labels", GroupName = "kind" };
    private readonly RadioButton _kindSingle = new() { Content = "Single: one value for the whole batch", GroupName = "kind" };
    private readonly RadioButton _inputDropdown = new() { Content = "Pick from a list", GroupName = "input" };
    private readonly RadioButton _inputText = new() { Content = "Type it (the list becomes suggestions)", GroupName = "input" };
    private readonly Switch _allowCustom = new();
    private readonly VerticalStackLayout _allowCustomRow = new();
    private readonly Switch _required = new();
    private readonly Entry _maxLength = new() { Keyboard = Keyboard.Numeric, Placeholder = "No limit", WidthRequest = 120, HorizontalOptions = LayoutOptions.Start };
    private readonly VerticalStackLayout _optionRows = new() { Spacing = 4 };
    private readonly VerticalStackLayout _defaultsHost = new() { Spacing = 4 };
    private readonly List<Choice> _options;
    private readonly HashSet<string> _defaults;
    private readonly Border _errorBox;
    private readonly VerticalStackLayout _errorLines;

    public ConditionEditorPage(ConditionRepository repo, GitHubLibraryService github, Condition def, bool isNew)
    {
        _repo = repo; _github = github; _def = def; _isNew = isNew;
        Title = isNew ? "New condition" : $"Edit {def.DisplayName}";
        this.Bg(Theme.Background);
        _errorBox = Theme.Notice(error: true, out _errorLines);

        _options = def.Options.Select(o => new Choice { Value = o.Value, Short = o.Short }).ToList();
        _defaults = new HashSet<string>(def.DefaultValues());

        _name.Text = def.Name;
        _name.TextChanged += (_, _) => UpdateIdLine();
        _description.Text = def.Description;
        _kindSet.IsChecked = def.IsSet;
        _kindSingle.IsChecked = !def.IsSet;
        _inputDropdown.IsChecked = def.Input == ConditionInputs.Dropdown;
        _inputText.IsChecked = def.Input == ConditionInputs.Text;
        _allowCustom.IsToggled = def.AllowCustom;
        _required.IsToggled = def.Required;
        _maxLength.Text = def.MaxLength?.ToString();
        foreach (var sw in new[] { _allowCustom, _required }) sw.SetAppThemeColor(Switch.OnColorProperty, Theme.Primary.L, Theme.Primary.D);

        _kindSet.CheckedChanged += (_, _) => RebuildDefaults();
        _inputDropdown.CheckedChanged += (_, _) => _allowCustomRow.IsVisible = _inputDropdown.IsChecked;
        _allowCustomRow.Add(SwitchRow(_allowCustom, "Allow values that aren't in the list"));
        _allowCustomRow.IsVisible = _inputDropdown.IsChecked;

        var addOption = Theme.Tonal("Add value", Theme.Icons.Add);
        addOption.Clicked += (_, _) => { _options.Add(new Choice { Value = "" }); RebuildOptions(focusLast: true); };

        var save = Theme.FilledButton("Save", Theme.Icons.Save);
        ToolTipProperties.SetText(save, "Save on this phone");
        save.Clicked += async (_, _) => await SaveAsync(publish: false);
        var publish = Theme.Outlined("Save & publish", Theme.Icons.CloudUpload);
        ToolTipProperties.SetText(publish, "Save on this phone and publish to the modules library");
        publish.Clicked += async (_, _) => await SaveAsync(publish: true);
        var all = Theme.TextButton("All settings…", Theme.Icons.Settings);
        ToolTipProperties.SetText(all, "Every setting of this condition, including ones this form doesn't show");
        all.Clicked += async (_, _) => await Navigation.PushAsync(new JsonSettingsPage($"All settings: {(_name.Text ?? "").Trim()}",
            ConditionStore.Serialize(BuildCurrent()), async json =>
            {
                Condition c;
                try { c = ConditionStore.Parse(json); }
                catch (Exception ex) { return "A setting can't be read: " + ex.Message; }
                var r = _repo.Save(c);
                if (!r.IsValid) return string.Join("\n", r.Errors);
                await Navigation.PopAsync(); // the settings page
                await Navigation.PopAsync(); // this editor: saved
                return null;
            }));
        var cancel = Theme.TextButton("Cancel");
        cancel.Clicked += async (_, _) => await Navigation.PopAsync();

        var parts = new ConditionPartsView(def, repo.Library);
        var valuesCard = Theme.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Theme.SectionTitle("Values"),
                Theme.Secondary("The list offered in the form. A short form (optional) is what {key|short} prints, e.g. Vehicle → Veh, to keep labels short."),
                _optionRows,
                addOption,
            },
        });
        var form = new VerticalStackLayout
        {
            Padding = new Thickness(20, 16, 20 + Theme.ScrollGutter, 16), Spacing = 16, MaximumWidthRequest = 820,
            Children =
            {
                _errorBox,
                Theme.Card(parts),
                Theme.Card(new VerticalStackLayout
                {
                    Spacing = 16,
                    Children =
                    {
                        Theme.Field("Name", _name, null, out _, required: true),
                        _idLine,
                        Theme.Field("Description", _description, null, out _),
                    },
                }),
                Theme.Card(new VerticalStackLayout
                {
                    Spacing = 8,
                    Children =
                    {
                        Theme.SectionTitle("How it's used"),
                        _kindSet, _kindSingle,
                        Theme.SectionTitle("How values are entered"),
                        _inputDropdown, _inputText, _allowCustomRow,
                    },
                }),
                valuesCard,
                Theme.Card(new VerticalStackLayout
                {
                    Spacing = 8,
                    Children = { Theme.SectionTitle("Starts with"), _defaultsHost },
                }),
                Theme.Card(new VerticalStackLayout
                {
                    Spacing = 12,
                    Children =
                    {
                        Theme.SectionTitle("Rules"),
                        SwitchRow(_required, "Required (a set needs at least one value; a single needs a value)"),
                        Theme.Field("Maximum length (characters)", _maxLength, "Longer values are rejected unless their short form fits.", out _),
                    },
                }),
                Theme.Wrap(save, publish, all, cancel),
            },
        };
        Content = new ScrollView { Content = form };
        valuesCard.IsVisible = !def.HasFields; // a module with parts has records, not a list of values
        parts.PartsChanged += () => { valuesCard.IsVisible = !def.HasFields; RebuildDefaults(); };

        UpdateIdLine();
        RebuildOptions();
    }

    private void UpdateIdLine()
    {
        var id = _isNew ? ConditionStore.MakeId(string.IsNullOrWhiteSpace(_name.Text) ? "condition" : _name.Text) : _def.Id;
        _idLine.Text = $"Placeholder in templates: {{{id}}}  ·  short form: {{{id}|short}}";
    }

    private static Grid SwitchRow(Switch sw, string text)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, MinimumHeightRequest = Theme.Touch };
        g.Add(Theme.Body(text), 0, 0);
        ((Label)g.Children[0]).VerticalOptions = LayoutOptions.Center;
        g.Add(sw, 1, 0);
        SemanticProperties.SetDescription(sw, text);
        return g;
    }

    private void RebuildOptions(bool focusLast = false)
    {
        _optionRows.Children.Clear();
        Entry? last = null;
        for (var i = 0; i < _options.Count; i++)
        {
            var index = i;
            var o = _options[i];
            var value = new Entry { Text = o.Value, Placeholder = "Value" };
            var shortForm = new Entry { Text = o.Short, Placeholder = "Short" };
            SemanticProperties.SetDescription(value, $"Value {index + 1}");
            SemanticProperties.SetDescription(shortForm, $"Short form for value {index + 1}");
            value.TextChanged += (_, a) =>
            {
                var old = _options[index].Value;
                _options[index].Value = a.NewTextValue ?? "";
                if (_defaults.Remove(old)) _defaults.Add(_options[index].Value);
                RebuildDefaults();
            };
            shortForm.TextChanged += (_, a) => _options[index].Short = string.IsNullOrWhiteSpace(a.NewTextValue) ? null : a.NewTextValue;
            var up = Theme.Icon(Theme.Icons.Up, $"Move {o.Value} up"); up.IsEnabled = i > 0; up.Opacity = i > 0 ? 1 : 0.3;
            up.Clicked += (_, _) => { (_options[index - 1], _options[index]) = (_options[index], _options[index - 1]); RebuildOptions(); };
            var down = Theme.Icon(Theme.Icons.Down, $"Move {o.Value} down"); down.IsEnabled = i < _options.Count - 1; down.Opacity = down.IsEnabled ? 1 : 0.3;
            down.Clicked += (_, _) => { (_options[index + 1], _options[index]) = (_options[index], _options[index + 1]); RebuildOptions(); };
            var del = Theme.Icon(Theme.Icons.Delete, $"Remove {o.Value}", danger: true);
            del.Clicked += (_, _) => { _defaults.Remove(_options[index].Value); _options.RemoveAt(index); RebuildOptions(); };

            var row = new Grid
            {
                ColumnDefinitions = { new(new GridLength(2, GridUnitType.Star)), new(new GridLength(1, GridUnitType.Star)), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) },
                ColumnSpacing = 6,
            };
            row.Add(value, 0, 0); row.Add(shortForm, 1, 0); row.Add(up, 2, 0); row.Add(down, 3, 0); row.Add(del, 4, 0);
            _optionRows.Add(row);
            last = value;
        }
        if (_options.Count == 0) _optionRows.Add(Theme.Secondary("No values yet."));
        RebuildDefaults();
        if (focusLast) last?.Focus();
    }

    private void RebuildDefaults()
    {
        _defaultsHost.Children.Clear();
        var values = _options.Select(o => o.Value).Where(v => v.Length > 0).Distinct().ToList();
        _defaults.IntersectWith(values);
        if (values.Count == 0) { _defaultsHost.Add(Theme.Secondary("Add values above to choose what the form starts with.")); return; }

        if (_kindSet.IsChecked)
        {
            _defaultsHost.Add(Theme.Secondary("Ticked values are already in the list when a new batch starts."));
            foreach (var v in values)
            {
                var cb = new CheckBox { IsChecked = _defaults.Contains(v) };
                cb.SetAppThemeColor(CheckBox.ColorProperty, Theme.Primary.L, Theme.Primary.D);
                cb.CheckedChanged += (_, a) => { if (a.Value) _defaults.Add(v); else _defaults.Remove(v); };
                SemanticProperties.SetDescription(cb, $"Start with {v}");
                _defaultsHost.Add(new HorizontalStackLayout { Children = { cb, new Label { Text = v, VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurface) } });
            }
        }
        else
        {
            var items = new List<string> { "(nothing selected)" };
            items.AddRange(values);
            var picker = new Picker { ItemsSource = items, Title = "Starting value" };
            var current = _defaults.FirstOrDefault();
            picker.SelectedIndex = current is null ? 0 : Math.Max(0, items.IndexOf(current));
            picker.SelectedIndexChanged += (_, _) =>
            {
                _defaults.Clear();
                if (picker.SelectedIndex > 0) _defaults.Add(items[picker.SelectedIndex]);
            };
            _defaultsHost.Add(Theme.Field("Starting value", picker, null, out _));
        }
    }

    /// <summary>The condition as the form now has it: the condition itself with the form's values applied.</summary>
    private Condition BuildCurrent()
    {
        var c = ConditionStore.Parse(ConditionStore.Serialize(_def));
        c.Id = _isNew ? _repo.Store.UniqueId(_name.Text ?? "") : _def.Id;
        c.Name = (_name.Text ?? "").Trim();
        c.Description = string.IsNullOrWhiteSpace(_description.Text) ? null : _description.Text.Trim();
        c.Kind = _kindSet.IsChecked ? ConditionKinds.Set : ConditionKinds.Single;
        c.Input = _inputDropdown.IsChecked ? ConditionInputs.Dropdown : ConditionInputs.Text;
        c.AllowCustom = _inputText.IsChecked || _allowCustom.IsToggled;
        c.Required = _required.IsToggled;
        c.MaxLength = int.TryParse(_maxLength.Text, out var ml) && ml > 0 ? ml : null;
        c.Options = _options.Where(o => !string.IsNullOrWhiteSpace(o.Value))
                            .Select(o => new Choice { Value = o.Value.Trim(), Short = string.IsNullOrWhiteSpace(o.Short) ? null : o.Short.Trim() }).ToList();
        c.Fields = c.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Key)).ToList();
        var ordered = c.Options.Select(o => o.Value).Where(_defaults.Contains).ToList();
        if (!c.HasFields)
            c.Default = c.IsSet
                ? new JsonArray(ordered.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray())
                : JsonValue.Create(ordered.FirstOrDefault() ?? "");
        return c;
    }

    private async Task SaveAsync(bool publish)
    {
        // Start from the condition itself (parts edited in place by the Parts card, and every setting this form
        // doesn't show, e.g. prefixes or ones from a newer version), then apply the form.
        var c = BuildCurrent();
        var r = _repo.Save(c);
        _errorLines.Children.Clear();
        if (!r.IsValid)
        {
            _errorBox.IsVisible = true;
            _errorLines.Add(new Label { Text = "Please fix:", FontAttributes = FontAttributes.Bold }.Fg(Theme.OnErrorContainer));
            foreach (var e in r.Errors) _errorLines.Add(new Label { Text = "• " + e }.Fg(Theme.OnErrorContainer));
            return;
        }
        if (publish) await LibraryPage.PublishConditionAsync(_github, _repo, c.Id);
        await Navigation.PopAsync();
    }
}
