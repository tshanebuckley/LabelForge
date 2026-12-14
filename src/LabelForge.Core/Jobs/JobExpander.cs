using System.Text.Json;
using System.Text.Json.Nodes;
using LabelForge.Core.Conditions;
using LabelForge.Core.Schema;
using LabelForge.Core.Text;

namespace LabelForge.Core.Jobs;

/// <summary>One label to print, with every placeholder value it can use.</summary>
public sealed class LabelRecord
{
    public int Index { get; init; }                       // 1-based position in the job
    public required IReadOnlyDictionary<string, VarValue> Vars { get; init; }
    public required IReadOnlyDictionary<string, string> AxisValues { get; init; } // for cut grouping
}

public sealed class ExpansionResult
{
    public List<LabelRecord> Labels { get; } = new();
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();

    /// <summary>The first error for each field or condition key, so the form can show it next to the control.</summary>
    public Dictionary<string, string> FieldErrors { get; } = new(StringComparer.Ordinal);
    public bool Ok => Errors.Count == 0;

    public void AddError(string key, string message)
    {
        Errors.Add(message);
        FieldErrors.TryAdd(key, message);
    }
}

/// <summary>Turns a template plus form values into the full list of labels.</summary>
public static class JobExpander
{
    /// <summary>Hard ceiling so a typo like 1..10000 can't burn a roll of tape.</summary>
    public const int MaxLabels = 2000;

    public static ExpansionResult Expand(LabelSchema schema, FieldValues values, DateTime today) =>
        Expand(schema, values, today, ConditionLibrary.Empty);

    public static ExpansionResult Expand(LabelSchema schema, FieldValues values, DateTime today, ConditionLibrary library)
    {
        var res = new ExpansionResult();
        ValidateValues(schema, values, res);
        var conditions = ResolveConditions(schema, values, library, res);
        if (!res.Ok) return res;

        // Base variables: field values with their default formats.
        var baseVars = new Dictionary<string, VarValue>(StringComparer.Ordinal)
        {
            ["today"] = new(today.Date, "yyyy-MM-dd"),
        };
        foreach (var f in schema.Fields) baseVars[f.Key] = new VarValue(values[f.Key], f.Format);

        // Conditions: singles are fixed values; sets become the outermost axes, in template order.
        var axes = new List<(string Name, List<VarValue> Values)>();
        foreach (var (key, def, enabled) in conditions)
        {
            if (!enabled) { baseVars[key] = new VarValue(""); continue; }
            if (def.IsSet)
                axes.Add((key, values.SetValues(key).Select(v => v.Trim()).Where(v => v.Length > 0)
                                     .Select(v => new VarValue(v, null, def.ShortFor(v))).ToList()));
            else
            {
                var v = (values[key] as string ?? "").Trim();
                baseVars[key] = new VarValue(v, null, def.ShortFor(v));
            }
        }

        // Then the template's own axes (e.g. replicates).
        foreach (var a in schema.Repeat.Axes)
        {
            var list = ResolveAxis(a, schema, values, res);
            if (list is null) return res;
            if (list.Count == 0) { res.Errors.Add($"'{a.Name}' has no values, so there is nothing to print."); return res; }
            axes.Add((a.Name, list));
        }

        var copies = 1;
        if (schema.Repeat.CopiesEach is { } cn && !TryResolveInt(cn, values, out copies, res, "copies")) return res;
        if (copies < 1) { res.Errors.Add("Copies must be at least 1."); return res; }

        long total = copies;
        foreach (var (_, v) in axes) total *= v.Count;
        if (total > MaxLabels) { res.Errors.Add($"This would print {total:N0} labels; the limit is {MaxLabels:N0}. Check your ranges."); return res; }

        var counterStart = 1;
        if (schema.Repeat.Counter?.Start is { } sn && !TryResolveInt(sn, values, out counterStart, res, "counter start")) return res;
        var counterStep = schema.Repeat.Counter?.Step ?? 1;
        var counterFmt = schema.Repeat.Counter is null ? null
            : schema.Fields.FirstOrDefault(f => f.Key == SchemaValidator.RefKey(schema.Repeat.Counter.Start))?.Format;

        // Odometer over the axes (last axis changes fastest).
        var idx = new int[axes.Count];
        var n = 0;
        while (true)
        {
            for (var copy = 1; copy <= copies; copy++)
            {
                var vars = new Dictionary<string, VarValue>(baseVars);
                var axisVals = new Dictionary<string, string>(StringComparer.Ordinal);
                for (var k = 0; k < axes.Count; k++)
                {
                    var v = axes[k].Values[idx[k]];
                    vars[axes[k].Name] = v;
                    axisVals[axes[k].Name] = TemplateString.FormatValue(v.Value, null);
                }
                if (schema.Repeat.Counter is { } c) vars[c.Name] = new VarValue(counterStart + n * counterStep, counterFmt);
                n++;
                vars["index"] = new VarValue(n);
                vars["total"] = new VarValue((int)total);
                vars["copy"] = new VarValue(copy);
                res.Labels.Add(new LabelRecord { Index = n, Vars = vars, AxisValues = axisVals });
            }

            var pos = axes.Count - 1;
            while (pos >= 0)
            {
                idx[pos]++;
                if (idx[pos] < axes[pos].Values.Count) break;
                idx[pos] = 0;
                pos--;
            }
            if (pos < 0) break;
        }
        return res;
    }

