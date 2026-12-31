using System.Globalization;
using System.Text.Json.Nodes;
using LabelForge.Core.Conditions;
using LabelForge.Core.Schema;
using LabDomain;

namespace LabelForge.App.UI;

/// <summary>
/// The template editor's "Build" view: the template's structure as forms instead of JSON —
/// modules (conditions) it uses, its own fields, how labels repeat and number, the text lines, and the QR code's
/// content. It edits the same <see cref="LabelSchema"/> as the Layout form and the JSON view.
/// </summary>
public sealed class TemplateBuilderView : VerticalStackLayout
{
    private readonly LabelSchema _s;
    private readonly ConditionLibrary _library;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public TemplateBuilderView(LabelSchema schema, ConditionLibrary library)
    {
        _s = schema; _library = library;
        Spacing = 16;
        Padding = new Thickness(0, 0, Theme.ScrollGutter, 16);
        Build();
    }

    private void Build()
    {
        Children.Clear();
        Add(Modules());
        Add(Fields());
        Add(Repeat());
        Add(Lines());
        Add(Qr());
        Add(Theme.Secondary("Check (top) shows what still needs fixing. Tape, length, fonts and margins are in Layout; anything else in JSON."));
    }

    // ------------------------------------------------------------ modules (conditions)

    private View Modules()
    {
        var card = Section("Modules", "The conditions this template uses, in order. A set (e.g. treatments) gives each value its own labels; a single is one value per batch. Placeholder: {key}, or {key|short}.");
        for (var i = 0; i < _s.Conditions.Count; i++)
        {
            var c = _s.Conditions[i];
            var def = _library.Find(c.Ref);
            var key = Entry(c.Key ?? "", c.EffectiveKey, v => c.Key = v.Length == 0 || v == c.Ref.Replace('-', '_') ? null : v);
            var optional = Check("Optional (can be switched off per batch)", c.Optional, v => { c.Optional = v; Build(); });
            var rows = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    Header($"{def?.DisplayName ?? c.Ref}" + (def is null ? "  (not on this phone)" : def.IsSet ? "  · set" : "  · single"), _s.Conditions, i),
                    Theme.Field("Placeholder name", key, null, out _),
                    optional,
                },
            };
            if (c.Optional) rows.Add(Check("On when a batch starts", c.Enabled, v => c.Enabled = v));
            card.Add(Theme.Card(rows, 10));
        }
        var unused = _library.All.Where(d => _s.Conditions.All(c => c.Ref != d.Id)).OrderBy(d => d.DisplayName).ToList();
        if (unused.Count > 0)
        {
            var add = new Picker { Title = "Add a module…", ItemsSource = unused.Select(d => d.DisplayName + (d.IsSet ? " (set)" : "")).ToList() };
            add.SelectedIndexChanged += (_, _) =>
            {
                if (add.SelectedIndex < 0) return;
                _s.Conditions.Add(new ConditionRef { Ref = unused[add.SelectedIndex].Id });
                Build();
            };
            card.Add(add);
        }
        else card.Add(Theme.Secondary("Every condition on this phone is used. Make more on the Conditions tab."));
        return Theme.Card(card);
    }

    // ------------------------------------------------------------ the template's own fields

    private View Fields()
    {
        var card = Section("Fields", "Inputs of this template alone (a slide number, a date, a yes/no switch). Placeholder: {key}.");
        for (var i = 0; i < _s.Fields.Count; i++)
        {
            var f = _s.Fields[i];
            var type = new Picker { ItemsSource = FieldTypes.All.ToList(), SelectedItem = f.Type };
            type.SelectedIndexChanged += (_, _) =>
            {
                if ((string)type.SelectedItem == f.Type) return;
                f.Type = (string)type.SelectedItem;
                f.Default = null; // a starting value of the old type (a list's items, a date) doesn't fit the new one
                Build();
            };
            var rows = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    Header(f.DisplayLabel, _s.Fields, i),
                    Pair(Theme.Field("Key", Entry(f.Key, "e.g. slide", v => f.Key = v), null, out _),
                         Theme.Field("Type", type, null, out _)),
                    Theme.Field("Label in the form", Entry(f.Label ?? "", f.Key, v => f.Label = Null(v)), null, out _),
                    Theme.Field("Help", Entry(f.Help ?? "", "Optional hint under the input", v => f.Help = Null(v)), null, out _),
                    Check("Required", f.Required, v => f.Required = v),
                },
            };
            switch (f.Type)
            {
                case FieldTypes.Integer:
                    rows.Add(Pair(Theme.Field("Smallest", Number(f.Min, v => f.Min = v), null, out _),
                                  Theme.Field("Largest", Number(f.Max, v => f.Max = v), null, out _)));
                    rows.Add(Theme.Field("Format", Entry(f.Format ?? "", "e.g. 000 for 007", v => f.Format = Null(v)), null, out _));
                    break;
                case FieldTypes.Choice or FieldTypes.List:
                    rows.Add(Theme.Field("Choices", Entry(string.Join(", ", f.Options ?? new()), "a, b, c", v =>
                        f.Options = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()), "Separated by commas.", out _));
                    break;
                case FieldTypes.Date:
                    rows.Add(Theme.Field("Format", Entry(f.Format ?? "", "e.g. yy-MM-dd", v => f.Format = Null(v)), null, out _));
                    break;
                case FieldTypes.Text:
                    rows.Add(Theme.Field("Longest", Number(f.MaxLength, v => f.MaxLength = v), "Characters; empty = no limit.", out _));
                    break;
            }
            if (f.Type == FieldTypes.Bool)
                rows.Add(Check("Starts switched on", f.Default is JsonValue on && on.TryGetValue<bool>(out var b) && b, v => f.Default = v ? JsonValue.Create(true) : null));
            else
                rows.Add(Theme.Field("Starts with", Entry(DefaultText(f), f.Type switch
                {
                    FieldTypes.Date => "today, or yyyy-MM-dd",
                    FieldTypes.List => "a, b (choices, by commas)",
                    FieldTypes.Integer => "a whole number",
                    _ => "",
                }, v => f.Default = ParseDefault(f, v)), null, out _));
            card.Add(Theme.Card(rows, 10));
        }
        var add = Theme.Tonal("Add a field", Theme.Icons.Add);
        add.Clicked += (_, _) =>
        {
            var n = 1;
            while (_s.Fields.Any(f => f.Key == $"field{n}")) n++;
            _s.Fields.Add(new FieldDef { Key = $"field{n}", Label = $"Field {n}" });
            Build();
        };
        card.Add(add);
        return Theme.Card(card);
    }

    private static string DefaultText(FieldDef f) => f.Default switch
    {
        null => "",
        JsonArray a => string.Join(", ", a.Select(x => x?.ToString())),
        var v => v.ToString(),
    };

    private static JsonNode? ParseDefault(FieldDef f, string v)
    {
        if (v.Length == 0) return null;
        return f.Type switch
        {
            FieldTypes.Integer => int.TryParse(v, out var n) ? JsonValue.Create(n) : null, // not a number yet: none
            FieldTypes.Bool => JsonValue.Create(v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase)),
            FieldTypes.List => new JsonArray(v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
            _ => JsonValue.Create(v),
        };
    }

    // ------------------------------------------------------------ repeat: axes, counter, copies

    private View Repeat()
    {
        var r = _s.Repeat;
        var card = Section("Labels per batch", "Sets of modules already repeat. Add more repeats here (outermost first: the last changes fastest), a running number, and copies.");
        for (var i = 0; i < r.Axes.Count; i++)
        {
            var a = r.Axes[i];
            var source = new Picker { ItemsSource = new List<string> { "A list field", "These values", "A range of numbers" } };
            source.SelectedIndex = a.Field is not null ? 0 : a.Values is not null ? 1 : 2;
            source.SelectedIndexChanged += (_, _) =>
            {
                a.Field = null; a.Values = null; a.From = null; a.To = null;
                switch (source.SelectedIndex)
                {
                    case 0: a.Field = _s.Fields.FirstOrDefault(f => f.Type == FieldTypes.List)?.Key ?? ""; break;
                    case 1: a.Values = new List<string> { "A", "B" }; break;
                    default: a.From = 1; a.To = 2; break;
                }
                Build();
            };
            var rows = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    Header($"Repeat {{{a.Name}}}", r.Axes, i),
                    Pair(Theme.Field("Name", Entry(a.Name, "e.g. rep", v => a.Name = v), "Placeholder: {name}", out _),
                         Theme.Field("Values from", source, null, out _)),
                },
            };
            if (a.Field is not null)
            {
                var lists = _s.Fields.Where(f => f.Type == FieldTypes.List).Select(f => f.Key).ToList();
                var pick = new Picker { ItemsSource = lists, SelectedItem = lists.Contains(a.Field) ? a.Field : null };
                pick.SelectedIndexChanged += (_, _) => a.Field = (string?)pick.SelectedItem;
                rows.Add(lists.Count > 0 ? Theme.Field("List field", pick, null, out _) : Theme.Secondary("Add a field of type list first."));
            }
            else if (a.Values is not null)
                rows.Add(Theme.Field("Values", Entry(string.Join(", ", a.Values), "L, R", v =>
                    a.Values = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()), "Separated by commas.", out _));
            else
                rows.Add(Pair(Theme.Field("From", Entry(a.From?.ToString() ?? "", "1 or a field", v => a.From = NumberOrField(v)), null, out _),
                              Theme.Field("To", Entry(a.To?.ToString() ?? "", "3 or a field (e.g. replicates)", v => a.To = NumberOrField(v)), null, out _)));
            card.Add(Theme.Card(rows, 10));
        }
        var addAxis = Theme.Tonal("Add a repeat", Theme.Icons.Add);
        addAxis.Clicked += (_, _) => { r.Axes.Add(new AxisDef { Name = $"r{r.Axes.Count + 1}", From = 1, To = 2 }); Build(); };
        card.Add(addAxis);

        card.Add(Check("A running number on every label", r.Counter is not null, v => { r.Counter = v ? new CounterDef { Name = "n", Start = 1 } : null; Build(); }));
        if (r.Counter is { } c)
            card.Add(Pair(Theme.Field("Name", Entry(c.Name, "n", v => c.Name = v.Length > 0 ? v : "n"), "Placeholder: {n}, or {n:000}", out _),
                          Theme.Field("Starts at", Entry(c.Start?.ToString() ?? "", "1 or a field (e.g. start)", v => c.Start = NumberOrField(v)), null, out _)));
        card.Add(Theme.Field("Copies of each label", Entry(r.CopiesEach?.ToString() ?? "", "1, or a field (e.g. copies)", v => r.CopiesEach = NumberOrField(v)), null, out _));
        return Theme.Card(card);
    }

    private static JsonNode? NumberOrField(string v) =>
        v.Length == 0 ? null : int.TryParse(v, NumberStyles.Integer, Inv, out var n) ? JsonValue.Create(n) : JsonValue.Create(v);

    // ------------------------------------------------------------ lines

    private View Lines()
    {
        var card = Section("Text lines", "What each label says, top to bottom. Insert placeholders from the list; {name|short} gives a module's short form.");
        var bools = _s.Fields.Where(f => f.Type == FieldTypes.Bool).Select(f => f.Key).ToList();
        var lists = _s.Conditions.Select(c => (c, d: _library.Find(c.Ref))).Where(x => x.d?.HasFields == true)
            .SelectMany(x => x.d!.Fields.Where(f => f.Type == FieldKinds.Items).Select(f => $"{x.c.EffectiveKey}.{f.Key}")).ToList();
        for (var i = 0; i < _s.Lines.Count; i++)
        {
            var l = _s.Lines[i];
            var text = new Entry { Text = l.Text, Placeholder = "e.g. {cell_line} D{organoid_age}", IsSpellCheckEnabled = false };
            text.TextChanged += (_, e) => l.Text = e.NewTextValue ?? "";
            var insert = new Picker { Title = "Insert a placeholder…", ItemsSource = Placeholders(l) };
            insert.SelectedIndexChanged += (_, _) =>
            {
                if (insert.SelectedItem is not string p) return;
                text.Text = (text.Text ?? "") + p;
                insert.SelectedIndex = -1;
            };
            var align = new Picker { ItemsSource = new List<string> { "left", "center", "right" }, SelectedItem = l.Align };
            align.SelectedIndexChanged += (_, _) => l.Align = (string)align.SelectedItem;
            var rows = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    Header(l.Label ?? $"Line {i + 1}", _s.Lines, i),
                    Theme.Field("Text", text, null, out _),
                    insert,
                    Pair(Theme.Field("Size", Entry(l.Size.ToString(Inv), "1", v => { if (double.TryParse(v, NumberStyles.Float, Inv, out var d) && d > 0) l.Size = d; }), "Relative to the other lines.", out _),
                         Theme.Field("Align", align, null, out _)),
                    Check("Bold", l.Bold, v => l.Bold = v),
                },
            };
            if (bools.Count > 0)
            {
                var show = new Picker { ItemsSource = new List<string> { "always" }.Concat(bools).ToList(), SelectedItem = l.ShowIf ?? "always" };
                show.SelectedIndexChanged += (_, _) => l.ShowIf = show.SelectedIndex <= 0 ? null : (string)show.SelectedItem;
                rows.Add(Theme.Field("Only when", show, "A yes/no field that switches this line on.", out _));
            }
            if (lists.Count > 0)
            {
                var each = new Picker { ItemsSource = new List<string> { "once" }.Concat(lists).ToList(), SelectedItem = l.ForEach ?? "once" };
                each.SelectedIndexChanged += (_, _) => { l.ForEach = each.SelectedIndex <= 0 ? null : (string)each.SelectedItem; Build(); };
                rows.Add(Theme.Field("Repeat for each", each, "One line per item of a multi-part module (e.g. each section); its parts are placeholders, plus {i}.", out _));
            }
            rows.Add(Check("Can be switched off in the form", l.Toggle, v => { l.Toggle = v; Build(); }));
            if (l.Toggle)
                rows.Add(Theme.Field("Switch name", Entry(l.Label ?? "", "e.g. Sections & stains", v => l.Label = Null(v)), null, out _));
            card.Add(Theme.Card(rows, 10));
        }
        var add = Theme.Tonal("Add a line", Theme.Icons.Add);
        add.Clicked += (_, _) => { _s.Lines.Add(new LineDef()); Build(); };
        card.Add(add);
        return Theme.Card(card);
    }

    /// <summary>Everything a line can print: modules, fields, repeats, the counter, built-ins (and a list's parts).</summary>
    private List<string> Placeholders(LineDef line)
    {
        var p = new List<string>();
        foreach (var c in _s.Conditions)
        {
            p.Add($"{{{c.EffectiveKey}}}");
            if (_library.Find(c.Ref) is { HasFields: false }) p.Add($"{{{c.EffectiveKey}|short}}");
        }
        p.AddRange(_s.Fields.Where(f => f.Type != FieldTypes.Bool).Select(f => $"{{{f.Key}}}"));
        p.AddRange(_s.Repeat.Axes.Select(a => $"{{{a.Name}}}"));
        if (_s.Repeat.Counter is { } c2) { p.Add($"{{{c2.Name}}}"); p.Add($"{{{c2.Name}:000}}"); }
        if (line.ForEach is { } each && each.Split('.') is [var key, var field]
            && _s.Conditions.FirstOrDefault(c => c.EffectiveKey == key) is { } cref
            && _library.Find(cref.Ref)?.Fields.FirstOrDefault(f => f.Key == field)?.Condition is { } itemId
            && _library.Find(itemId) is { } item)
        {
            p.Add("{i}");
            p.AddRange(item.Fields.Select(f => $"{{{f.Key}}}"));
        }
        p.AddRange(new[] { "{index}", "{total}", "{copy}", "{today}" });
        return p.Distinct().ToList();
    }

    // ------------------------------------------------------------ QR code

    private View Qr()
    {
        var card = Section("QR code", "A square code on the label. Its size, place and what it holds can also be changed when printing.");
        card.Add(Check("A QR code on the labels", _s.Qr is not null, v => { _s.Qr = v ? new QrDef { Content = QrDef.Contents.All } : null; Build(); }));
        if (_s.Qr is not { } q) return Theme.Card(card);
        var content = new Picker { ItemsSource = new List<string> { "All the details", "A link to a web page with the details", "Its own text", "Just its code (looked up in labtrack's repository)" } };
        content.SelectedIndex = q.Content switch { QrDef.Contents.Link => 1, QrDef.Contents.Template => 2, QrDef.Contents.Code => 3, _ => 0 };
        content.SelectedIndexChanged += (_, _) =>
        {
            q.Content = content.SelectedIndex switch { 1 => QrDef.Contents.Link, 2 => QrDef.Contents.Template, 3 => QrDef.Contents.Code, _ => QrDef.Contents.All };
            Build();
        };
        card.Add(Theme.Field("It holds", content, null, out _));
        if (q.Content == QrDef.Contents.Template)
            card.Add(Theme.Field("Text", Entry(q.Text, "e.g. {slide}|{cell_line}", v => q.Text = v), "Placeholders as in the lines.", out _));
        var bools = _s.Fields.Where(f => f.Type == FieldTypes.Bool).Select(f => f.Key).ToList();
        if (bools.Count > 0)
        {
            var show = new Picker { ItemsSource = new List<string> { "always" }.Concat(bools).ToList(), SelectedItem = q.ShowIf ?? "always" };
            show.SelectedIndexChanged += (_, _) => q.ShowIf = show.SelectedIndex <= 0 ? null : (string)show.SelectedItem;
            card.Add(Theme.Field("Only when", show, "A yes/no field that switches the code on.", out _));
        }
        return Theme.Card(card);
    }

    // ------------------------------------------------------------ helpers

    private static VerticalStackLayout Section(string title, string help) =>
        new() { Spacing = 8, Children = { Theme.SectionTitle(title), Theme.Secondary(help) } };

    /// <summary>An item's title with move up / move down / remove.</summary>
    private View Header<T>(string title, List<T> list, int index)
    {
        var up = Theme.Icon(Theme.Icons.Up, $"Move {title} up");
        up.IsEnabled = index > 0;
        up.Clicked += (_, _) => { (list[index - 1], list[index]) = (list[index], list[index - 1]); Build(); };
        var down = Theme.Icon(Theme.Icons.Down, $"Move {title} down");
        down.IsEnabled = index < list.Count - 1;
        down.Clicked += (_, _) => { (list[index + 1], list[index]) = (list[index], list[index + 1]); Build(); };
        var remove = Theme.Icon(Theme.Icons.Delete, $"Remove {title}", danger: true);
        remove.Clicked += (_, _) => { list.RemoveAt(index); Build(); };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) } };
        var l = new Label { Text = title, FontSize = 15, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation }.Fg(Theme.OnSurface);
        g.Add(l, 0, 0); g.Add(up, 1, 0); g.Add(down, 2, 0); g.Add(remove, 3, 0);
        return g;
    }

    private static Entry Entry(string text, string placeholder, Action<string> set)
    {
        var e = new Entry { Text = text, Placeholder = placeholder, IsSpellCheckEnabled = false };
        e.TextChanged += (_, a) => set((a.NewTextValue ?? "").Trim());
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
