using LabelForge.Core.Conditions;
using LabelForge.Core.Jobs;
using LabelForge.Core.Schema;
using LabDomain;

namespace LabelForge.App.UI;

/// <summary>
/// The template's own inputs (project, replicates, first number, date…), generated from its field list.
/// Each control has a visible label, optional help, and its own error line. Controls are added in field
/// order, so Tab moves through them in order on a docked keyboard.
/// </summary>
public sealed class DynamicForm : VerticalStackLayout
{
    private readonly Dictionary<string, Label> _errors = new();
    private readonly List<ConditionSection> _listEditors = new();

    public FieldValues Values { get; }
    public event Action? Changed;

    public DynamicForm(LabelSchema schema, FieldValues values, IEnumerable<string>? skipKeys = null)
    {
        Values = values;
        Spacing = 16;
        var skip = new HashSet<string>(skipKeys ?? Array.Empty<string>());

        foreach (var f in schema.Fields)
        {
            if (skip.Contains(f.Key)) continue; // shown elsewhere (e.g. the QR switch in "On the label")
            if (f.Type == FieldTypes.List)
            {
                // Legacy list fields get the same row editor as set conditions (no free-text blocks).
                var def = new Condition
                {
                    Id = f.Key, Name = f.DisplayLabel, Kind = ConditionKinds.Set, Input = ConditionInputs.Text,
                    Options = (f.Options ?? new()).Select(o => new Choice { Value = o }).ToList(),
                    MaxLength = f.MaxLength, Required = f.Required, Description = f.Help,
                };
                if (values[f.Key] is not List<string>) values[f.Key] = new List<string>();
                var editor = new ConditionSection(def, f.Key, values, removable: false);
                editor.Changed += () => Changed?.Invoke();
                _listEditors.Add(editor);
                Add(editor);
                continue;
            }

            var control = BuildControl(f);
            var block = Theme.Field(f.DisplayLabel, control, f.Help, out var err, f.Required);
            _errors[f.Key] = err;
            Add(block);
        }
    }

    public void ShowErrors(IReadOnlyDictionary<string, string> errors)
    {
        foreach (var (key, label) in _errors) Theme.ShowError(label, errors.TryGetValue(key, out var m) ? m : null);
        foreach (var e in _listEditors) e.ShowError(errors.TryGetValue(e.Key, out var m) ? m : null);
    }

    private View BuildControl(FieldDef f)
    {
        switch (f.Type)
        {
            case FieldTypes.Integer:
            {
                // Stepper: −  [value]  +   (works with touch, mouse and keyboard; ±1 within min/max)
                var entry = new Entry { Text = (Values[f.Key] as int?)?.ToString() ?? "", Keyboard = Keyboard.Numeric, HorizontalTextAlignment = TextAlignment.Center, MinimumWidthRequest = 80 };
                var minus = Theme.Icon("", $"Decrease {f.DisplayLabel}");   // remove
                var plus = Theme.Icon(Theme.Icons.Add, $"Increase {f.DisplayLabel}");
                void Step(int d)
                {
                    var v = (Values[f.Key] as int? ?? f.Min ?? 0) + d;
                    if (f.Min is int mn) v = Math.Max(mn, v);
                    if (f.Max is int mx) v = Math.Min(mx, v);
                    entry.Text = v.ToString();
                }
                minus.Clicked += (_, _) => Step(-1);
                plus.Clicked += (_, _) => Step(+1);
                entry.TextChanged += (_, a) =>
                {
                    Values[f.Key] = int.TryParse(a.NewTextValue, out var i) ? i : null;
                    Changed?.Invoke();
                };
                var range = (f.Min, f.Max) switch
                {
                    (int a, int b) => $"{a}–{b}",
                    (int a, null) => $"at least {a}",
                    (null, int b) => $"up to {b}",
                    _ => "",
                };
                var row = Theme.Wrap(minus, entry, plus);
                if (range.Length > 0) row.Children.Add(new Label { Text = range, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(8, 0, 0, 0) }.Fg(Theme.OnSurfaceVariant));
                return row;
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

            case FieldTypes.Date:
            {
                var d = new DatePicker { Date = Values[f.Key] as DateTime? ?? DateTime.Today, Format = "yyyy-MM-dd" };
                d.DateSelected += (_, a) => { if (a.NewDate is { } nd) Values[f.Key] = nd.Date; Changed?.Invoke(); };
                var today = Theme.TextButton("Today");
                today.Clicked += (_, _) => d.Date = DateTime.Today;
                return new HorizontalStackLayout { Spacing = 8, Children = { d, today } };
            }

            case FieldTypes.Bool:
            {
                var sw = new Switch { IsToggled = Values[f.Key] is true, VerticalOptions = LayoutOptions.Center };
                sw.SetAppThemeColor(Switch.OnColorProperty, Theme.Primary.L, Theme.Primary.D);
                var state = new Label { Text = sw.IsToggled ? "On" : "Off", VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurfaceVariant);
                sw.Toggled += (_, a) => { Values[f.Key] = a.Value; state.Text = a.Value ? "On" : "Off"; Changed?.Invoke(); };
                return new HorizontalStackLayout { Spacing = 8, MinimumHeightRequest = Theme.Touch, Children = { sw, state } };
            }

            default: // text
            {
                var e = new Entry { Text = Values[f.Key] as string ?? "", MaxLength = f.MaxLength ?? int.MaxValue };
                if (f.MaxLength is not int max) { e.TextChanged += (_, a) => { Values[f.Key] = a.NewTextValue ?? ""; Changed?.Invoke(); }; return e; }
                var counter = new Label { HorizontalOptions = LayoutOptions.End, FontSize = 12 }.Fg(Theme.OnSurfaceVariant);
                void Count() => counter.Text = $"{(e.Text ?? "").Length}/{max}";
                Count();
                e.TextChanged += (_, a) => { Values[f.Key] = a.NewTextValue ?? ""; Count(); Changed?.Invoke(); };
                return new VerticalStackLayout { Spacing = 2, Children = { e, counter } };
            }
        }
    }
}
