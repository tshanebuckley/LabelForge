using System.Globalization;
using LabelForge.Core.Conditions;
using LabDomain;

namespace LabelForge.App.UI;

/// <summary>
/// The condition editor's "Parts": a multi-field condition (a module whose every value is a small record, e.g. a
/// stain = target, dilution, host, colour; a section = position + its stains). Edits the condition's fields, how a
/// value prints on the label and in the QR code, the separator, and the most values. With no parts, the condition
/// is a plain list of values (the Values card).
/// </summary>
public sealed class ConditionPartsView : VerticalStackLayout
{
    private readonly Condition _def;
    private readonly ConditionLibrary _library;
    private static readonly string[] Types = { FieldKinds.Text, FieldKinds.Dropdown, FieldKinds.Number, FieldKinds.Date, FieldKinds.Items };
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Raised when the condition gains or loses its parts (the Values card shows only without).</summary>
    public event Action? PartsChanged;

    public ConditionPartsView(Condition def, ConditionLibrary library)
    {
        _def = def; _library = library;
        Spacing = 8;
        Build();
    }

    private void Build()
    {
        Children.Clear();
        Add(Theme.SectionTitle("Parts"));
        Add(Theme.Secondary("Give each value several parts to make a module, e.g. a stain = target, dilution, host and colour. Without parts, the condition is a plain list of values."));
        for (var i = 0; i < _def.Fields.Count; i++) Add(Theme.Card(Part(_def.Fields[i], i), 10));
        var add = Theme.Tonal("Add a part", Theme.Icons.Add);
        add.Clicked += (_, _) =>
        {
            var had = _def.HasFields;
            var n = 1;
            while (_def.Fields.Any(f => f.Key == $"part{n}")) n++;
            _def.Fields.Add(new Field { Key = $"part{n}", Label = $"Part {n}" });
            Build();
            if (!had) PartsChanged?.Invoke();
        };
        Add(add);
        if (!_def.HasFields) return;

        var keys = string.Join(" ", _def.Fields.Select(f => $"{{{f.Key}}}"));
        Add(Theme.Field("On the label", Entry(_def.Format ?? "", keys, v => _def.Format = Null(v)), "How one value prints, e.g. {target}-{color}. Empty: the parts with spaces.", out _));
        Add(Theme.Field("In the QR code", Entry(_def.DetailFormat ?? "", "same as on the label", v => _def.DetailFormat = Null(v)), "The full form, e.g. {target} {dilution} {host} {color}.", out _));
        Add(Pair(Theme.Field("Between values", Entry(_def.Joiner, ", ", v => _def.Joiner = v.Length > 0 ? v : ", ", trim: false), "Spaces count, e.g. \" | \" between stains", out _),
                 Theme.Field("Most values", Number(_def.MaxItems, v => _def.MaxItems = v), "Empty: no limit.", out _)));
    }

