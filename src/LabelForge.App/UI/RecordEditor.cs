using LabelForge.Core.Conditions;

namespace LabelForge.App.UI;

/// <summary>
/// Editors for multi-field conditions (e.g. Staining panel → Sections → Antibody stains).
/// A list editor shows one card per record with a live preview of how it prints, move up/down,
/// remove, and an Add button (disabled at the maximum). Each card holds a form of the record's fields;
/// list fields nest another list editor, indented.
/// </summary>
public sealed class RecordListEditor : VerticalStackLayout
{
    private readonly ConditionDef _def;
    private readonly List<ConditionRecord> _items;
    private readonly ConditionLibrary _lib;
    private readonly int? _max;
    private readonly int _min;
    private readonly int _depth;
    private readonly VerticalStackLayout _cards = new() { Spacing = 8 };
    private readonly Button _add;

    public event Action? Changed;

    public RecordListEditor(ConditionDef def, List<ConditionRecord> items, ConditionLibrary lib, int min, int? max, int depth, string? addLabel = null)
    {
        _def = def; _items = items; _lib = lib; _min = min; _max = max; _depth = depth;
        Spacing = 8;
        _add = Theme.Tonal(addLabel ?? $"Add {def.DisplayName.ToLowerInvariant()}", Theme.Icons.Add);
        _add.HorizontalOptions = LayoutOptions.Start;
        _add.Clicked += (_, _) =>
        {
            _items.Add(ConditionRecord.New(_def, _lib, _items));
            Rebuild();
            Changed?.Invoke();
        };
        Add(_cards);
        Add(_add);
        Rebuild();
    }

    private void Rebuild()
    {
        _cards.Children.Clear();
        for (var i = 0; i < _items.Count; i++)
        {
            var index = i;
            var rec = _items[i];
            var title = Theme.SectionTitle($"{_def.DisplayName} {i + 1}");
            title.FontSize = _depth == 0 ? 16 : 15;
            var preview = Theme.Secondary("", 13);
            void UpdatePreview()
            {
                var text = RecordRenderer.Render(_def, rec, _lib, detail: false);
                preview.Text = text.Length == 0 ? "Prints as: (empty)" : "Prints as: " + text;
            }
            UpdatePreview();

            var up = Theme.Icon(Theme.Icons.Up, $"Move {_def.DisplayName} {i + 1} up");
            up.IsEnabled = i > 0; up.Opacity = up.IsEnabled ? 1 : 0.3;
            up.Clicked += (_, _) => { (_items[index - 1], _items[index]) = (_items[index], _items[index - 1]); Rebuild(); Changed?.Invoke(); };
            var down = Theme.Icon(Theme.Icons.Down, $"Move {_def.DisplayName} {i + 1} down");
            down.IsEnabled = i < _items.Count - 1; down.Opacity = down.IsEnabled ? 1 : 0.3;
            down.Clicked += (_, _) => { (_items[index + 1], _items[index]) = (_items[index], _items[index + 1]); Rebuild(); Changed?.Invoke(); };
            var remove = Theme.Icon(Theme.Icons.Delete, $"Remove {_def.DisplayName} {i + 1}", danger: true);
            remove.IsEnabled = _items.Count > _min; remove.Opacity = remove.IsEnabled ? 1 : 0.3;
            remove.Clicked += (_, _) => { _items.RemoveAt(index); Rebuild(); Changed?.Invoke(); };

            // Title on top; the move/delete buttons sit beside it when there's room and wrap below it when there
            // isn't (nested cards on a phone), so the title never gets squeezed into a narrow column.
            title.LineBreakMode = LineBreakMode.NoWrap;
            var actions = new HorizontalStackLayout { Spacing = 0, Children = { up, down, remove } };
            var titleRow = new FlexLayout
            {
                Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End, // title grows to fill its line; buttons end up on the right
                AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            };
            titleRow.Children.Add(title);
            titleRow.Children.Add(actions);
            FlexLayout.SetGrow((BindableObject)title, 1);
            FlexLayout.SetShrink((BindableObject)title, 0);
            FlexLayout.SetShrink((BindableObject)actions, 0);
            var head = new VerticalStackLayout { Spacing = 0, Children = { titleRow, preview } };

            var form = new RecordForm(_def, rec, _lib, _depth);
            form.Changed += () => { UpdatePreview(); Changed?.Invoke(); };

            var card = new Border
            {
                Padding = new Thickness(12, 8, 8, 12), StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
                Content = new VerticalStackLayout { Spacing = 8, Children = { head, form } },
            }.Bg(_depth % 2 == 0 ? Theme.SurfaceVariant : Theme.Surface).WithStroke(Theme.OutlineVariant);
            _cards.Add(card);
        }
        if (_items.Count == 0) _cards.Add(Theme.Secondary($"No {_def.DisplayName.ToLowerInvariant()} yet."));

        var full = _max is int m && _items.Count >= m;
        _add.IsEnabled = !full;
        _add.Opacity = full ? 0.5 : 1;
        if (full) ToolTipProperties.SetText(_add, $"At most {_max}");
    }
}

