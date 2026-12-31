using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabelForge.Core.Conditions;
using LabelForge.Core.Schema;
using LabDomain;

namespace LabelForge.Core.Jobs;

/// <summary>
/// A filled-in print job saved for later: which template, every value, the on/off switches and this screen's
/// label adjustments. It also carries a copy of the template and of the conditions it uses, so a run opens on a
/// phone that doesn't have them (or after the template changed).
/// </summary>
public sealed class SavedRun
{
    public const string Kind = "labelforge-run";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public string TemplateName { get; set; } = "";
    public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;
    /// <summary>One line for lists, e.g. "H9 · Ctx · d45 · 6 labels".</summary>
    public string Summary { get; set; } = "";

    public JsonObject Values { get; set; } = new();
    public List<string> Disabled { get; set; } = new();
    public List<string> HiddenLines { get; set; } = new();
    /// <summary>The Print screen's label adjustments (length, fonts, margins, QR spacing), as that screen stores them.</summary>
    public JsonNode? Overrides { get; set; }

    /// <summary>The slides or tubes another program sent, when the run is for those (labdomain's JSON).</summary>
    public string? LabJob { get; set; }

    public JsonObject? TemplateCopy { get; set; }
    public List<JsonObject> ConditionCopies { get; set; } = new();

    // ------------------------------------------------------------------ capture

    public static SavedRun Capture(string name, LabelSchema schema, FieldValues values, ConditionLibrary library,
                                   string? overridesJson = null, int labelCount = 0)
    {
        var run = new SavedRun
        {
            Name = name.Trim(),
            TemplateId = schema.Id,
            TemplateName = schema.Name,
            Disabled = values.Disabled.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            HiddenLines = values.HiddenLines.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            Overrides = string.IsNullOrWhiteSpace(overridesJson) ? null : JsonNode.Parse(overridesJson),
            TemplateCopy = JsonNode.Parse(SchemaJson.Serialize(schema)) as JsonObject,
        };
        foreach (var (key, value) in values.All)
        {
            var node = ToNode(value);
            if (node is not null) run.Values[key] = node;
        }
        foreach (var def in UsedConditions(schema, library))
            if (JsonNode.Parse(JsonSerializer.Serialize(def, SchemaJson.Options)) is JsonObject o) run.ConditionCopies.Add(o);

        var parts = schema.Conditions
            .Where(r => values.IsEnabled(r.EffectiveKey) && library.Find(r.Ref) is { IsSet: false, HasFields: false })
            .Select(r => values[r.EffectiveKey] as string)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Take(4)
            .Cast<string>()
            .ToList();
        if (labelCount > 0) parts.Add(labelCount == 1 ? "1 label" : $"{labelCount} labels");
        run.Summary = string.Join(" · ", parts);
        return run;
    }

    /// <summary>The conditions a template uses, including ones used inside them (e.g. panel → section → stain).</summary>
    public static List<Condition> UsedConditions(LabelSchema schema, ConditionLibrary library)
    {
        var seen = new Dictionary<string, Condition>(StringComparer.Ordinal);
        void Visit(string? id)
        {
            if (id is null || seen.ContainsKey(id) || library.Find(id) is not { } def) return;
            seen[id] = def;
            foreach (var f in def.Fields) Visit(f.Condition);
        }
        foreach (var r in schema.Conditions) Visit(r.Ref);
        return seen.Values.ToList();
    }