    private View Part(Field f, int index)
    {
        var type = new Picker { ItemsSource = Types.Select(TypeName).ToList(), SelectedIndex = Math.Max(0, Array.IndexOf(Types, f.Type)) };
        type.SelectedIndexChanged += (_, _) => { f.Type = Types[Math.Max(0, type.SelectedIndex)]; Build(); };
        var rows = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                Header(f.DisplayLabel, index),
                Pair(Theme.Field("Key", Entry(f.Key, "e.g. target", v => f.Key = v), $"Placeholder: {{{f.Key}}}", out _),
                     Theme.Field("Type", type, null, out _)),
                Theme.Field("Label in the form", Entry(f.Label ?? "", f.Key, v => f.Label = Null(v)), null, out _),
                Check("Required", f.Required, v => f.Required = v),
            },
        };
        switch (f.Type)
        {
            case FieldKinds.Dropdown or FieldKinds.Text:
                rows.Add(Theme.Field(f.Type == FieldKinds.Dropdown ? "Choices" : "Suggestions",
                    Entry(string.Join(", ", f.Options.Select(o => o.Short is { Length: > 0 } s ? $"{o.Value}={s}" : o.Value)), "Red, Green=Grn",
                        v => f.Options = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Select(x => x.Split('=', 2) is [var val, var sh] ? new Choice { Value = val.Trim(), Short = sh.Trim() } : new Choice { Value = x }).ToList()),
                    "Separated by commas; value=short for a short form.", out _));
                if (f.Type == FieldKinds.Dropdown)
                {
                    rows.Add(Check("Allow values that aren't in the list", f.AllowCustom, v => f.AllowCustom = v));
                    rows.Add(Check("Each value in a list gets a different choice (e.g. positions L/M/R)", f.Unique, v => f.Unique = v));
                }
                else rows.Add(Theme.Field("Longest", Number(f.MaxLength, v => f.MaxLength = v), "Characters; empty = no limit.", out _));
                break;
            case FieldKinds.Number:
                rows.Add(Pair(Theme.Field("Before the number", Entry(f.Prefix ?? "", "e.g. 1:", v => f.Prefix = Null(v)), "On the label and in the QR code.", out _),
                              Theme.Field("Units", Entry(string.Join(", ", f.Units.Select(o => o.Short is { Length: > 0 } s ? $"{o.Value}={s}" : o.Value)), "days post infection=dpi",
                                  v => f.Units = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                      .Select(x => x.Split('=', 2) is [var val, var sh] ? new Choice { Value = val.Trim(), Short = sh.Trim() } : new Choice { Value = x }).ToList()),
                                  "Optional; unit=short. The first is the default.", out _)));
                break;
            case FieldKinds.Date:
                rows.Add(Theme.Field("Format on the label", Entry(f.Format ?? "", "yy-MM-dd", v => f.Format = Null(v)), "The QR code always uses yyyy-MM-dd.", out _));
                break;
            case FieldKinds.Items:
                var others = _library.All.Where(c => c.Id != _def.Id && c.HasFields).OrderBy(c => c.DisplayName).ToList();
                var pick = new Picker { ItemsSource = others.Select(c => c.DisplayName).ToList(), SelectedIndex = others.FindIndex(c => c.Id == f.Condition) };
                pick.SelectedIndexChanged += (_, _) => { if (pick.SelectedIndex >= 0) f.Condition = others[pick.SelectedIndex].Id; };
                rows.Add(others.Count > 0
                    ? Theme.Field("A list of", pick, "Another module with parts, e.g. a section holds stains.", out _)
                    : Theme.Secondary("Make the module it holds first (a condition with parts, e.g. Stain)."));
                rows.Add(Pair(Theme.Field("At least", Number(f.MinItems == 0 ? null : (int)f.MinItems, v => f.MinItems = (uint)(v ?? 0)), null, out _),
                              Theme.Field("At most", Number(f.MaxItems, v => f.MaxItems = v), null, out _)));
                break;
        }
        rows.Add(Theme.Field("Tag in the QR code", Entry(f.DetailLabel ?? "", f.DisplayLabel + ":", v => f.DetailLabel = v.Length == 0 ? null : v == "-" ? "" : v),
            "Empty: \"Label: value\". A dash: the value alone. Short tags keep the code small.", out _));
        return rows;
    }

    private static string TypeName(string t) => t switch
    {
        FieldKinds.Dropdown => "Pick from a list",
        FieldKinds.Number => "Number",
        FieldKinds.Date => "Date",
        FieldKinds.Items => "A list of another module",
        _ => "Text",
    };

    private View Header(string title, int index)
    {
        var list = _def.Fields;
        var up = Theme.Icon(Theme.Icons.Up, $"Move {title} up");
        up.IsEnabled = index > 0;
        up.Clicked += (_, _) => { (list[index - 1], list[index]) = (list[index], list[index - 1]); Build(); };
        var down = Theme.Icon(Theme.Icons.Down, $"Move {title} down");
        down.IsEnabled = index < list.Count - 1;
        down.Clicked += (_, _) => { (list[index + 1], list[index]) = (list[index], list[index + 1]); Build(); };
        var remove = Theme.Icon(Theme.Icons.Delete, $"Remove {title}", danger: true);
        remove.Clicked += (_, _) => { list.RemoveAt(index); Build(); if (list.Count == 0) PartsChanged?.Invoke(); };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) } };
        g.Add(new Label { Text = title, FontSize = 15, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurface), 0, 0);
        g.Add(up, 1, 0); g.Add(down, 2, 0); g.Add(remove, 3, 0);
        return g;
    }

    private static Entry Entry(string text, string placeholder, Action<string> set, bool trim = true)
    {
        var e = new Entry { Text = text, Placeholder = placeholder, IsSpellCheckEnabled = false };
        e.TextChanged += (_, a) => set(trim ? (a.NewTextValue ?? "").Trim() : a.NewTextValue ?? "");
        return e;
    }

    private static Entry Number(int? value, Action<int?> set)
    {
        var e = new Entry { Text = value?.ToString(Inv), Keyboard = Keyboard.Numeric };
        e.TextChanged += (_, a) => set(int.TryParse(a.NewTextValue, NumberStyles.Integer, Inv, out var n) ? n : null);
        return e;
    }

    private static View Check(string text, bool value, Action<bool> set)
    {
        var box = new CheckBox { IsChecked = value, VerticalOptions = LayoutOptions.Center };
        box.CheckedChanged += (_, e) => set(e.Value);
        SemanticProperties.SetDescription(box, text);
        return new HorizontalStackLayout { Spacing = 4, Children = { box, new Label { Text = text, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface) } };
    }

    private static Grid Pair(View a, View b)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 12 };
        g.Add(a, 0, 0); g.Add(b, 1, 0);
        return g;
    }

    private static string? Null(string v) => v.Length == 0 ? null : v;
}
