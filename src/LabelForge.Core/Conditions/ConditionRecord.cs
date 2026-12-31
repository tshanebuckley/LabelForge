using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LabDomain;

namespace LabelForge.Core.Conditions;

// A condition, its fields and its options are LabDomain's types now, not this app's. labtrack
// declared the same three and arrived at the same spelling -- allowCustom, maxLength, detailPrefix
// -- which is why the shared contract could take them rather than invent names of its own, and why
// every conditions/*.json already written still loads unchanged.
//
// What stays here is what LabDomain has no business knowing: a record of filled-in values, how a
// template refers to a condition, and the handful of answers this app asks of a condition that the
// contract does not. Those are extension members, because the types belong to another assembly.

/// <summary>What this app asks of a condition beyond what the contract says it holds.</summary>
public static class ConditionExtensions
{
    extension(Condition c)
    {
        /// <summary>It asks several named questions rather than one.</summary>
        public bool HasFields => c.Fields.Count > 0;

        /// <summary>Every value makes its own labels, rather than one covering the batch.</summary>
        public bool IsSet => c.Kind == ConditionKinds.Set;

        /// <summary>What to call it: what people call it, else its id.</summary>
        public string DisplayName => string.IsNullOrWhiteSpace(c.Name) ? c.Id : c.Name;

        /// <summary>A value as printed: prefix + value (or the option's short form). Empty stays empty.</summary>
        public string Display(string value, bool detail = false) => Prefixed(value, detail ? c.Before(true) : c.Before());

        /// <summary>The short form of a value, or the value itself.</summary>
        public string ShortFor(string value) =>
            c.Options.FirstOrDefault(o => o.Value == value)?.Short is { Length: > 0 } s ? s : value;

        /// <summary>What it starts as: a list for a set, one string for a single.</summary>
        public List<string> DefaultValues() => c.Default switch
        {
            JsonArray a => a.Select(n => n?.ToString() ?? "").Where(s => s.Length > 0).ToList(),
            JsonValue v when v.TryGetValue<string>(out var s) && s.Length > 0 => new List<string> { s },
            _ => new List<string>(),
        };
    }

    extension(Field f)
    {
        /// <summary>Where the unit of a number is kept in a record.</summary>
        public string UnitKey => f.Key + "_unit";

        /// <summary>What to call it: what people call it, else its key.</summary>
        public string DisplayLabel => f.Naming();

        /// <summary>The short form of a value, or the value itself.</summary>
        public string ShortFor(string value) =>
            f.Options.FirstOrDefault(o => o.Value == value)?.Short is { Length: > 0 } s ? s : value;
    }

    /// <summary>prefix + value, unless the value already carries it. Empty stays empty.</summary>
    public static string Prefixed(string value, string? prefix) =>
        value.Length == 0 || string.IsNullOrEmpty(prefix) || value.StartsWith(prefix, StringComparison.Ordinal)
            ? value
            : prefix + value;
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
    public static ConditionRecord New(Condition def, ConditionLibrary library, IReadOnlyList<ConditionRecord>? siblings = null, int depth = 0)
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