    private static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        string s => JsonValue.Create(s),
        int i => JsonValue.Create(i),
        bool b => JsonValue.Create(b),
        DateTime d => new JsonObject { ["date"] = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
        List<string> l => new JsonArray(l.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        ConditionRecord r => new JsonObject { ["record"] = r.ToJson() },
        List<ConditionRecord> rs => new JsonObject { ["records"] = new JsonArray(rs.Select(x => (JsonNode?)x.ToJson()).ToArray()) },
        _ => JsonValue.Create(value.ToString()),
    };

    // ------------------------------------------------------------------ restore

    /// <summary>
    /// Values for <paramref name="schema"/> (normally the template as it is now on this phone): the template's
    /// defaults first, then everything saved that still fits. Returns what couldn't be restored.
    /// </summary>
    public FieldValues Restore(LabelSchema schema, ConditionLibrary library, DateTime today, out List<string> notes)
    {
        notes = new List<string>();
        var fv = FieldValues.FromDefaults(schema, library, today);
        var known = new HashSet<string>(StringComparer.Ordinal);

        foreach (var f in schema.Fields)
        {
            known.Add(f.Key);
            if (Values[f.Key] is not { } n) continue;
            try { fv[f.Key] = FieldFromNode(f, n); }
            catch { notes.Add($"\"{f.DisplayLabel}\" couldn't be restored."); }
        }
        foreach (var r in schema.Conditions)
        {
            var key = r.EffectiveKey;
            known.Add(key);
            if (Values[key] is not { } n) continue;
            var def = library.Find(r.Ref);
            try
            {
            switch (n)
            {
                case JsonObject o when o["records"] is JsonArray arr:
                    var recs = arr.OfType<JsonObject>().Select(ConditionRecord.FromJson).ToList();
                    if (def is { IsSet: true }) fv[key] = recs;
                    else if (recs.Count > 0) fv[key] = recs[0];
                    break;
                case JsonObject o when o["record"] is JsonObject one:
                    var rec = ConditionRecord.FromJson(one);
                    if (def is { IsSet: true }) fv[key] = new List<ConditionRecord> { rec }; else fv[key] = rec;
                    break;
                case JsonArray a:
                    var list = a.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList();
                    if (def is { IsSet: false }) fv[key] = list.FirstOrDefault() ?? ""; else fv[key] = list;
                    break;
                case JsonValue v:
                    var s = v.ToString();
                    if (def is { IsSet: true }) fv[key] = s.Length == 0 ? new List<string>() : new List<string> { s }; else fv[key] = s;
                    break;
            }
            }
            catch (Exception) { notes.Add($"\"{def?.DisplayName ?? key}\" couldn't be restored; it starts from its default."); }
        }
        foreach (var key in Values.Select(p => p.Key))
            if (!known.Contains(key)) notes.Add($"\"{key}\" is no longer in this template and was left out.");

        // On/off state: what was saved, for the conditions and lines this template still has.
        fv.Disabled.Clear();
        foreach (var r in schema.Conditions)
            if (r.Optional && Disabled.Contains(r.EffectiveKey)) fv.Disabled.Add(r.EffectiveKey);
            else if (r.Optional && !Values.ContainsKey(r.EffectiveKey) && !r.Enabled) fv.Disabled.Add(r.EffectiveKey); // added since: its default
        fv.HiddenLines.Clear();
        for (var i = 0; i < schema.Lines.Count; i++)
        {
            var id = FieldValues.LineId(schema, i);
            if (HiddenLines.Contains(id)) fv.HiddenLines.Add(id);
        }
        return fv;
    }

    private static object? FieldFromNode(FieldDef f, JsonNode n) => f.Type switch
    {
        FieldTypes.Integer => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : FieldValues.TryInt(n, out var j) ? j : null,
        FieldTypes.Bool => n is JsonValue b && b.TryGetValue<bool>(out var x) && x,
        FieldTypes.Date => n is JsonObject o && DateTime.TryParseExact(o["date"]?.ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : throw new FormatException("date"),
        FieldTypes.List => n is JsonArray a ? a.Select(e => e?.ToString() ?? "").Where(s => s.Length > 0).ToList() : FieldValues.SplitLines(n.ToString()),
        _ => n.ToString(),
    };

    // ------------------------------------------------------------------ files

    private static readonly JsonSerializerOptions FileOptions = new() { WriteIndented = true };

    public string ToJson()
    {
        var o = new JsonObject
        {
            ["kind"] = Kind,
            ["schemaVersion"] = 1,
            ["id"] = Id,
            ["name"] = Name,
            ["templateId"] = TemplateId,
            ["templateName"] = TemplateName,
            ["savedAt"] = SavedAtUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["summary"] = Summary,
            ["values"] = Values.DeepClone(),
            ["disabled"] = new JsonArray(Disabled.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
            ["hiddenLines"] = new JsonArray(HiddenLines.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        };
        if (LabJob is not null) o["labJob"] = JsonNode.Parse(LabJob);
        if (Overrides is not null) o["overrides"] = Overrides.DeepClone();
        if (TemplateCopy is not null) o["template"] = TemplateCopy.DeepClone();
        if (ConditionCopies.Count > 0) o["conditions"] = new JsonArray(ConditionCopies.Select(c => (JsonNode?)c.DeepClone()).ToArray());
        return o.ToJsonString(FileOptions);
    }

    public static SavedRun FromJson(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject o || o["kind"]?.ToString() != Kind)
            throw new FormatException("This file isn't a saved LabelForge run.");
        var run = new SavedRun
        {
            Id = o["id"]?.ToString() is { Length: > 0 } id ? id : Guid.NewGuid().ToString("N"),
            Name = o["name"]?.ToString() ?? "",
            TemplateId = o["templateId"]?.ToString() ?? "",
            TemplateName = o["templateName"]?.ToString() ?? "",
            Summary = o["summary"]?.ToString() ?? "",
            Values = o["values"]?.DeepClone() as JsonObject ?? new JsonObject(),
            Disabled = (o["disabled"] as JsonArray)?.Select(x => x?.ToString() ?? "").ToList() ?? new(),
            HiddenLines = (o["hiddenLines"] as JsonArray)?.Select(x => x?.ToString() ?? "").ToList() ?? new(),
            LabJob = o["labJob"]?.ToJsonString(),
            Overrides = o["overrides"]?.DeepClone(),
            TemplateCopy = o["template"]?.DeepClone() as JsonObject,
            ConditionCopies = (o["conditions"] as JsonArray)?.OfType<JsonObject>().Select(c => (JsonObject)c.DeepClone()).ToList() ?? new(),
        };
        if (DateTime.TryParse(o["savedAt"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at))
            run.SavedAtUtc = at;
        return run;
    }

    /// <summary>A file name that's safe everywhere: "2026-12-14 Ctx stain run.labelforge-run.json".</summary>
    public string FileName
    {
        get
        {
            var safe = new string(Name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' ? c : '_').ToArray()).Trim();
            if (safe.Length == 0) safe = TemplateId;
            if (safe.Length > 60) safe = safe[..60].Trim();
            return $"{safe} {Id[..8]}.labelforge-run.json";
        }
    }
}
