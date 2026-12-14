using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LabelForge.Core.Conditions;
using LabelForge.Core.Jobs;
using LabelForge.Core.Text;

namespace LabelForge.Core.Schema;

public sealed class SchemaValidationResult
{
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool IsValid => Errors.Count == 0;
    public override string ToString() => string.Join("\n", Errors.Select(e => "Error: " + e).Concat(Warnings.Select(w => "Warning: " + w)));
}

/// <summary>Checks a template for mistakes before it is saved or used.</summary>
public static partial class SchemaValidator
{
    public static readonly string[] BuiltInVariables = { "index", "total", "copy", "today" };

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex KeyRegex();

    /// <param name="library">If given, condition refs are checked against it.</param>
    public static SchemaValidationResult Validate(LabelSchema s, ConditionLibrary? library = null)
    {
        var r = new SchemaValidationResult();

        if (s.SchemaVersion != 1) r.Errors.Add($"Unsupported schemaVersion {s.SchemaVersion} (this app reads version 1).");
        if (string.IsNullOrWhiteSpace(s.Id)) r.Errors.Add("Template needs an id.");
        if (string.IsNullOrWhiteSpace(s.Name)) r.Warnings.Add("Template has no name; the id will be shown instead.");

        ValidateGeometry(s.Label, r);

        // Fields
        var fields = new Dictionary<string, FieldDef>(StringComparer.Ordinal);
        foreach (var f in s.Fields)
        {
            if (!KeyRegex().IsMatch(f.Key ?? "")) { r.Errors.Add($"Field key '{f.Key}' must start with a letter and contain only letters, digits or _."); continue; }
            if (!fields.TryAdd(f.Key!, f)) r.Errors.Add($"Field key '{f.Key}' is used twice.");
            if (!FieldTypes.All.Contains(f.Type)) r.Errors.Add($"Field '{f.Key}' has unknown type '{f.Type}'. Use one of: {string.Join(", ", FieldTypes.All)}.");
            if (f.Type == FieldTypes.Choice && (f.Options is null || f.Options.Count == 0)) r.Errors.Add($"Choice field '{f.Key}' needs options.");
            if (f.Min is int min && f.Max is int max && min > max) r.Errors.Add($"Field '{f.Key}': min is greater than max.");
            if (f.Type == FieldTypes.Integer && f.Default is not null && !FieldValues.TryInt(f.Default, out _)) r.Errors.Add($"Field '{f.Key}': default must be a whole number.");
        }

        // Axes
        var names = new HashSet<string>(fields.Keys, StringComparer.Ordinal);
        foreach (var b in BuiltInVariables) if (!names.Add(b)) r.Errors.Add($"'{b}' is a built-in name and can't be used as a field key.");

        // Conditions from the library
        var setConditionKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cref in s.Conditions)
        {
            if (string.IsNullOrWhiteSpace(cref.Ref)) { r.Errors.Add("A condition entry is missing its 'ref'."); continue; }
            var key = cref.EffectiveKey;
            if (!KeyRegex().IsMatch(key)) { r.Errors.Add($"Condition key '{key}' is not a valid placeholder name."); continue; }
            if (!names.Add(key)) r.Errors.Add($"Condition '{key}' clashes with a field or another condition of the same name.");
            if (library is not null)
            {
                var def = library.Find(cref.Ref);
                if (def is null) r.Errors.Add($"Condition '{cref.Ref}' isn't in the condition library.");
                else if (def.IsSet) setConditionKeys.Add(key);
            }
            else setConditionKeys.Add(key); // unknown kind: accept as a possible cut axis
        }

        foreach (var a in s.Repeat.Axes)
        {
            if (!KeyRegex().IsMatch(a.Name ?? "")) { r.Errors.Add($"Repeat axis name '{a.Name}' is not a valid name."); continue; }
            if (!names.Add(a.Name!)) r.Errors.Add($"Repeat axis '{a.Name}' clashes with a field or another axis of the same name.");

            var sources = (a.Field is not null ? 1 : 0) + (a.Values is not null ? 1 : 0) + (a.From is not null || a.To is not null ? 1 : 0);
            if (sources != 1) { r.Errors.Add($"Repeat axis '{a.Name}' needs exactly one of: field, values, or from/to."); continue; }

            if (a.Field is not null)
            {
                if (!fields.TryGetValue(a.Field, out var lf)) r.Errors.Add($"Repeat axis '{a.Name}' refers to unknown field '{a.Field}'.");
                else if (lf.Type is not (FieldTypes.List or FieldTypes.Choice or FieldTypes.Text)) r.Errors.Add($"Repeat axis '{a.Name}': field '{a.Field}' must be a list.");
            }
            if (a.From is not null || a.To is not null)
            {
                if (a.From is null || a.To is null) r.Errors.Add($"Repeat axis '{a.Name}' needs both from and to.");
                CheckIntRef(a.From, $"axis '{a.Name}' from", fields, r);
                CheckIntRef(a.To, $"axis '{a.Name}' to", fields, r);
                if (a.Step == 0) r.Errors.Add($"Repeat axis '{a.Name}': step can't be 0.");
            }
        }

