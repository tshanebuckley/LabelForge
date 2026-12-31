using LabelForge.Core.Conditions;
using LabelForge.Core.Jobs;
using LabDomain;

namespace LabelForge.App.UI;

/// <summary>
/// One condition as its own card.
///  • Set: one row per value (with move up/down and remove), quick-add chips for known values,
///    and an "Add" box for typed or custom values. Every value produces its own labels.
///  • Single: one value for the batch, picked from a dropdown (with "Other…" if custom values are allowed)
///    or typed, with suggestions.
/// Optional conditions show a remove button; removed ones can be added back from the page.
/// </summary>
public sealed class ConditionSection : ContentView
{
    private const string OtherItem = "Other…";
    private const int ChipLimit = 12; // above this many known values, use a dropdown instead of chips

    private readonly Condition _def;
    private readonly string _key;
    private readonly FieldValues _values;
    private readonly bool _removable;
    private readonly VerticalStackLayout _rows = new() { Spacing = 4 };
    private readonly FlexLayout _chips = Theme.Wrap();
    private readonly Label _error = Theme.ErrorText();
    private readonly Label _count = new() { FontSize = 13 };
    private readonly VerticalStackLayout _body = new() { Spacing = 8 };

    public event Action? Changed;
    public event Action<string>? RemoveRequested;

    public string Key => _key;

    private readonly ConditionLibrary _lib;

