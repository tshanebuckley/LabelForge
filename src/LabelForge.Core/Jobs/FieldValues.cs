using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabelForge.Core.Conditions;
using LabelForge.Core.Schema;
using LabDomain;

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

    /// <summary>Keys of optional conditions the user has removed from this batch.</summary>
    public HashSet<string> Disabled { get; } = new(StringComparer.Ordinal);

    public bool IsEnabled(string key) => !Disabled.Contains(key);

    /// <summary>Ids of toggleable template lines the user switched off.</summary>
    public HashSet<string> HiddenLines { get; } = new(StringComparer.Ordinal);

    /// <summary>A copy to change without changing this one (records are copied too).</summary>
    public FieldValues Copy()
    {
        var c = new FieldValues();
        foreach (var (key, value) in _values)
            c[key] = value switch
            {
                List<ConditionRecord> l => l.Select(r => r.Clone()).ToList(),
                ConditionRecord r => r.Clone(),
                List<string> l => l.ToList(),
                _ => value,
            };
        c.Disabled.UnionWith(Disabled);
        c.HiddenLines.UnionWith(HiddenLines);
        return c;
    }

    /// <summary>Records of a multi-field set condition (a live list the UI edits).</summary>
    public List<ConditionRecord> SetRecords(string key)
    {
        if (this[key] is List<ConditionRecord> l) return l;
        var created = new List<ConditionRecord>();
        this[key] = created;
        return created;
    }

    /// <summary>The record of a multi-field single condition.</summary>
    public ConditionRecord Record(string key)
    {
        if (this[key] is ConditionRecord r) return r;
        var created = new ConditionRecord();
        this[key] = created;
        return created;
    }

    public static string LineId(LabelSchema s, int index) => s.Lines[index].Id ?? $"line{index + 1}";

    /// <summary>Values of a set condition (a live list the UI edits).</summary>
    public List<string> SetValues(string key)
    {
        if (this[key] is List<string> l) return l;
        var created = new List<string>();
        this[key] = created;
        return created;
    }

    public static FieldValues FromDefaults(LabelSchema schema, DateTime today) => FromDefaults(schema, ConditionLibrary.Empty, today);

    public static FieldValues FromDefaults(LabelSchema schema, ConditionLibrary library, DateTime today)
    {
        var fv = new FieldValues();
        foreach (var f in schema.Fields) fv[f.Key] = DefaultFor(f, today);
        foreach (var r in schema.Conditions)
        {
            var def = library.Find(r.Ref);
            if (def is { HasFields: true })
            {
                var node = r.Default ?? def.Default;
                var records = node switch
                {
                    JsonArray a => a.OfType<JsonObject>().Select(ConditionRecord.FromJson).ToList(),
                    JsonObject o => new List<ConditionRecord> { ConditionRecord.FromJson(o) },
                    _ => new List<ConditionRecord>(),
                };
                if (records.Count == 0) records.Add(ConditionRecord.New(def, library));
                if (def.IsSet) fv[r.EffectiveKey] = records; else fv[r.EffectiveKey] = records[0];
            }
            else
            {
                var defaults = r.Default is not null ? new Condition { Default = r.Default }.DefaultValues() : def?.DefaultValues() ?? new();
                fv[r.EffectiveKey] = def is { IsSet: false } ? defaults.FirstOrDefault() ?? "" : defaults;
            }
            if (r.Optional && !r.Enabled) fv.Disabled.Add(r.EffectiveKey);
        }
        for (var i = 0; i < schema.Lines.Count; i++)
            if (schema.Lines[i].Toggle && !schema.Lines[i].Visible) fv.HiddenLines.Add(LineId(schema, i));
        return fv;
    }

    /// <summary>Writes the current condition values and on/off state back into a template's refs (for "save as template").</summary>
    public void ApplyToConditionRefs(LabelSchema schema)
    {
        foreach (var r in schema.Conditions)
        {
            r.Default = this[r.EffectiveKey] switch
            {
                List<ConditionRecord> recs => new JsonArray(recs.Select(x => (JsonNode?)x.ToJson()).ToArray()),
                ConditionRecord rec => rec.ToJson(),
                List<string> l => new JsonArray(l.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
                string s => JsonValue.Create(s),
                _ => r.Default,
            };
            if (r.Optional) r.Enabled = IsEnabled(r.EffectiveKey);
        }
        for (var i = 0; i < schema.Lines.Count; i++)
            if (schema.Lines[i].Toggle) schema.Lines[i].Visible = !HiddenLines.Contains(LineId(schema, i));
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