    public static void ValidateValues(LabelSchema schema, FieldValues values, ExpansionResult res)
    {
        foreach (var f in schema.Fields)
        {
            var v = values[f.Key];
            var name = f.DisplayLabel;
            switch (f.Type)
            {
                case FieldTypes.Integer:
                    if (v is not int i) { if (f.Required || IsReferenced(schema, f.Key)) res.AddError(f.Key, $"{name}: enter a whole number."); break; }
                    if (f.Min is int min && i < min) res.AddError(f.Key, $"{name}: must be at least {min}.");
                    if (f.Max is int max && i > max) res.AddError(f.Key, $"{name}: must be at most {max}.");
                    break;
                case FieldTypes.List:
                    var list = v as List<string> ?? new();
                    if (f.Required && list.Count == 0) res.AddError(f.Key, $"{name}: add at least one value.");
                    if (f.MaxLength is int ml && list.FirstOrDefault(x => x.Length > ml) is { } tooLong)
                        res.AddError(f.Key, $"{name}: '{tooLong}' is longer than {ml} characters.");
                    if (list.Count != list.Distinct().Count()) res.Warnings.Add($"{name}: contains duplicate entries.");
                    break;
                case FieldTypes.Choice:
                    var cs = v as string ?? "";
                    if (f.Required && cs.Length == 0) res.AddError(f.Key, $"{name}: pick an option.");
                    else if (cs.Length > 0 && f.Options is { } opts && !opts.Contains(cs)) res.AddError(f.Key, $"{name}: '{cs}' is not one of the options.");
                    break;
                case FieldTypes.Text:
                    var ts = v as string ?? "";
                    if (f.Required && ts.Trim().Length == 0) res.AddError(f.Key, $"{name}: required.");
                    if (f.MaxLength is int tl && ts.Length > tl) res.AddError(f.Key, $"{name}: at most {tl} characters (now {ts.Length}).");
                    break;
                case FieldTypes.Date:
                    if (v is not DateTime) res.AddError(f.Key, $"{name}: pick a date.");
                    break;
            }
        }
    }

