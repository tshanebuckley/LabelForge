using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace LabelForge.Core.Conditions;

public static class ConditionKinds
{
    /// <summary>A list of values; every value produces its own labels (it multiplies the batch).</summary>
    public const string Set = "set";

    /// <summary>One value for the whole batch (e.g. the stain used).</summary>
    public const string Single = "single";
}

public static class ConditionInputs
{
    /// <summary>Values are typed; options (if any) are offered as quick-add suggestions.</summary>
    public const string Text = "text";

    /// <summary>Values are picked from <see cref="ConditionDef.Options"/>; typing new ones only if AllowCustom.</summary>
    public const string Dropdown = "dropdown";

    /// <summary>A number typed with a numeric keypad; printed with <see cref="ConditionDef.Prefix"/> (e.g. "d" → d45).</summary>
    public const string Number = "number";
}

/// <summary>
/// An experimental condition, defined once and reused by any number of templates
/// (e.g. "Treatment", "Genotype", "Timepoint", "Stain"). Stored as JSON in the conditions folder.
/// </summary>
public sealed class ConditionDef
{
    /// <summary>Settings this version doesn't know (e.g. from a newer LabelForge): kept as they are on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    /// <summary><see cref="ConditionKinds.Set"/> or <see cref="ConditionKinds.Single"/>.</summary>
    public string Kind { get; set; } = ConditionKinds.Set;

    /// <summary><see cref="ConditionInputs.Text"/> or <see cref="ConditionInputs.Dropdown"/>.</summary>
    public string Input { get; set; } = ConditionInputs.Dropdown;

    /// <summary>Known values, each with an optional short form for tight labels ({key|short}).</summary>
    public List<ConditionOption> Options { get; set; } = new();

    /// <summary>For dropdowns: may the user add values that aren't in <see cref="Options"/>?</summary>
    public bool AllowCustom { get; set; } = true;

    /// <summary>Starting value(s): an array for sets, a string for singles.</summary>
    public JsonNode? Default { get; set; }

    public int? MaxLength { get; set; }

    /// <summary>Text printed before a value on the label, e.g. "d" for an age typed as 45 → d45.</summary>
    public string? Prefix { get; set; }

    /// <summary>Text before a value in the QR code (full form), e.g. "day " → day 45. Default: <see cref="Prefix"/>.</summary>
    public string? DetailPrefix { get; set; }

    /// <summary>A value as printed: prefix + value (or the option's short form). Empty stays empty.</summary>
    public string Display(string value, bool detail = false) => Prefixed(value, detail ? DetailPrefix ?? Prefix : Prefix);

    public static string PrefixedPublic(string value, string? prefix) => Prefixed(value, prefix);

    internal static string Prefixed(string value, string? prefix) =>
        value.Length == 0 || string.IsNullOrEmpty(prefix) || value.StartsWith(prefix, StringComparison.Ordinal) ? value : prefix + value;

    /// <summary>Sets: at least one value. Singles: a non-empty value.</summary>
    public bool Required { get; set; } = true;

    /// <summary>
    /// Multi-field conditions: when present, each value is a record with these fields
    /// (e.g. a stain = target, dilution, host, colour). A field can hold a list of another
    /// condition's records (e.g. a section holds stains).
    /// </summary>
    public List<ConditionField> Fields { get; set; } = new();

    /// <summary>How a record prints on the label, e.g. "{target}-{color}". Default: its field values joined by spaces.</summary>
    public string? Format { get; set; }

    /// <summary>Full form used in the QR code, e.g. "{target} {dilution} {host} {color}". Default: <see cref="Format"/>.</summary>
    public string? DetailFormat { get; set; }

    /// <summary>Separator when several records print together, e.g. "|" between stains.</summary>
    public string Joiner { get; set; } = ", ";

    /// <summary>Most values a set may hold (e.g. 3 sections per slide).</summary>
    public int? MaxItems { get; set; }

    [JsonIgnore] public bool HasFields => Fields.Count > 0;

