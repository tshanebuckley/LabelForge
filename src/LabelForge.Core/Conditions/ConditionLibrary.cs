using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LabelForge.Core.Schema;

namespace LabelForge.Core.Conditions;

/// <summary>Conditions by id. Templates look their condition refs up here.</summary>
public sealed class ConditionLibrary
{
    /// <summary>Problems that span conditions: items fields pointing at missing conditions, or nesting loops.</summary>
    public List<string> ReferenceProblems()
    {
        var problems = new List<string>();
        foreach (var c in _byId.Values)
            foreach (var f in c.Fields.Where(f => f.Type == FieldKinds.Items && f.Condition is not null))
                if (Find(f.Condition!) is null) problems.Add($"{c.DisplayName}: field '{f.DisplayLabel}' refers to the missing condition '{f.Condition}'.");
        foreach (var c in _byId.Values)
            if (Depth(c, 0, new HashSet<string>()) < 0) problems.Add($"{c.DisplayName}: its fields nest back into themselves.");
        return problems;
    }

    private int Depth(ConditionDef c, int d, HashSet<string> path)
    {
        if (!path.Add(c.Id) || d > 4) return -1;
        var max = d;
        foreach (var f in c.Fields.Where(f => f.Type == FieldKinds.Items && f.Condition is not null))
            if (Find(f.Condition!) is { } child)
            {
                var cd = Depth(child, d + 1, path);
                if (cd < 0) return -1;
                max = Math.Max(max, cd);
            }
        path.Remove(c.Id);
        return max;
    }

    private readonly Dictionary<string, ConditionDef> _byId;

    public ConditionLibrary(IEnumerable<ConditionDef> conditions) =>
        _byId = conditions.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

    public static ConditionLibrary Empty { get; } = new(Array.Empty<ConditionDef>());

    public ConditionDef? Find(string id) => _byId.TryGetValue(id, out var c) ? c : null;
    public IReadOnlyCollection<ConditionDef> All => _byId.Values;
}

/// <summary>Saves conditions as one JSON file each, like templates.</summary>
public sealed class ConditionStore
{
    public string Directory { get; }

    public ConditionStore(string directory)
    {
        Directory = directory;
        System.IO.Directory.CreateDirectory(directory);
    }

    public sealed record Entry(string Id, string Name, string Kind, string Path, string? LoadError);

    public static ConditionDef Parse(string json) =>
        JsonSerializer.Deserialize<ConditionDef>(json, SchemaJson.Options) ?? throw new JsonException("Condition file is empty.");

    public static string Serialize(ConditionDef c) => JsonSerializer.Serialize(c, SchemaJson.Options);

    public IReadOnlyList<Entry> List()
    {
        var list = new List<Entry>();
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*.json"))
        {
            try
            {
                var c = Parse(File.ReadAllText(path));
                list.Add(new Entry(c.Id, c.DisplayName, c.Kind, path, null));
            }
            catch (Exception ex)
            {
                var id = System.IO.Path.GetFileNameWithoutExtension(path);
                list.Add(new Entry(id, id, "?", path, ex.Message));
            }
        }
        return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public ConditionLibrary LoadLibrary()
    {
        var all = new List<ConditionDef>();
        foreach (var e in List().Where(e => e.LoadError is null))
            all.Add(Parse(File.ReadAllText(e.Path)));
        return new ConditionLibrary(all);
    }

    public bool Exists(string id) => File.Exists(PathFor(id));
    public ConditionDef Load(string id) => Parse(File.ReadAllText(PathFor(id)));

    public SchemaValidationResult Save(ConditionDef c)
    {
        var r = ConditionValidator.Validate(c);
        if (!r.IsValid) return r;
        var path = PathFor(c.Id);
        File.WriteAllText(path + ".tmp", Serialize(c), Encoding.UTF8);
        File.Move(path + ".tmp", path, overwrite: true);
        return r;
    }

    public void Delete(string id)
    {
        var p = PathFor(id);
        if (File.Exists(p)) File.Delete(p);
    }

    /// <summary>Condition ids double as placeholder names, so they use letters, digits and _ only.</summary>
    public static string MakeId(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in text.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch)) sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
        }
        var id = sb.ToString().Trim('_');
        if (id.Length == 0) id = "condition";
        if (char.IsDigit(id[0])) id = "c_" + id;
        return id;
    }

    public string UniqueId(string name)
    {
        var id = MakeId(name);
        if (!Exists(id)) return id;
        for (var i = 2; ; i++) if (!Exists($"{id}_{i}")) return $"{id}_{i}";
    }

    private string PathFor(string id) => System.IO.Path.Combine(Directory, MakeId(id) + ".json");
}

