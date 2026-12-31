using System.Text.Json;
using System.Text.Json.Nodes;
using LabelForge.Core.Conditions;
using LabelForge.Core.Schema;
using LabelForge.Core.Text;
using LabDomain;

namespace LabelForge.Core.Jobs;

/// <summary>One label to print, with every placeholder value it can use.</summary>
public sealed class LabelRecord
{
    public int Index { get; init; }                       // 1-based position in the job
    public required IReadOnlyDictionary<string, VarValue> Vars { get; init; }
    public required IReadOnlyDictionary<string, string> AxisValues { get; init; } // for cut grouping

    /// <summary>Per-item variables for "forEach" lines, keyed by path such as "panel.sections".</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, VarValue>>> Lists { get; init; }
        = new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, VarValue>>>();

    /// <summary>Every value of this label in one compact text, for an "all data" QR code.</summary>
    public string AllData { get; init; } = "";

    /// <summary>
    /// What a "link" QR code holds: the address of this label's page (see <see cref="LabelPages"/>). Set by the app
    /// before layout; a placeholder of the same length for the preview, the real address when printing.
    /// </summary>
    public string? Link { get; set; }

    /// <summary>The thing's own code (SL-A0004) where it has one: what a "code" QR code holds.</summary>
    public string? Code { get; init; }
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

    public static ExpansionResult Expand(LabelSchema schema, FieldValues values, DateTime today, ConditionLibrary library) =>
        Expand(schema, values, today, library, NoKeys, 0);

    private static readonly HashSet<string> NoKeys = new();

    /// <summary>
    /// Labels for a list of particular things sent by another program: one each (times the template's own repeats and
    /// copies), with the thing's values in place of the form's. See <see cref="LabItems"/>.
    /// </summary>
    public static ExpansionResult Expand(LabelSchema schema, FieldValues values, DateTime today, ConditionLibrary library, LabDomain.Doc job)
    {
        var res = new ExpansionResult();
        var given = LabItems.Provided(schema, job);
        foreach (var item in job.Items)
        {
            var one = Expand(schema, LabItems.Values(schema, library, values, item, given), today, library, given, res.Labels.Count);
            foreach (var e in one.Errors) if (!res.Errors.Contains(e)) res.Errors.Add(e); // (the form's problems are the same for each)
            foreach (var (key, message) in one.FieldErrors) res.FieldErrors.TryAdd(key, message);
            res.Warnings.AddRange(one.Warnings.Where(w => !res.Warnings.Contains(w)));
            res.Labels.AddRange(one.Labels);
            if (res.Labels.Count > MaxLabels) { res.Errors.Add($"This would print more than {MaxLabels:N0} labels, the limit."); break; }
        }
        if (job.Items.Count == 0) res.Errors.Add("There is nothing in this list to print labels for.");
        foreach (var l in res.Labels) ((Dictionary<string, VarValue>)l.Vars)["total"] = new VarValue(res.Labels.Count);
        return res;
    }

