using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LabelForge.App.UI;

/// <summary>
/// "All settings": a form made from the JSON itself, not from a fixed list, so every setting of a template or
/// condition can be changed in the app, including ones a newer LabelForge (or a hand-edited file) adds.
/// Text, numbers and yes/no get their own inputs; groups open and close; lists of groups get items to add
/// (shaped like the last one), move and remove; lists of plain values are typed one per line. Any group can
/// get a new setting, and any setting can be removed (it then takes its default).
/// </summary>
public sealed class JsonFormView : VerticalStackLayout
{
    private readonly JsonObject _root;
    private readonly HashSet<string> _open = new() { "" };   // paths of open groups (the top is always open)
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public JsonFormView(JsonObject root)
    {
        _root = root;
        Spacing = 8;
        Build();
    }

    private void Build()
    {
        Children.Clear();
        Add(Theme.Secondary("Every setting in the file, as it is saved. Groups open with a tap. A removed setting takes its default."));
        Add(ObjectRows(_root, "", depth: 0));
    }

    private View ObjectRows(JsonObject obj, string path, int depth)
    {
        var stack = new VerticalStackLayout { Spacing = 6 };
        foreach (var (key, value) in obj.ToList())
            stack.Add(Property(obj, key, value, path + "/" + key, depth));
        stack.Add(AddSetting(obj));
        return stack;
    }

    private View Property(JsonObject parent, string key, JsonNode? value, string path, int depth)
    {
        var remove = Theme.Icon(Theme.Icons.Close, $"Remove {Nice(key)}");
        remove.Clicked += (_, _) => { parent.Remove(key); Build(); };
        return value switch
        {
            JsonObject o => Group(Nice(key), path, () => ObjectRows(o, path, depth + 1), remove),
            JsonArray a when a.Count > 0 && a.All(x => x is JsonObject) || (a.Count == 0 && key is "fields" or "lines" or "conditions" or "axes" or "options" or "units")
                => Group($"{Nice(key)} ({a.Count})", path, () => ItemRows(a, path, depth + 1), remove),
            JsonArray a => Row(Nice(key), PlainList(a, v => parent[key] = v), remove),
            _ => Row(Nice(key), Value(value, v => parent[key] = v), remove),
        };
    }

    /// <summary>A list of groups: each item opens; items move, go, and new ones copy the last one's shape.</summary>
    private View ItemRows(JsonArray list, string path, int depth)
    {
        var stack = new VerticalStackLayout { Spacing = 6 };
        for (var i = 0; i < list.Count; i++)
        {
            var index = i;
            var item = list[i] as JsonObject ?? new JsonObject();
            var title = ItemTitle(item, i);
            var up = Theme.Icon(Theme.Icons.Up, $"Move {title} up");
            up.IsEnabled = i > 0;
            up.Clicked += (_, _) => { Swap(list, index, index - 1); Build(); };
            var down = Theme.Icon(Theme.Icons.Down, $"Move {title} down");
            down.IsEnabled = i < list.Count - 1;
            down.Clicked += (_, _) => { Swap(list, index, index + 1); Build(); };
            var remove = Theme.Icon(Theme.Icons.Delete, $"Remove {title}", danger: true);
            remove.Clicked += (_, _) => { list.RemoveAt(index); Build(); };
            stack.Add(Group(title, $"{path}/{i}", () => ObjectRows(item, $"{path}/{i}", depth + 1), up, down, remove));
        }
        var add = Theme.TextButton("Add an item", Theme.Icons.Add);
        add.HorizontalOptions = LayoutOptions.Start;
        add.Clicked += (_, _) =>
        {
            list.Add(list.LastOrDefault() is JsonObject last ? Blank(last) : new JsonObject());
            _open.Add($"{path}/{list.Count - 1}");
            Build();
        };
        stack.Add(add);
        return stack;
    }