public static partial class ConditionValidator
{
    [GeneratedRegex("^[a-z_][a-z0-9_]*$")]
    private static partial Regex IdRegex();

    public static SchemaValidationResult Validate(ConditionDef c)
    {
        var r = new SchemaValidationResult();
        if (c.SchemaVersion != 1) r.Errors.Add($"Unsupported schemaVersion {c.SchemaVersion}.");
        if (!IdRegex().IsMatch(c.Id ?? "")) r.Errors.Add($"Condition id '{c.Id}' must be lowercase letters, digits or _ (it's also the placeholder name).");
        if (string.IsNullOrWhiteSpace(c.Name)) r.Errors.Add("Give the condition a name.");
        if (c.Kind is not (ConditionKinds.Set or ConditionKinds.Single)) r.Errors.Add("Kind must be 'set' or 'single'.");
        if (c.Input is not (ConditionInputs.Text or ConditionInputs.Dropdown or ConditionInputs.Number)) r.Errors.Add("Input must be 'text', 'dropdown' or 'number'.");
        if (c.Input == ConditionInputs.Dropdown && c.Options.Count == 0 && !c.AllowCustom)
            r.Errors.Add("A dropdown needs at least one option (or allow custom values).");

        var seen = new HashSet<string>();
        foreach (var o in c.Options)
        {
            if (string.IsNullOrWhiteSpace(o.Value)) r.Errors.Add("Options can't be empty.");
            else if (!seen.Add(o.Value)) r.Errors.Add($"Option '{o.Value}' is listed twice.");
            if (c.MaxLength is int ml && (o.Short ?? o.Value).Length > ml && o.Value.Length > ml)
                r.Warnings.Add($"Option '{o.Value}' is longer than the {ml}-character limit.");
        }

        if (c.MaxItems is int mi && mi < 1) r.Errors.Add("Max items must be at least 1.");
        var keys = new HashSet<string>();
        foreach (var f in c.Fields)
        {
            if (!IdRegex().IsMatch(f.Key ?? "")) r.Errors.Add($"Field key '{f.Key}' must be lowercase letters, digits or _.");
            else if (!keys.Add(f.Key!)) r.Errors.Add($"Field '{f.Key}' is listed twice.");
            if (f.Type is not (FieldKinds.Text or FieldKinds.Dropdown or FieldKinds.Number or FieldKinds.Date or FieldKinds.Items))
                r.Errors.Add($"Field '{f.Key}': type must be text, dropdown, number, date or items.");
            if (f.Units.Count > 0 && f.Type != FieldKinds.Number) r.Errors.Add($"Field '{f.Key}': units only apply to number fields.");
            if (f.Type == FieldKinds.Dropdown && f.Options.Count == 0 && !f.AllowCustom) r.Errors.Add($"Field '{f.Key}': a dropdown needs options (or allow custom values).");
            if (f.Type == FieldKinds.Items && string.IsNullOrWhiteSpace(f.Condition)) r.Errors.Add($"Field '{f.Key}': items fields need a 'condition' (whose records they hold).");
            if (f.Type == FieldKinds.Items && f.Condition == c.Id) r.Errors.Add($"Field '{f.Key}': a condition can't contain itself.");
            if (f.MaxItems is int fm && fm < Math.Max(1, f.MinItems)) r.Errors.Add($"Field '{f.Key}': maxItems must be at least minItems (and 1).");
        }
        if (c.HasFields)
        {
            foreach (var n in new[] { c.Format, c.DetailFormat }.Where(n => n is not null))
                foreach (var ph in LabelForge.Core.Text.TemplateString.PlaceholderNames(n!))
                    if (!keys.Contains(ph)) r.Errors.Add($"Format uses '{{{ph}}}', which isn't one of this condition's fields.");
            return r; // defaults of multi-field conditions are records, checked when used
        }

        var defaults = c.DefaultValues();
        if (!c.IsSet && defaults.Count > 1) r.Errors.Add("A single condition's default must be one value, not a list.");
        if (c.Input == ConditionInputs.Dropdown && !c.AllowCustom)
            foreach (var d in defaults.Where(d => c.Options.All(o => o.Value != d)))
                r.Errors.Add($"Default '{d}' is not one of the options.");
        return r;
    }
}