    [JsonIgnore] public bool IsSet => Kind == ConditionKinds.Set;
    [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;

    /// <summary>The short form of a value, or the value itself.</summary>
    public string ShortFor(string value) =>
        Options.FirstOrDefault(o => o.Value == value)?.Short is { Length: > 0 } s ? s : value;

    public List<string> DefaultValues()
    {
        return Default switch
        {
            JsonArray a => a.Select(n => n?.ToString() ?? "").Where(s => s.Length > 0).ToList(),
            JsonValue v when v.TryGetValue<string>(out var s) && s.Length > 0 => new List<string> { s },
            _ => new List<string>(),
        };
    }
}

/// <summary>A known value. In JSON either "Vehicle" or { "value": "Vehicle", "short": "Veh" }.</summary>
[JsonConverter(typeof(ConditionOptionConverter))]
public sealed class ConditionOption
{
    public string Value { get; set; } = "";
    public string? Short { get; set; }

    public ConditionOption() { }
    public ConditionOption(string value, string? shortForm = null) { Value = value; Short = shortForm; }
}

internal sealed class ConditionOptionConverter : JsonConverter<ConditionOption>
{
    public override ConditionOption Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return new ConditionOption(reader.GetString() ?? "");
        var node = JsonNode.Parse(ref reader) as JsonObject ?? throw new JsonException("Option must be a string or an object.");
        string? Get(string name) => node.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value?.ToString();
        return new ConditionOption(Get("value") ?? "", Get("short"));
    }

    public override void Write(Utf8JsonWriter writer, ConditionOption value, JsonSerializerOptions options)
    {
        if (string.IsNullOrEmpty(value.Short)) { writer.WriteStringValue(value.Value); return; }
        writer.WriteStartObject();
        writer.WriteString("value", value.Value);
        writer.WriteString("short", value.Short);
        writer.WriteEndObject();
    }
}

public static class FieldKinds
{
    public const string Text = "text";
    public const string Dropdown = "dropdown";
    /// <summary>A number typed with a numeric keypad, shown after <see cref="ConditionField.Prefix"/> (e.g. "1:" → 1:500).</summary>
    public const string Number = "number";
    /// <summary>A date, stored as yyyy-MM-dd; printed with <see cref="ConditionField.Format"/> (default yy-MM-dd).</summary>
    public const string Date = "date";
    /// <summary>A list of records of another condition (see <see cref="ConditionField.Condition"/>).</summary>
    public const string Items = "items";
}

/// <summary>One field of a multi-field condition.</summary>
public sealed class ConditionField
{
    /// <summary>Settings this version doesn't know (e.g. from a newer LabelForge): kept as they are on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Key { get; set; } = "";
    public string? Label { get; set; }
    public string Type { get; set; } = FieldKinds.Text;
    public string? Placeholder { get; set; }

    /// <summary>Dropdown choices, or suggestions for a text field. Same "value"/"short" form as condition options.</summary>
    public List<ConditionOption> Options { get; set; } = new();
    public bool AllowCustom { get; set; } = true;
    public bool Required { get; set; }
    public int? MaxLength { get; set; }

    /// <summary>Number fields: text before the number on the label and in the QR code (e.g. "1:").</summary>
    public string? Prefix { get; set; }

    /// <summary>Number fields: text before the number in the QR code only (default <see cref="Prefix"/>).</summary>
    public string? DetailPrefix { get; set; }

    /// <summary>
    /// How this field is tagged in the QR code when the condition has no detail format: null = "Label: value",
    /// "" = the value alone (it explains itself, e.g. "3 days post infection"), otherwise "tag value" (e.g. "applied 2026-11-28").
    /// Short tags keep the code small enough to scan on narrow tape.
    /// </summary>
    public string? DetailLabel { get; set; }

    /// <summary>
    /// Number fields: a unit picked next to the number, e.g. [{ "value": "days post infection", "short": "dpi" }].
    /// The label shows number + short form ("3dpi"); the QR code shows number + full unit ("3 days post infection").
    /// The chosen unit is stored in the record under "{key}_unit"; the first unit is the default.
    /// </summary>
    public List<ConditionOption> Units { get; set; } = new();

    /// <summary>Text between the number and the unit's short form on the label (e.g. " " for "10 µM"); default none.</summary>
    public string UnitSeparator { get; set; } = "";

