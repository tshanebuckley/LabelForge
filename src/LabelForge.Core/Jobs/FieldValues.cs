using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabelForge.Core.Schema;

namespace LabelForge.Core.Jobs;

/// <summary>
/// The values a user entered in the generated form, keyed by field key.
/// Stored types: text/choice → string, integer → int?, list → List&lt;string&gt;, date → DateTime, bool → bool.
/// </summary>
public sealed class FieldValues
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

    public object? this[string key]
    {
        get => _values.TryGetValue(key, out var v) ? v : null;
        set => _values[key] = value;
    }

    public IReadOnlyDictionary<string, object?> All => _values;

    public static FieldValues FromDefaults(LabelSchema schema, DateTime today)
    {
        var fv = new FieldValues();
        foreach (var f in schema.Fields) fv[f.Key] = DefaultFor(f, today);
        return fv;
    }

    public static object? DefaultFor(FieldDef f, DateTime today)
    {
        var d = f.Default;
        switch (f.Type)
        {
            case FieldTypes.Integer:
                return TryInt(d, out var i) ? i : null;
            case FieldTypes.Bool:
                return d is JsonValue bv && bv.TryGetValue<bool>(out var b) && b;
            case FieldTypes.Date:
                if (d is JsonValue dv && dv.TryGetValue<string>(out var ds) && !string.Equals(ds, "today", StringComparison.OrdinalIgnoreCase)
                    && DateTime.TryParse(ds, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                    return dt.Date;
                return today.Date;
            case FieldTypes.List:
                if (d is JsonArray arr)
                    return arr.Select(n => n?.ToString() ?? "").Where(s => s.Length > 0).ToList();
                if (d is JsonValue lv && lv.TryGetValue<string>(out var ls))
                    return SplitLines(ls);
                return new List<string>();
            case FieldTypes.Choice:
                if (d is JsonValue cv && cv.TryGetValue<string>(out var cs)) return cs;
                return f.Options?.FirstOrDefault() ?? "";
            default:
                return d is JsonValue tv ? tv.ToString() : "";
        }
    }

    /// <summary>Converts the current value back into a JSON default, so a filled-in form can be saved as a new template.</summary>
    public static JsonNode? ToDefaultNode(FieldDef f, object? value) => value switch
    {
        null => null,
        int i => JsonValue.Create(i),
        bool b => JsonValue.Create(b),
        DateTime => JsonValue.Create("today"), // dates almost always mean "the day you print"
        List<string> list => new JsonArray(list.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
        string s => JsonValue.Create(s),
        _ => JsonValue.Create(value.ToString()),
    };

    public static List<string> SplitLines(string text) =>
        text.Replace("\r", "").Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

    public static bool TryInt(JsonNode? node, out int value)
    {
        value = 0;
        if (node is not JsonValue v) return false;
        if (v.GetValueKind() == JsonValueKind.Number) { value = v.GetValue<int>(); return true; }
        return v.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