    public ConditionSection(Condition def, string key, FieldValues values, bool removable, string? titleOverride = null, ConditionLibrary? library = null)
    {
        _def = def; _key = key; _values = values; _removable = removable; _lib = library ?? ConditionLibrary.Empty;

        var title = Theme.SectionTitle(titleOverride ?? def.DisplayName);
        var kind = Theme.Tag(def.IsSet ? "Set" : "Single", accent: def.IsSet);
        _count.Fg(Theme.OnSurfaceVariant);
        var header = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        kind.Margin = new Thickness(8, 0, 0, 0);
        var titleRow = Theme.Wrap(title, kind); // wraps instead of squeezing long names
        var titleBlock = new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                titleRow,
                Theme.Secondary(def.IsSet
                    ? (def.HasFields ? $"Each {def.DisplayName.ToLowerInvariant()} gets its own labels." : "Each value gets its own labels.")
                    : "One value for the whole batch."),
            },
        };
        header.Add(titleBlock, 0, 0);
        if (removable)
        {
            var remove = Theme.Icon(Theme.Icons.Delete, $"Remove {def.DisplayName} from this batch", danger: true);
            remove.Clicked += (_, _) => RemoveRequested?.Invoke(_key);
            header.Add(remove, 1, 0);
        }
        if (!string.IsNullOrWhiteSpace(def.Description)) _body.Add(Theme.Secondary(def.Description));

        if (def.HasFields) BuildRecordEditor();
        else if (def.IsSet) BuildSetEditor();
        else BuildSingleEditor();
        _body.Add(_error);

        Content = Theme.Card(new VerticalStackLayout { Spacing = 10, Children = { header, _body } });
    }

    public void ShowError(string? message) => Theme.ShowError(_error, message);

    /// <summary>Extra content at the bottom of the card (e.g. the condition's text style on the label).</summary>
    public void AddFooter(View view) => _body.Add(view);

    // --------------------------------------------------------- multi-field

    private void BuildRecordEditor()
    {
        if (_def.IsSet)
        {
            var list = _values.SetRecords(_key);
            void Count() => _count.Text = list.Count == 1 ? $"1 {_def.DisplayName.ToLowerInvariant()}" : $"{list.Count} × {_def.DisplayName.ToLowerInvariant()}";
            var editor = new RecordListEditor(_def, list, _lib, min: 1, max: _def.MaxItems, depth: 0);
            editor.Changed += () => { Count(); Changed?.Invoke(); };
            Count();
            _body.Add(_count);
            _body.Add(editor);
        }
        else
        {
            var form = new RecordForm(_def, _values.Record(_key), _lib, depth: 0);
            form.Changed += () => Changed?.Invoke();
            _body.Add(form);
        }
    }

    // ------------------------------------------------------------------ set

    private List<string> Items => _values.SetValues(_key);

    private void BuildSetEditor()
    {
        _body.Add(_count);
        _body.Add(_rows);

        var canType = _def.Input == ConditionInputs.Text || _def.AllowCustom;
        var known = _def.Options.Select(o => o.Value).ToList();

        if (known.Count > ChipLimit && _def.Input == ConditionInputs.Dropdown)
        {
            // Long lists: a dropdown of the remaining values plus an Add button.
            var picker = new Picker { Title = $"Choose a {_def.DisplayName.ToLowerInvariant()}" };
            var add = Theme.Tonal("Add", Theme.Icons.Add);
            void RefreshPicker() => picker.ItemsSource = known.Where(v => !Items.Contains(v)).ToList();
            add.Clicked += (_, _) =>
            {
                if (picker.SelectedItem is string v) { AddValue(v); RefreshPicker(); }
            };
            _rowsChanged += RefreshPicker;
            RefreshPicker();
            _body.Add(Row(picker, add));
        }
        else if (known.Count > 0)
        {
            _body.Add(Theme.Secondary(canType && _def.Input == ConditionInputs.Text ? "Suggestions" : "Tap to add"));
            _body.Add(_chips);
        }

        if (canType)
        {
            var entry = new Entry
            {
                Placeholder = _def.Input == ConditionInputs.Text ? $"Type a {_def.DisplayName.ToLowerInvariant()}" : "Other value",
                MaxLength = _def.MaxLength ?? int.MaxValue,
                ReturnType = ReturnType.Done,
            };
            SemanticProperties.SetDescription(entry, $"New {_def.DisplayName} value");
            var add = Theme.Tonal("Add", Theme.Icons.Add);
            void Commit()
            {
                var v = (entry.Text ?? "").Trim();
                if (v.Length == 0) return;
                if (Items.Contains(v)) { ShowError($"'{v}' is already in the list."); return; }
                AddValue(v);
                entry.Text = "";
                entry.Focus();
            }
            entry.Completed += (_, _) => Commit(); // Enter on a docked keyboard
            add.Clicked += (_, _) => Commit();
            _body.Add(Row(entry, add));
        }

        RebuildRows();
    }

    private event Action? _rowsChanged;

    private void AddValue(string v)
    {
        Items.Add(v);
        RebuildRows();
        Changed?.Invoke();
    }

    private void RebuildRows()
    {
        _rows.Children.Clear();
        var items = Items;
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var value = items[i];
            var shortForm = _def.ShortFor(value);

            View valueView;
            if (_def.Input == ConditionInputs.Text)
            {
                var e = new Entry { Text = value, MaxLength = _def.MaxLength ?? int.MaxValue };
                SemanticProperties.SetDescription(e, $"{_def.DisplayName} {index + 1}");
                e.TextChanged += (_, a) => { if (index < Items.Count) { Items[index] = a.NewTextValue ?? ""; Changed?.Invoke(); } };
                valueView = e;
            }
            else
            {
                var text = new Label { Text = value, FontSize = 16, VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurface);
                text.LineBreakMode = LineBreakMode.WordWrap;
                if (shortForm == value) valueView = text;
                else
                {
                    var tag = Theme.Tag($"label: {shortForm}");
                    tag.Margin = new Thickness(8, 2, 0, 2);
                    var wrap = Theme.Wrap(text, tag);
                    wrap.VerticalOptions = LayoutOptions.Center;
                    valueView = wrap;
                }
            }

            var up = Theme.Icon(Theme.Icons.Up, $"Move {value} up");
            up.IsEnabled = index > 0;
            up.Opacity = index > 0 ? 1 : 0.3;
            up.Clicked += (_, _) => Move(index, -1);
            var down = Theme.Icon(Theme.Icons.Down, $"Move {value} down");
            down.IsEnabled = index < items.Count - 1;
            down.Opacity = down.IsEnabled ? 1 : 0.3;
            down.Clicked += (_, _) => Move(index, +1);
            var remove = Theme.Icon(Theme.Icons.Delete, $"Remove {value}", danger: true);
            remove.Clicked += (_, _) =>
            {
                Items.RemoveAt(index);
                RebuildRows();
                Changed?.Invoke();
            };

            var row = new Grid
            {
                ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) },
                Padding = new Thickness(12, 0, 0, 0),
                MinimumHeightRequest = Theme.Touch,
            };
            row.Bg(Theme.SurfaceVariant);
            row.Add(valueView, 0, 0);
            row.Add(up, 1, 0);
            row.Add(down, 2, 0);
            row.Add(remove, 3, 0);
            _rows.Add(new Border
            {
                Content = row, StrokeThickness = 0, Padding = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            }.Bg(Theme.SurfaceVariant));
        }

        if (items.Count == 0)
            _rows.Add(Theme.Secondary(_def.Required ? "No values yet. Add at least one." : "No values yet."));

        _count.Text = items.Count switch { 0 => "", 1 => "1 value", var n => $"{n} values" };
        RebuildChips();
        _rowsChanged?.Invoke();
    }

    private void Move(int index, int delta)
    {
        var items = Items;
        var j = index + delta;
        if (j < 0 || j >= items.Count) return;
        (items[index], items[j]) = (items[j], items[index]);
        RebuildRows();
        Changed?.Invoke();
    }

    private void RebuildChips()
    {
        _chips.Children.Clear();
        foreach (var o in _def.Options.Where(o => !Items.Contains(o.Value)))
        {
            var chip = Theme.Chip(o.Value);
            SemanticProperties.SetDescription(chip, $"Add {o.Value}");
            chip.Clicked += (_, _) => AddValue(o.Value);
            _chips.Children.Add(chip);
        }
        _chips.IsVisible = _chips.Children.Count > 0;
    }

    // --------------------------------------------------------------- single

    private void BuildSingleEditor()
    {
        var current = _values[_key] as string ?? "";
        if (_def.Input == ConditionInputs.Dropdown)
        {
            var items = _def.Options.Select(o => string.IsNullOrEmpty(o.Short) || o.Short == o.Value ? o.Value : $"{o.Value}  ({o.Short})").ToList();
            if (_def.AllowCustom) items.Add(OtherItem);
            var picker = new Picker { Title = $"Choose a {_def.DisplayName.ToLowerInvariant()}", ItemsSource = items };
            SemanticProperties.SetDescription(picker, _def.DisplayName);
            var other = new Entry { Placeholder = $"Type a {_def.DisplayName.ToLowerInvariant()}", MaxLength = _def.MaxLength ?? int.MaxValue };
            SemanticProperties.SetDescription(other, $"Other {_def.DisplayName}");

            var idx = _def.Options.FindIndex(o => o.Value == current);
            if (idx >= 0) picker.SelectedIndex = idx;
            else if (current.Length > 0 && _def.AllowCustom) { picker.SelectedIndex = items.Count - 1; other.Text = current; }
            other.IsVisible = _def.AllowCustom && picker.SelectedIndex == items.Count - 1 && items[^1] == OtherItem;

            picker.SelectedIndexChanged += (_, _) =>
            {
                var i = picker.SelectedIndex;
                var isOther = _def.AllowCustom && i == items.Count - 1;
                other.IsVisible = isOther;
                _values[_key] = isOther ? (other.Text ?? "") : i >= 0 && i < _def.Options.Count ? _def.Options[i].Value : "";
                if (isOther) other.Focus();
                Changed?.Invoke();
            };
            other.TextChanged += (_, a) => { _values[_key] = a.NewTextValue ?? ""; Changed?.Invoke(); };
            _body.Add(picker);
            _body.Add(other);
        }
        else
        {
            var isNumber = _def.Input == ConditionInputs.Number;
            var entry = new Entry
            {
                Text = isNumber && _def.Prefix is { Length: > 0 } p && current.StartsWith(p) ? current[p.Length..] : current,
                Placeholder = isNumber ? "Number" : $"Type a {_def.DisplayName.ToLowerInvariant()}",
                MaxLength = _def.MaxLength ?? int.MaxValue,
                Keyboard = isNumber ? Keyboard.Numeric : Keyboard.Default,
            };
            SemanticProperties.SetDescription(entry, _def.DisplayName);
            entry.TextChanged += (_, a) => { _values[_key] = (a.NewTextValue ?? "").Trim(); Changed?.Invoke(); };
            _body.Add(isNumber ? Theme.Prefixed(_def.Prefix, entry, _def.DetailPrefix) : entry);
            if (_def.Options.Count > 0)
            {
                _body.Add(Theme.Secondary("Suggestions"));
                foreach (var o in _def.Options)
                {
                    var chip = Theme.Chip(isNumber ? _def.Display(o.Value) : o.Value, icon: null);
                    chip.Clicked += (_, _) => entry.Text = o.Value;
                    _chips.Children.Add(chip);
                }
                _body.Add(_chips);
            }
        }
    }

    private static Grid Row(View main, View action)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        g.Add(main, 0, 0);
        g.Add(action, 1, 0);
        return g;
    }
}