    /// <summary>
    /// <paramref name="given"/>: keys whose values came from another program with this one label's thing. They are printed as they
    /// are (nobody can correct them here), and a set condition among them is all this one thing's, so it doesn't multiply.
    /// </summary>
    private static ExpansionResult Expand(LabelSchema schema, FieldValues values, DateTime today, ConditionLibrary library, IReadOnlySet<string> given, int before)
    {
        var res = new ExpansionResult();
        ValidateValues(schema, values, res, given);
        var conditions = ResolveConditions(schema, values, library, res, given);
        if (!res.Ok) return res;

        // Base variables: field values with their default formats.
        var baseVars = new Dictionary<string, VarValue>(StringComparer.Ordinal)
        {
            ["today"] = new(today.Date, "yyyy-MM-dd"),
        };
        foreach (var f in schema.Fields) baseVars[f.Key] = new VarValue(values[f.Key], f.Format);

        // Conditions: singles are fixed values; sets become the outermost axes, in template order.
        var axes = new List<(string Name, List<VarValue> Values, Condition? Def, List<ConditionRecord>? Records)>();
        var baseLists = new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, VarValue>>>(StringComparer.Ordinal);
        var allData = new List<(string Key, Func<Dictionary<string, VarValue>, string> Value)>();
        foreach (var (key, def, enabled) in conditions)
        {
            if (!enabled) { baseVars[key] = new VarValue(""); continue; }
            if (given.Contains(key) && def.IsSet)
            {
                if (def.HasFields)
                {
                    var recs = values.SetRecords(key);
                    var joined = new Dictionary<string, List<IReadOnlyDictionary<string, VarValue>>>(StringComparer.Ordinal);
                    foreach (var r in recs)
                    {
                        var lists = new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, VarValue>>>(StringComparer.Ordinal);
                        RecordRenderer.Flatten(key, def, r, library, baseVars, lists);
                        foreach (var (path, list) in lists)
                        {
                            if (!joined.TryGetValue(path, out var all)) joined[path] = all = new();
                            all.AddRange(list);
                        }
                    }
                    foreach (var (path, list) in joined) baseLists[path] = list;
                    baseVars[key] = new VarValue(RecordRenderer.RenderList(def, recs, library, false));
                    var detail = RecordRenderer.RenderList(def, recs, library, true);
                    allData.Add((key, _ => detail));
                }
                else
                {
                    var list = values.SetValues(key);
                    var text = string.Join(def.Joiner, list.Select(v => def.Display(v)));
                    baseVars[key] = new VarValue(text, null, string.Join(def.Joiner, list.Select(def.ShortFor)));
                    allData.Add((key, _ => text));
                }
            }
            else if (def.HasFields && def.IsSet)
            {
                var recs = values.SetRecords(key);
                axes.Add((key, recs.Select(r => new VarValue(RecordRenderer.Render(def, r, library, false))).ToList(), def, recs));
                allData.Add((key, v => v.TryGetValue("\u0001" + key, out var d) ? TemplateString.FormatValue(d.Value, null) : ""));
            }
            else if (def.HasFields)
            {
                var rec = values.Record(key);
                baseVars[key] = new VarValue(RecordRenderer.Render(def, rec, library, false));
                RecordRenderer.Flatten(key, def, rec, library, baseVars, baseLists);
                var detail = RecordRenderer.Render(def, rec, library, true);
                allData.Add((key, _ => detail));
            }
            else if (def.IsSet)
            {
                axes.Add((key, values.SetValues(key).Select(v => v.Trim()).Where(v => v.Length > 0)
                                     .Select(v => new VarValue(def.Display(v), null, def.Input == ConditionInputs.Number ? def.Display(v) : def.ShortFor(v))).ToList(), null, null));
                allData.Add((key, v => TemplateString.FormatValue(v[key].Value, null)));
            }
            else
            {
                var v = (values[key] as string ?? "").Trim();
                var shown = def.Display(v);
                baseVars[key] = new VarValue(shown, null, def.Input == ConditionInputs.Number ? shown : def.ShortFor(v));
                var detail = def.Display(v, detail: true);
                allData.Add((key, _ => detail));
            }
        }

        // Then the template's own axes (e.g. replicates).
        foreach (var a in schema.Repeat.Axes)
        {
            var list = ResolveAxis(a, schema, values, res);
            if (list is null) return res;
            if (list.Count == 0) { res.Errors.Add($"'{a.Name}' has no values, so there is nothing to print."); return res; }
            axes.Add((a.Name, list, null, null));
            var axisName = a.Name;
            allData.Add((axisName, v => TemplateString.FormatValue(v[axisName].Value, v[axisName].DefaultFormat)));
        }

        var copies = 1;
        if (schema.Repeat.CopiesEach is { } cn && !TryResolveInt(cn, values, out copies, res, "copies")) return res;
        if (copies < 1) { res.Errors.Add("Copies must be at least 1."); return res; }

        long total = copies;
        foreach (var ax in axes) total *= ax.Values.Count;
        if (total > MaxLabels) { res.Errors.Add($"This would print {total:N0} labels; the limit is {MaxLabels:N0}. Check your ranges."); return res; }

        var counterStart = 1;
        if (schema.Repeat.Counter?.Start is { } sn && !TryResolveInt(sn, values, out counterStart, res, "counter start")) return res;
        var counterStep = schema.Repeat.Counter?.Step ?? 1;
        var counterFmt = schema.Repeat.Counter is null ? null
            : schema.Fields.FirstOrDefault(f => f.Key == SchemaValidator.RefKey(schema.Repeat.Counter.Start))?.Format;

        // Odometer over the axes (last axis changes fastest).
        var idx = new int[axes.Count];
        var n = before;
        while (true)
        {
            for (var copy = 1; copy <= copies; copy++)
            {
                var vars = new Dictionary<string, VarValue>(baseVars);
                var lists = new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, VarValue>>>(baseLists);
                var axisVals = new Dictionary<string, string>(StringComparer.Ordinal);
                for (var k = 0; k < axes.Count; k++)
                {
                    var v = axes[k].Values[idx[k]];
                    vars[axes[k].Name] = v;
                    axisVals[axes[k].Name] = TemplateString.FormatValue(v.Value, null);
                    if (axes[k].Def is { } rdef && axes[k].Records is { } recs)
                    {
                        var rec = recs[idx[k]];
                        RecordRenderer.Flatten(axes[k].Name, rdef, rec, library, vars, lists);
                        vars["\u0001" + axes[k].Name] = new VarValue(RecordRenderer.Render(rdef, rec, library, true)); // detail, QR only
                    }
                }
                if (schema.Repeat.Counter is { } c) vars[c.Name] = new VarValue(counterStart + n * counterStep, counterFmt);
                n++;
                vars["index"] = new VarValue(n);
                vars["total"] = new VarValue((int)total);
                vars["copy"] = new VarValue(copy);
                res.Labels.Add(new LabelRecord
                {
                    Index = n, Vars = vars, AxisValues = axisVals, Lists = lists,
                    AllData = BuildAllData(schema, values, vars, allData),
                    Code = Some(vars, "code"),
                });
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

    public static void ValidateValues(LabelSchema schema, FieldValues values, ExpansionResult res, IReadOnlySet<string>? given = null)
    {
        foreach (var f in schema.Fields)
        {
            if (given?.Contains(f.Key) == true) continue;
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

    /// A variable's text where it has one, else null.
    private static string? Some(IReadOnlyDictionary<string, VarValue> vars, string key) =>
        vars.TryGetValue(key, out var v) && TemplateString.FormatValue(v.Value, null) is { Length: > 0 } text ? text : null;

    /// <summary>
    /// One "key: value" line per value, for an "all data" QR code: template, running number, date and fields,
    /// then every condition in full detail, then the template's own axes. Empty values are left out.
    /// </summary>
    private static string BuildAllData(LabelSchema schema, FieldValues values, Dictionary<string, VarValue> vars,
                                       List<(string Key, Func<Dictionary<string, VarValue>, string> Value)> conditionData)
    {
        // Plain text, never "word:…" at the start: phone scanners treat a leading "scheme:" as a link and open
        // a browser. So: a title line, then "key = value" lines.
        // Keep the code small (a smaller code leaves room for text): set-up values that say nothing about the sample
        // (how many slides, the first number) and anything the template omits are left out.
        var omit = new HashSet<string>(schema.Qr?.Omit ?? new List<string>(), StringComparer.Ordinal);
        var lines = new List<string> { $"LabelForge {schema.Id}" };
        if (schema.Repeat.Counter is { } c && !omit.Contains(c.Name) && vars.TryGetValue(c.Name, out var n))
            lines.Add($"{c.Name} = {TemplateString.FormatValue(n.Value, n.DefaultFormat)}");
        foreach (var f in schema.Fields)
        {
            if (f.Type == FieldTypes.Bool || omit.Contains(f.Key) || IsReferenced(schema, f.Key)) continue;
            // Dates in the QR code are always ISO (yyyy-MM-dd), whatever the label shows.
            var v = !vars.TryGetValue(f.Key, out var vv) ? ""
                  : vv.Value is DateTime d ? d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                  : TemplateString.FormatValue(vv.Value, vv.DefaultFormat);
            if (v.Length > 0) lines.Add($"{f.Key} = {v}");
        }
        foreach (var (key, get) in conditionData)
        {
            if (omit.Contains(key)) continue;
            var v = get(vars);
            if (v.Length > 0) lines.Add($"{key} = {v}");
        }
        return string.Join("\n", lines);
    }

    private static void ValidateRecord(string key, Condition def, ConditionRecord rec, ConditionLibrary library,
                                       string path, ExpansionResult res, int depth)
    {
        if (depth > 4) return;
        foreach (var f in def.Fields)
        {
            var where = $"{path} › {f.DisplayLabel}";
            if (f.Type == FieldKinds.Items)
            {
                var child = f.Condition is null ? null : library.Find(f.Condition);
                if (child is null) { res.AddError(key, $"{where}: uses the condition '{f.Condition}', which isn't in the library."); continue; }
                var items = rec.Items(f.Key);
                if (items.Count < f.MinItems) res.AddError(key, $"{where}: add at least {f.MinItems}.");
                if (f.MaxItems is int max && items.Count > max) res.AddError(key, $"{where}: at most {max}.");
                for (var i = 0; i < items.Count; i++)
                    ValidateRecord(key, child, items[i], library, $"{path} › {child.DisplayName} {i + 1}", res, depth + 1);
                foreach (var dup in child.Fields.Where(cf => cf.Unique))
                {
                    var taken = items.Select(it => it.Text(dup.Key)).Where(t => t.Length > 0).GroupBy(t => t).FirstOrDefault(g => g.Count() > 1);
                    if (taken is not null) res.AddError(key, $"{where}: two have the same {dup.DisplayLabel.ToLowerInvariant()} ({taken.Key}).");
                }
                continue;
            }
            var v = rec.Text(f.Key).Trim();
            if (f.Required && v.Length == 0) res.AddError(key, $"{where} is required.");
            if (v.Length > 0 && f.Type == FieldKinds.Number && !IsNumber(v, f.Prefix))
                res.AddError(key, $"{where}: '{v}' isn't a number.");
            if (v.Length > 0 && f.Type == FieldKinds.Date &&
                !DateTime.TryParseExact(v, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
                res.AddError(key, $"{where}: '{v}' isn't a date (yyyy-MM-dd).");
            if (v.Length > 0 && f.MaxLength is int ml && v.Length > ml && f.ShortFor(v).Length > ml) res.AddError(key, $"{where}: '{v}' is longer than {ml} characters.");
            if (v.Length > 0 && f.Type == FieldKinds.Dropdown && !f.AllowCustom && f.Options.All(o => o.Value != v))
                res.AddError(key, $"{where}: '{v}' isn't one of the allowed values.");
        }
    }

    private static List<(string Key, Condition Def, bool Enabled)> ResolveConditions(
        LabelSchema schema, FieldValues values, ConditionLibrary library, ExpansionResult res, IReadOnlySet<string> given)
    {
        var list = new List<(string, Condition, bool)>();
        foreach (var r in schema.Conditions)
        {
            var key = r.EffectiveKey;
            var def = library.Find(r.Ref);
            if (def is null)
            {
                res.AddError(key, $"This template uses the condition '{r.Ref}', which isn't in your condition library.");
                continue;
            }
            var enabled = (!r.Optional && !given.Contains(key)) || values.IsEnabled(key);
            list.Add((key, def, enabled));
            if (!enabled || given.Contains(key)) continue;

            var name = def.DisplayName;
            if (def.HasFields)
            {
                var recs = def.IsSet ? values.SetRecords(key) : new List<ConditionRecord> { values.Record(key) };
                if (def.IsSet && recs.Count == 0) res.AddError(key, $"{name}: add at least one.");
                if (def.MaxItems is int mx && recs.Count > mx) res.AddError(key, $"{name}: at most {mx}.");
                for (var i = 0; i < recs.Count; i++)
                    ValidateRecord(key, def, recs[i], library, def.IsSet ? $"{name} {i + 1}" : name, res, 0);
                continue;
            }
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
                if (def.Input == ConditionInputs.Number && !IsNumber(e, def.Prefix))
                    res.AddError(key, $"{name}: '{e}' isn't a number.");
                if (def.MaxLength is int ml && e.Length > ml && def.ShortFor(e).Length > ml)
                    res.AddError(key, $"{name}: '{e}' is longer than {ml} characters.");
                if (def.Input == ConditionInputs.Dropdown && !def.AllowCustom && def.Options.All(o => o.Value != e))
                    res.AddError(key, $"{name}: '{e}' isn't one of the allowed values.");
            }
        }
        return list;
    }

    /// <summary>"45", "2.5" (or already prefixed, "d45") count as numbers.</summary>
    public static bool IsNumber(string v, string? prefix)
    {
        if (!string.IsNullOrEmpty(prefix) && v.StartsWith(prefix, StringComparison.Ordinal)) v = v[prefix.Length..];
        // "0.1" and "0,1" both count (phones in comma-decimal regions); the value prints as typed.
        return double.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d >= 0;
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