    private static List<(string Key, ConditionDef Def, bool Enabled)> ResolveConditions(
        LabelSchema schema, FieldValues values, ConditionLibrary library, ExpansionResult res)
    {
        var list = new List<(string, ConditionDef, bool)>();
        foreach (var r in schema.Conditions)
        {
            var key = r.EffectiveKey;
            var def = library.Find(r.Ref);
            if (def is null)
            {
                res.AddError(key, $"This template uses the condition '{r.Ref}', which isn't in your condition library.");
                continue;
            }
            var enabled = !r.Optional || values.IsEnabled(key);
            list.Add((key, def, enabled));
            if (!enabled) continue;

            var name = def.DisplayName;
            var entries = def.IsSet ? values.SetValues(key).Select(v => v.Trim()).ToList()
                                    : new List<string> { (values[key] as string ?? "").Trim() };
            if (def.IsSet)
            {
                entries = entries.Where(e => e.Length > 0).ToList(); // ignore blank rows (the UI's list is left alone)
                if (entries.Count == 0) res.AddError(key, def.Required ? $"{name}: add at least one value." : $"{name}: add a value or remove this condition.");
                var dups = entries.GroupBy(e => e).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
                if (dups.Count > 0) res.Warnings.Add($"{name}: '{dups[0]}' is listed more than once.");
            }
            else if (def.Required && entries[0].Length == 0)
                res.AddError(key, $"{name}: choose or type a value.");

            foreach (var e in entries.Where(e => e.Length > 0))
            {
                if (def.MaxLength is int ml && e.Length > ml && def.ShortFor(e).Length > ml)
                    res.AddError(key, $"{name}: '{e}' is longer than {ml} characters.");
                if (def.Input == ConditionInputs.Dropdown && !def.AllowCustom && def.Options.All(o => o.Value != e))
                    res.AddError(key, $"{name}: '{e}' isn't one of the allowed values.");
            }
        }
        return list;
    }

    private static bool IsReferenced(LabelSchema s, string key) =>
        s.Repeat.Axes.Any(a => SchemaValidator.RefKey(a.From) == key || SchemaValidator.RefKey(a.To) == key)
        || SchemaValidator.RefKey(s.Repeat.CopiesEach) == key
        || SchemaValidator.RefKey(s.Repeat.Counter?.Start) == key;

    private static List<VarValue>? ResolveAxis(AxisDef a, LabelSchema schema, FieldValues values, ExpansionResult res)
    {
        if (a.Values is not null) return a.Values.Select(v => new VarValue(v)).ToList();

        if (a.Field is not null)
        {
            var fmt = schema.Fields.FirstOrDefault(f => f.Key == a.Field)?.Format;
            return values[a.Field] switch
            {
                List<string> l => l.Select(v => new VarValue(v, fmt)).ToList(),
                string s => FieldValues.SplitLines(s).Select(v => new VarValue(v, fmt)).ToList(),
                _ => new List<VarValue>(),
            };
        }

        if (!TryResolveInt(a.From, values, out var from, res, $"'{a.Name}' start")) return null;
        if (!TryResolveInt(a.To, values, out var to, res, $"'{a.Name}' end")) return null;
        var step = a.Step;
        if (step == 0) { res.Errors.Add($"'{a.Name}': step can't be 0."); return null; }
        if ((to - from) / (double)step < 0) { res.Errors.Add($"'{a.Name}': range {from}..{to} is empty with step {step}."); return null; }
        var count = (to - from) / step + 1;
        if (count > MaxLabels) { res.Errors.Add($"'{a.Name}' would produce {count:N0} values; the limit is {MaxLabels:N0}."); return null; }

        // Inherit the format of the field that sets the range, e.g. "000" on "first sample".
        var fmtKey = SchemaValidator.RefKey(a.From) ?? SchemaValidator.RefKey(a.To);
        var rangeFmt = schema.Fields.FirstOrDefault(f => f.Key == fmtKey)?.Format;
        var list = new List<VarValue>(count);
        for (var i = 0; i < count; i++) list.Add(new VarValue(from + i * step, rangeFmt));
        return list;
    }

    private static bool TryResolveInt(JsonNode? node, FieldValues values, out int result, ExpansionResult res, string what)
    {
        result = 0;
        if (node is JsonValue v && v.GetValueKind() == JsonValueKind.Number) { result = v.GetValue<int>(); return true; }
        var key = SchemaValidator.RefKey(node);
        if (key is not null && int.TryParse(key, out result)) return true;
        if (key is not null && values[key] is int i) { result = i; return true; }
        res.Errors.Add($"{what}: enter a whole number{(key is null ? "" : $" in '{key}'")}.");
        return false;
    }
}