    /// <summary>Date fields: how the date prints on the label (default "yy-MM-dd"). The QR code always uses yyyy-MM-dd.</summary>
    public string? Format { get; set; }

    [JsonIgnore] public string UnitKey => Key + "_unit";

    /// <summary>Dropdowns: each item in a list should get a different value (e.g. section position L/M/R).</summary>
    public bool Unique { get; set; }

    /// <summary>Items fields: id of the condition whose records this field holds.</summary>
    public string? Condition { get; set; }
    public int MinItems { get; set; }
    public int? MaxItems { get; set; }

    [JsonIgnore] public string DisplayLabel => string.IsNullOrWhiteSpace(Label) ? Key : Label!;

    public string ShortFor(string value) =>
        Options.FirstOrDefault(o => o.Value == value)?.Short is { Length: > 0 } s ? s : value;
}

/// <summary>A value of a multi-field condition: field key → string, or → List&lt;ConditionRecord&gt; for items fields.</summary>
public sealed class ConditionRecord
{
    public Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);

    public string Text(string key) => Values.TryGetValue(key, out var v) && v is string s ? s : "";

    public List<ConditionRecord> Items(string key)
    {
        if (Values.TryGetValue(key, out var v) && v is List<ConditionRecord> l) return l;
        var created = new List<ConditionRecord>();
        Values[key] = created;
        return created;
    }

    /// <summary>A new, empty record with field defaults (and, for unique dropdowns, the first value not used by its siblings).</summary>
    public static ConditionRecord New(ConditionDef def, ConditionLibrary library, IReadOnlyList<ConditionRecord>? siblings = null, int depth = 0)
    {
        var r = new ConditionRecord();
        foreach (var f in def.Fields)
        {
            if (f.Type == FieldKinds.Items)
            {
                var list = r.Items(f.Key);
                if (depth < 4 && f.Condition is not null && library.Find(f.Condition) is { } child)
                    for (var i = 0; i < f.MinItems; i++) list.Add(New(child, library, list, depth + 1));
            }
            else if (f.Unique && f.Options.Count > 0)
            {
                var used = siblings?.Select(s => s.Text(f.Key)).ToHashSet() ?? new HashSet<string>();
                r.Values[f.Key] = f.Options.Select(o => o.Value).FirstOrDefault(v => !used.Contains(v)) ?? "";
            }
            else r.Values[f.Key] = "";
        }
        return r;
    }

    public ConditionRecord Clone()
    {
        var c = new ConditionRecord();
        foreach (var (k, v) in Values)
            c.Values[k] = v is List<ConditionRecord> l ? l.Select(x => x.Clone()).ToList() : v;
        return c;
    }

    // ---- JSON (defaults, saving a filled form as a template) ----

    public static ConditionRecord FromJson(JsonObject o)
    {
        var r = new ConditionRecord();
        foreach (var (k, v) in o)
            r.Values[k] = v switch
            {
                JsonArray a => a.OfType<JsonObject>().Select(FromJson).ToList(),
                null => "",
                _ => v.ToString(),
            };
        return r;
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject();
        foreach (var (k, v) in Values)
            o[k] = v is List<ConditionRecord> l ? new JsonArray(l.Select(x => (JsonNode?)x.ToJson()).ToArray()) : JsonValue.Create(v as string ?? "");
        return o;
    }
}

/// <summary>How a template uses a condition from the library.</summary>
public sealed class ConditionRef
{
    /// <summary>Settings this version doesn't know (e.g. from a newer LabelForge): kept as they are on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    /// <summary>Id of the condition in the library.</summary>
    public string Ref { get; set; } = "";

    /// <summary>Placeholder name in this template; defaults to the id with '-' turned into '_'.</summary>
    public string? Key { get; set; }

    /// <summary>Optional conditions can be removed from (and added back to) a batch in the form.</summary>
    public bool Optional { get; set; }

    /// <summary>For optional conditions: start the form with it switched on?</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Overrides the condition's default for this template.</summary>
    public JsonNode? Default { get; set; }

    [JsonIgnore] public string EffectiveKey => string.IsNullOrWhiteSpace(Key) ? Ref.Replace('-', '_') : Key!;
}