        if (s.Repeat.Counter is { } c)
        {
            if (!KeyRegex().IsMatch(c.Name ?? "")) r.Errors.Add($"Counter name '{c.Name}' is not valid.");
            else if (!names.Add(c.Name!)) r.Errors.Add($"Counter '{c.Name}' clashes with a field or axis of the same name.");
            CheckIntRef(c.Start, "counter start", fields, r);
        }
        CheckIntRef(s.Repeat.CopiesEach, "copiesEach", fields, r);

        if (s.Label.CutBetween is not ("none" or "each") && s.Repeat.Axes.All(a => a.Name != s.Label.CutBetween)
            && !setConditionKeys.Contains(s.Label.CutBetween))
            r.Errors.Add($"label.cutBetween '{s.Label.CutBetween}' must be 'none', 'each', a set condition, or a repeat axis name.");

        // Lines & placeholders
        if (s.Lines.Count == 0 && s.Qr is null) r.Errors.Add("Template has no lines to print.");
        for (var i = 0; i < s.Lines.Count; i++)
        {
            var line = s.Lines[i];
            CheckTemplate(line.Text, $"line {i + 1}", names, r);
            if (line.Size <= 0) r.Errors.Add($"Line {i + 1}: size must be greater than 0.");
            if (line.Align is not ("left" or "center" or "right")) r.Errors.Add($"Line {i + 1}: align must be left, center or right.");
            CheckShowIf(line.ShowIf, $"line {i + 1}", fields, r);
        }
        if (s.Qr is not null)
        {
            CheckTemplate(s.Qr.Text, "qr", names, r);
            CheckShowIf(s.Qr.ShowIf, "qr", fields, r);
        }

        return r;
    }

    private static void ValidateGeometry(LabelGeometry g, SchemaValidationResult r)
    {
        if (g.TapeWidthMm is < 3 or > 120) r.Errors.Add("label.tapeWidthMm must be between 3 and 120 mm.");
        if (g.LengthMode is not ("auto" or "fixed")) r.Errors.Add("label.lengthMode must be 'auto' or 'fixed'.");
        if (g.MinLengthMm < 1) r.Errors.Add("label.minLengthMm must be at least 1 mm.");
        if (g.MaxLengthMm < g.MinLengthMm) r.Errors.Add("label.maxLengthMm must be at least minLengthMm.");
        if (g.LengthMode == "fixed" && g.FixedLengthMm < 1) r.Errors.Add("label.fixedLengthMm must be at least 1 mm.");
        if (g.MarginMm < 0 || g.MarginMm * 2 >= g.TapeWidthMm) r.Errors.Add("label.marginMm is negative or too large for the tape.");
        if (g.LineSpacing is < 0.8 or > 3) r.Errors.Add("label.lineSpacing must be between 0.8 and 3.");
        if (g.MinFontMm <= 0) r.Errors.Add("label.minFontMm must be greater than 0.");
        if (g.MaxFontMm < g.MinFontMm) r.Errors.Add("label.maxFontMm must be at least minFontMm.");
        if (g.CutGuides is not ("ticks" or "dashed" or "none")) r.Errors.Add("label.cutGuides must be ticks, dashed or none.");
        if (g.MaxStripMm < g.MaxLengthMm) r.Warnings.Add("label.maxStripMm is shorter than maxLengthMm; long labels will each get their own strip.");
    }

    private static void CheckTemplate(string text, string where, HashSet<string> names, SchemaValidationResult r)
    {
        if (TemplateString.SyntaxError(text ?? "") is { } err) r.Errors.Add($"{where}: {err}");
        foreach (var n in TemplateString.PlaceholderNames(text ?? ""))
            if (!names.Contains(n)) r.Errors.Add($"{where}: unknown placeholder '{{{n}}}'.");
    }

    private static void CheckShowIf(string? key, string where, Dictionary<string, FieldDef> fields, SchemaValidationResult r)
    {
        if (key is null) return;
        if (!fields.TryGetValue(key, out var f) || f.Type != FieldTypes.Bool)
            r.Errors.Add($"{where}: showIf '{key}' must name a bool field.");
    }

    private static void CheckIntRef(JsonNode? node, string where, Dictionary<string, FieldDef> fields, SchemaValidationResult r)
    {
        if (node is null) return;
        if (node is JsonValue v && v.GetValueKind() == JsonValueKind.Number) return;
        var key = RefKey(node);
        if (key is null) { r.Errors.Add($"{where} must be a number or a field name."); return; }
        if (int.TryParse(key, out _)) return;
        if (!fields.TryGetValue(key, out var f) || f.Type != FieldTypes.Integer)
            r.Errors.Add($"{where} refers to '{key}', which is not an integer field.");
    }

    /// <summary>"replicates" or "{replicates}" → "replicates".</summary>
    internal static string? RefKey(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim().TrimStart('{').TrimEnd('}').Trim() : null;
}
