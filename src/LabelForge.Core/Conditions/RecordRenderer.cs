using System.Text.RegularExpressions;
using LabelForge.Core.Jobs;
using LabelForge.Core.Text;
using LabDomain;

namespace LabelForge.Core.Conditions;

/// <summary>Turns multi-field records into label text, QR text and placeholder variables.</summary>
public static partial class RecordRenderer
{
    private const int MaxDepth = 4;

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();

    /// <summary>Record → text using the condition's label format (or detail format for the QR code).</summary>
    public static string Render(Condition def, ConditionRecord rec, ConditionLibrary lib, bool detail, int depth = 0)
    {
        var vars = FieldVars(def, rec, lib, detail, depth);
        if (detail && def.DetailFormat is null && def.HasFields)
        {
            // No detail format: every filled-in field as "Label: value", so nothing is lost and empty fields leave no gaps.
            return string.Join("; ", def.Fields
                .Select(f => (f, v: vars.TryGetValue(f.Key, out var x) ? TemplateString.FormatValue(x.Value, null) : ""))
                .Where(p => p.v.Length > 0)
                .Select(p => p.f.DetailLabel switch
                {
                    null => $"{p.f.DisplayLabel}: {p.v}",
                    "" => p.v,
                    var tag => $"{tag} {p.v}",
                }));
        }
        var fmt = detail ? def.DetailFormat ?? def.Format : def.Format;
        var text = fmt is null
            ? string.Join(" ", def.Fields.Select(f => vars.TryGetValue(f.Key, out var v) ? TemplateString.FormatValue(v.Value, null) : "").Where(s => s.Length > 0))
            : TemplateString.Render(fmt, vars);
        return Tidy(text);
    }

    /// <summary>Several records joined with the condition's joiner.</summary>
    public static string RenderList(Condition def, IEnumerable<ConditionRecord> items, ConditionLibrary lib, bool detail, int depth = 0) =>
        string.Join(def.Joiner, items.Select(i => Render(def, i, lib, detail, depth)).Where(s => s.Length > 0));

    /// <summary>Collapses spaces and drops separators left dangling by empty fields ("CD3-" → "CD3").</summary>
    public static string Tidy(string s) => Spaces().Replace(s, " ").Trim().Trim('-', '|', ',', ';', ':', '/').Trim();

    /// <summary>The record's own fields as variables: {target}, {color|short}, {stains} (items rendered and joined).</summary>
    public static Dictionary<string, VarValue> FieldVars(Condition def, ConditionRecord rec, ConditionLibrary lib, bool detail = false, int depth = 0)
    {
        var vars = new Dictionary<string, VarValue>(StringComparer.Ordinal);
        foreach (var f in def.Fields)
        {
            if (f.Type == FieldKinds.Items)
            {
                var child = f.Condition is null ? null : lib.Find(f.Condition);
                var text = child is null || depth >= MaxDepth ? "" : RenderList(child, rec.Items(f.Key), lib, detail, depth + 1);
                vars[f.Key] = new VarValue(text);
            }
            else
            {
                var v = rec.Text(f.Key).Trim();
                if (f.Type == FieldKinds.Number)
                {
                    var shown = ConditionExtensions.Prefixed(v, detail ? f.DetailPrefix ?? f.Prefix : f.Prefix);
                    if (v.Length > 0 && f.Units.Count > 0)
                    {
                        var unitValue = rec.Text(f.UnitKey);
                        var unit = f.Units.FirstOrDefault(u => u.Value == unitValue) ?? f.Units[0];
                        shown = detail ? $"{shown} {unit.Value}" : shown + f.UnitSeparator + (string.IsNullOrEmpty(unit.Short) ? unit.Value : unit.Short);
                    }
                    vars[f.Key] = new VarValue(shown, null, shown);
                }
                else if (f.Type == FieldKinds.Date)
                {
                    var shown = DateTime.TryParseExact(v, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
                        ? d.ToString(detail ? "yyyy-MM-dd" : f.Format ?? "yy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                        : v;
                    vars[f.Key] = new VarValue(shown, null, shown);
                }
                else vars[f.Key] = new VarValue(v, null, f.ShortFor(v));
            }
        }
        return vars;
    }

    /// <summary>
    /// Adds "{key}.{field}" variables for a record and, for each items field, the per-item variable sets used by
    /// lines with "forEach": "{key}.{field}" (one line per item, e.g. one line per section).
    /// </summary>
    public static void Flatten(string key, Condition def, ConditionRecord rec, ConditionLibrary lib,
                               IDictionary<string, VarValue> vars, IDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, VarValue>>> lists)
    {
        foreach (var (field, value) in FieldVars(def, rec, lib)) vars[$"{key}.{field}"] = value;
        foreach (var f in def.Fields.Where(f => f.Type == FieldKinds.Items))
        {
            var child = f.Condition is null ? null : lib.Find(f.Condition);
            if (child is null) continue;
            var items = rec.Items(f.Key);
            lists[$"{key}.{f.Key}"] = items.Select((item, i) =>
            {
                IReadOnlyDictionary<string, VarValue> iv = new Dictionary<string, VarValue>(FieldVars(child, item, lib)) { ["i"] = new VarValue(i + 1) };
                return iv;
            }).ToList();
        }
    }
}