    private static void Swap(JsonArray list, int a, int b)
    {
        var x = list[a]?.DeepClone();
        var y = list[b]?.DeepClone();
        list[a] = y; list[b] = x;
    }

    /// <summary>A copy of an item's shape with empty values (texts empty, numbers 0, yes/no off, lists empty).</summary>
    private static JsonObject Blank(JsonObject shape)
    {
        var o = new JsonObject();
        foreach (var (k, v) in shape)
            o[k] = v switch
            {
                JsonObject inner => Blank(inner),
                JsonArray => new JsonArray(),
                JsonValue jv when jv.TryGetValue<bool>(out _) => false,
                JsonValue jv when jv.TryGetValue<double>(out _) => 0,
                _ => "",
            };
        return o;
    }

    private static string ItemTitle(JsonObject item, int i)
    {
        foreach (var k in new[] { "name", "label", "key", "ref", "text", "value", "id" })
            if (item[k] is JsonValue v && v.ToString() is { Length: > 0 } t) return $"{i + 1}. {(t.Length > 40 ? t[..40] + "…" : t)}";
        return $"{i + 1}.";
    }

    /// <summary>A group that opens and closes; opened groups stay open while editing.</summary>
    private View Group(string title, string path, Func<View> content, params View[] tools)
    {
        var open = _open.Contains(path);
        var head = new Grid { ColumnDefinitions = { new(GridLength.Star) }, ColumnSpacing = 0 };
        var toggle = Theme.TextButton((open ? "▾ " : "▸ ") + title, null);
        toggle.HorizontalOptions = LayoutOptions.Start;
        toggle.Clicked += (_, _) => { if (!_open.Remove(path)) _open.Add(path); Build(); };
        head.Add(toggle, 0, 0);
        for (var i = 0; i < tools.Length; i++)
        {
            head.ColumnDefinitions.Add(new(GridLength.Auto));
            head.Add(tools[i], i + 1, 0);
        }
        if (!open) return head;
        var rule = new BoxView { WidthRequest = 3, CornerRadius = 1.5, HorizontalOptions = LayoutOptions.Start }.Bg(Theme.OutlineVariant);
        var body = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 10, Margin = new Thickness(8, 0, 0, 4) };
        body.Add(rule, 0, 0);
        body.Add(content(), 1, 0);
        return new VerticalStackLayout { Spacing = 4, Children = { head, body } };
    }

    private static View Row(string label, View input, View remove)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 4 };
        g.Add(new VerticalStackLayout { Spacing = 2, Children = { Theme.FieldLabel(label), input } }, 0, 0);
        remove.VerticalOptions = LayoutOptions.End;
        g.Add(remove, 1, 0);
        SemanticProperties.SetDescription(input, label);
        return g;
    }

    /// <summary>An input for one plain value, keeping its kind: yes/no, number or text (empty text = no value).</summary>
    private static View Value(JsonNode? value, Action<JsonNode?> set)
    {
        if (value is JsonValue b && b.TryGetValue<bool>(out var flag))
        {
            var box = new CheckBox { IsChecked = flag, HorizontalOptions = LayoutOptions.Start };
            box.CheckedChanged += (_, e) => set(e.Value);
            return box;
        }
        if (value is JsonValue n && n.GetValueKind() == System.Text.Json.JsonValueKind.Number)
        {
            var e = new Entry { Text = n.ToJsonString(), Keyboard = Keyboard.Numeric };
            e.TextChanged += (_, a) =>
            {
                var t = (a.NewTextValue ?? "").Trim();
                if (t.Length == 0) return; // keeps the last number until one is typed (an empty number can't be read back)
                if (long.TryParse(t, NumberStyles.Integer, Inv, out var l)) set(l);
                else if (double.TryParse(t, NumberStyles.Float, Inv, out var d)) set(d);
            };
            return e;
        }
        var text = new Entry { Text = value?.ToString() ?? "", IsSpellCheckEnabled = false };
        // an emptied text stays text (""); one that had no value goes back to none
        text.TextChanged += (_, a) => set(string.IsNullOrEmpty(a.NewTextValue) ? (value is null ? null : JsonValue.Create("")) : JsonValue.Create(a.NewTextValue));
        return text;
    }

    /// <summary>A list of plain values, one per line (so a value may hold commas). Numbers stay numbers and
    /// yes/no stays yes/no when every line is one.</summary>
    private static View PlainList(JsonArray list, Action<JsonNode?> set)
    {
        var e = new Editor
        {
            Text = string.Join("\n", list.Select(x => x is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String ? v.GetValue<string>() : x?.ToJsonString() ?? "")),
            AutoSize = EditorAutoSizeOption.TextChanges, IsSpellCheckEnabled = false, Placeholder = "one per line",
        };
        // a list of texts stays texts, even ones that look like numbers ("1", "2" as tube names)
        var texts = list.Count > 0 && list.All(x => x is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String);
        e.TextChanged += (_, a) =>
        {
            var parts = (a.NewTextValue ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var numbers = !texts && parts.Length > 0 && parts.All(p => double.TryParse(p, NumberStyles.Float, Inv, out double _));
            var flags = !texts && parts.Length > 0 && parts.All(p => p is "true" or "false");
            set(new JsonArray(parts.Select(p =>
                numbers ? (JsonNode?)JsonValue.Create(double.Parse(p, Inv))
                : flags ? JsonValue.Create(p == "true")
                : JsonValue.Create(p)).ToArray()));
        };
        return e;
    }

    /// <summary>Adds a setting to a group: its name and kind.</summary>
    private View AddSetting(JsonObject obj)
    {
        var name = new Entry { Placeholder = "new setting name", IsSpellCheckEnabled = false };
        var kind = new Picker { ItemsSource = new List<string> { "text", "number", "yes/no", "group", "list" }, SelectedIndex = 0 };
        var add = Theme.TextButton("Add", Theme.Icons.Add);
        add.Clicked += (_, _) =>
        {
            var key = (name.Text ?? "").Trim();
            if (key.Length == 0 || obj.ContainsKey(key)) return;
            obj[key] = kind.SelectedIndex switch { 1 => 0, 2 => false, 3 => new JsonObject(), 4 => new JsonArray(), _ => "" };
            Build();
        };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 6 };
        g.Add(name, 0, 0); g.Add(kind, 1, 0); g.Add(add, 2, 0);
        return g;
    }

    /// <summary>"maxLengthMm" → "Max length mm".</summary>
    private static string Nice(string key)
    {
        var words = Regex.Replace(key, "([a-z0-9])([A-Z])", "$1 $2").Replace('_', ' ').ToLowerInvariant();
        return words.Length == 0 ? key : char.ToUpperInvariant(words[0]) + words[1..];
    }
}

/// <summary>A page with <see cref="JsonFormView"/> for a whole file (a condition): Save hands the edited JSON back.</summary>
public sealed class JsonSettingsPage : ContentPage
{
    public JsonSettingsPage(string title, string json, Func<string, Task<string?>> save)
    {
        Title = title;
        this.Bg(Theme.Background);
        var node = JsonNode.Parse(json) as JsonObject ?? new JsonObject();
        var error = Theme.ErrorText();
        var saveButton = Theme.FilledButton("Save", Theme.Icons.Save);
        saveButton.Clicked += async (_, _) =>
        {
            saveButton.IsEnabled = false;
            var problem = await save(node.ToJsonString());
            saveButton.IsEnabled = true;
            Theme.ShowError(error, problem);
        };
        var cancel = Theme.TextButton("Cancel");
        cancel.Clicked += async (_, _) => await Navigation.PopAsync();
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 16, 20 + Theme.ScrollGutter, 16), Spacing = 12, MaximumWidthRequest = 820,
                Children = { error, new JsonFormView(node), Theme.Wrap(saveButton, cancel) },
            },
        };
    }
}