/// <summary>The fields of one record: text boxes (with suggestions), dropdowns, and nested lists.</summary>
public sealed class RecordForm : FlexLayout
{
    private const string OtherItem = "Other…";
    private readonly List<View> _simpleFields = new();
    private int _columns;
    public event Action? Changed;

    /// <summary>1 column on a phone held upright, 2 on wider screens, 3-4 on a docked monitor.</summary>
    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        var cols = width switch { < 420 => 1, < 700 => 2, < 1000 => 3, _ => 4 };
        if (cols == _columns || width <= 0) return;
        _columns = cols;
        foreach (var v in _simpleFields)
            FlexLayout.SetBasis((BindableObject)v, new Microsoft.Maui.Layouts.FlexBasis(1f / cols - 0.001f, true));
    }

    public RecordForm(ConditionDef def, ConditionRecord rec, ConditionLibrary lib, int depth)
    {
        Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap;
        AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Start;

        foreach (var f in def.Fields)
        {
            if (f.Type == FieldKinds.Items)
            {
                var child = f.Condition is null ? null : lib.Find(f.Condition);
                View content = child is null
                    ? new Label { Text = $"Missing condition '{f.Condition}'." }.Fg(Theme.Error)
                    : NestedList(child, rec, f, lib, depth);
                var block = new VerticalStackLayout
                {
                    Spacing = 6, Margin = new Thickness(0, 8, 0, 0),
                    Children = { Theme.FieldLabel(f.DisplayLabel + (f.MaxItems is int mx ? $"  (up to {mx})" : "")), content },
                };
                FlexLayout.SetBasis((BindableObject)block, new Microsoft.Maui.Layouts.FlexBasis(1, true)); // full width
                Children.Add(block);
                continue;
            }

            var control = f.Type switch
            {
                FieldKinds.Dropdown => DropdownControl(f, rec),
                FieldKinds.Date => DateControl(f, rec),
                _ => TextControl(f, rec), // text and number
            };
            var stack = new VerticalStackLayout
            {
                Spacing = 2, Margin = new Thickness(0, 0, 12, 6),
                Children = { Theme.FieldLabel(f.DisplayLabel, f.Required), control },
            };
            _simpleFields.Add(stack);
            Children.Add(stack);
        }
    }

    private View NestedList(ConditionDef child, ConditionRecord rec, ConditionField f, ConditionLibrary lib, int depth)
    {
        var editor = new RecordListEditor(child, rec.Items(f.Key), lib, f.MinItems, f.MaxItems, depth + 1, $"Add {child.DisplayName.ToLowerInvariant()}");
        editor.Changed += () => Changed?.Invoke();
        // Indent nested lists with a coloured rule so the hierarchy is visible.
        var rule = new BoxView { WidthRequest = 3 }.Bg(Theme.PrimaryContainer);
        var g = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 10 };
        g.Add(rule, 0, 0);
        g.Add(editor, 1, 0);
        return g;
    }

    private View TextControl(ConditionField f, ConditionRecord rec)
    {
        var isNumber = f.Type == FieldKinds.Number;
        var current = rec.Text(f.Key);
        if (isNumber && f.Prefix is { Length: > 0 } p && current.StartsWith(p)) current = current[p.Length..]; // "1:500" → 500
        var entry = new Entry
        {
            Text = current, Placeholder = f.Placeholder ?? "", MaxLength = f.MaxLength ?? int.MaxValue,
            Keyboard = isNumber ? Keyboard.Numeric : Keyboard.Default,
        };
        SemanticProperties.SetDescription(entry, f.DisplayLabel);
        entry.TextChanged += (_, a) => { rec.Values[f.Key] = (a.NewTextValue ?? "").Trim(); Changed?.Invoke(); };
        View box = isNumber ? Theme.Prefixed(f.Prefix, entry, null) : entry;
        if (isNumber && f.Units.Count > 0) box = WithUnitPicker(f, rec, box);
        if (f.Options.Count == 0) return box;

        // Suggestions without clutter: a list button next to the box opens the known values.
        var pick = Theme.Icon(Theme.Icons.List, $"Choose a {f.DisplayLabel.ToLowerInvariant()}");
        pick.Clicked += async (_, _) =>
        {
            var page = Application.Current?.Windows.FirstOrDefault()?.Page;
            if (page is null) return;
            var shown = f.Options.Select(o => isNumber ? ConditionDef.PrefixedPublic(o.Value, f.Prefix) : o.Value).ToArray();
            var choice = await page.DisplayActionSheetAsync(f.DisplayLabel, "Cancel", null, shown);
            var i = Array.IndexOf(shown, choice);
            if (i >= 0) entry.Text = f.Options[i].Value;
        };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        g.Add(box, 0, 0);
        g.Add(pick, 1, 0);
        return g;
    }

    /// <summary>Number + unit picker side by side (e.g. 10 [µM ▾], 3 [dpi ▾]). The unit is stored as "{key}_unit".</summary>
    private View WithUnitPicker(ConditionField f, ConditionRecord rec, View numberBox)
    {
        var names = f.Units.Select(u => string.IsNullOrEmpty(u.Short) || u.Short == u.Value ? u.Value : $"{u.Short} ({u.Value})").ToList();
        var picker = new Picker { ItemsSource = names, Title = $"{f.DisplayLabel} unit", MinimumWidthRequest = 96 };
        SemanticProperties.SetDescription(picker, $"{f.DisplayLabel} unit");
        var i = f.Units.FindIndex(u => u.Value == rec.Text(f.UnitKey));
        picker.SelectedIndex = i >= 0 ? i : 0;
        if (i < 0) rec.Values[f.UnitKey] = f.Units[0].Value;
        picker.SelectedIndexChanged += (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            rec.Values[f.UnitKey] = f.Units[picker.SelectedIndex].Value;
            Changed?.Invoke();
        };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 6 };
        g.Add(numberBox, 0, 0);
        g.Add(picker, 1, 0);
        return g;
    }

    /// <summary>A date picker with a clear button; empty until a date is chosen. Stored as yyyy-MM-dd.</summary>
    private View DateControl(ConditionField f, ConditionRecord rec)
    {
        var current = rec.Text(f.Key);
        var has = DateTime.TryParseExact(current, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                                         System.Globalization.DateTimeStyles.None, out var d);
        var picker = new DatePicker { Date = has ? d : DateTime.Today, Format = "yyyy-MM-dd", IsVisible = has };
        SemanticProperties.SetDescription(picker, f.DisplayLabel);
        var set = Theme.TextButton("Set date", Theme.Icons.Add);
        set.IsVisible = !has;
        var clear = Theme.Icon(Theme.Icons.Close, $"Clear {f.DisplayLabel.ToLowerInvariant()}");
        clear.IsVisible = has;
        void Store(DateTime? value)
        {
            rec.Values[f.Key] = value?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "";
            picker.IsVisible = clear.IsVisible = value is not null;
            set.IsVisible = value is null;
            Changed?.Invoke();
        }
        picker.DateSelected += (_, a) => Store(a.NewDate);
        set.Clicked += (_, _) => { picker.Date = DateTime.Today; Store(DateTime.Today); };
        clear.Clicked += (_, _) => Store(null);
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 4 };
        g.Add(picker, 0, 0);
        g.Add(set, 0, 0);
        g.Add(clear, 1, 0);
        return g;
    }

    private View DropdownControl(ConditionField f, ConditionRecord rec)
    {
        var items = f.Options.Select(o => string.IsNullOrEmpty(o.Short) || o.Short == o.Value ? o.Value : $"{o.Value} ({o.Short})").ToList();
        if (f.AllowCustom) items.Add(OtherItem);
        var picker = new Picker { ItemsSource = items, Title = f.DisplayLabel };
        SemanticProperties.SetDescription(picker, f.DisplayLabel);
        var other = new Entry { Placeholder = $"Type a {f.DisplayLabel.ToLowerInvariant()}", MaxLength = f.MaxLength ?? int.MaxValue };

        var current = rec.Text(f.Key);
        var idx = f.Options.FindIndex(o => o.Value == current);
        if (idx >= 0) picker.SelectedIndex = idx;
        else if (current.Length > 0 && f.AllowCustom) { picker.SelectedIndex = items.Count - 1; other.Text = current; }
        other.IsVisible = f.AllowCustom && picker.SelectedIndex == items.Count - 1;

        picker.SelectedIndexChanged += (_, _) =>
        {
            var i = picker.SelectedIndex;
            var isOther = f.AllowCustom && i == items.Count - 1;
            other.IsVisible = isOther;
            rec.Values[f.Key] = isOther ? other.Text ?? "" : i >= 0 && i < f.Options.Count ? f.Options[i].Value : "";
            if (isOther) other.Focus();
            Changed?.Invoke();
        };
        other.TextChanged += (_, a) => { rec.Values[f.Key] = a.NewTextValue ?? ""; Changed?.Invoke(); };
        return new VerticalStackLayout { Spacing = 4, Children = { picker, other } };
    }
}
