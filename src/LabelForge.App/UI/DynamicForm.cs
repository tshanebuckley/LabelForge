using LabelForge.Core.Jobs;
using LabelForge.Core.Schema;

namespace LabelForge.App.UI;

/// <summary>
/// Builds an input form from a template's field list. Every control writes straight into
/// <see cref="Values"/> and raises <see cref="Changed"/>; controls are added in field order,
/// so Tab moves through them in order on a docked keyboard.
/// </summary>
public sealed class DynamicForm : VerticalStackLayout
{
    public FieldValues Values { get; }
    public event Action? Changed;

    public DynamicForm(LabelSchema schema, FieldValues values)
    {
        Values = values;
        Spacing = 4;
        Padding = new Thickness(0, 0, 0, 12);

        if (schema.Fields.Count == 0)
            Add(new Label { Text = "This template has no inputs.", TextColor = Colors.Gray });

        foreach (var f in schema.Fields)
        {
            Add(new Label
            {
                Text = f.DisplayLabel + (f.Required ? " *" : ""),
                FontAttributes = FontAttributes.Bold,
                Margin = new Thickness(0, 8, 0, 0),
            });
            if (!string.IsNullOrWhiteSpace(f.Help))
                Add(new Label { Text = f.Help, FontSize = 12, TextColor = Colors.Gray });
            Add(BuildControl(f));
        }
    }

    private View BuildControl(FieldDef f)
    {
        switch (f.Type)
        {
            case FieldTypes.Integer:
            {
                var range = (f.Min, f.Max) switch
                {
                    (int a, int b) => $"{a} – {b}",
                    (int a, null) => $"≥ {a}",
                    (null, int b) => $"≤ {b}",
                    _ => "whole number",
                };
                var e = new Entry { Text = (Values[f.Key] as int?)?.ToString() ?? "", Keyboard = Keyboard.Numeric, Placeholder = range };
                e.TextChanged += (_, a) =>
                {
                    Values[f.Key] = int.TryParse(a.NewTextValue, out var i) ? i : null;
                    Changed?.Invoke();
                };
                return e;
            }

            case FieldTypes.Choice:
            {
                var options = f.Options ?? new();
                var p = new Picker { ItemsSource = options.Select(o => o.Length == 0 ? "(none)" : o).ToList(), Title = f.DisplayLabel };
                p.SelectedIndex = Math.Max(0, options.IndexOf(Values[f.Key] as string ?? ""));
                p.SelectedIndexChanged += (_, _) =>
                {
                    Values[f.Key] = p.SelectedIndex >= 0 ? options[p.SelectedIndex] : "";
                    Changed?.Invoke();
                };
                return p;
            }

            case FieldTypes.List:
            {
                var list = Values[f.Key] as List<string> ?? new();
                var count = new Label { FontSize = 12, TextColor = Colors.Gray, Text = CountText(list.Count) };
                var ed = new Editor
                {
                    Text = string.Join("\n", list),
                    HeightRequest = 120,
                    Placeholder = "One entry per line",
                    AutoSize = EditorAutoSizeOption.Disabled,
                };
                ed.TextChanged += (_, a) =>
                {
                    var items = FieldValues.SplitLines(a.NewTextValue ?? "");
                    Values[f.Key] = items;
                    count.Text = CountText(items.Count);
                    Changed?.Invoke();
                };
                return new VerticalStackLayout { Spacing = 2, Children = { ed, count } };
            }

            case FieldTypes.Date:
            {
                var d = new DatePicker { Date = Values[f.Key] as DateTime? ?? DateTime.Today, Format = "yyyy-MM-dd" };
                d.DateSelected += (_, a) => { Values[f.Key] = a.NewDate.Date; Changed?.Invoke(); };
                var today = new Button { Text = "Today", Padding = new Thickness(10, 0) };
                today.Clicked += (_, _) => d.Date = DateTime.Today;
                return new HorizontalStackLayout { Spacing = 8, Children = { d, today } };
            }

            case FieldTypes.Bool:
            {
                var cb = new CheckBox { IsChecked = Values[f.Key] is true };
                cb.CheckedChanged += (_, a) => { Values[f.Key] = a.Value; Changed?.Invoke(); };
                var lbl = new Label { Text = "Yes", VerticalOptions = LayoutOptions.Center };
                return new HorizontalStackLayout { Children = { cb, lbl } };
            }

            default: // text
            {
                var e = new Entry { Text = Values[f.Key] as string ?? "", MaxLength = f.MaxLength ?? int.MaxValue };
                e.TextChanged += (_, a) => { Values[f.Key] = a.NewTextValue ?? ""; Changed?.Invoke(); };
                return e;
            }
        }
    }

    private static string CountText(int n) => n == 1 ? "1 entry" : $"{n} entries";
}
