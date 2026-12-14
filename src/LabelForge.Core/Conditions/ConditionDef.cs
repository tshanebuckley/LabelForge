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
}

/// <summary>
/// An experimental condition, defined once and reused by any number of templates
/// (e.g. "Treatment", "Genotype", "Timepoint", "Stain"). Stored as JSON in the conditions folder.
/// </summary>
public sealed class ConditionDef
{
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

    /// <summary>Sets: at least one value. Singles: a non-empty value.</summary>
    public bool Required { get; set; } = true;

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

/// <summary>How a template uses a condition from the library.</summary>
public sealed class ConditionRef
{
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
