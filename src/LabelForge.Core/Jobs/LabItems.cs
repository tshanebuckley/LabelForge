using System.Globalization;
using LabDomain;
using LabelForge.Core.Conditions;
using LabelForge.Core.Schema;

// LabDomain 0.5.0 carries a form vocabulary of its own, so FieldKinds now names two things: this
// app's, and the shared one. They describe the same idea -- that is the duplication the shared
// contract exists to end -- but until this app's conditions move onto it, the name here means this
// app's. Deleting this alias is part of that move, not a tidy-up.
using FieldKinds = LabelForge.Core.Conditions.FieldKinds;

namespace LabelForge.Core.Jobs;

/// <summary>
/// Labels for a list of particular things (slides, tubes) that another program sent as a QR code (labdomain): one label
/// per thing, each with its own values, on whichever template is chosen.
///
/// A thing's values go where the template has a place for them: conditions by their id (cell_line, panel,
/// virus_infection…) and fields by their key (code, box, date_collected…, see <see cref="FieldKeys"/>). What the template has no
/// place for goes into its "details" field, so that the QR code on the label leaves nothing out.
/// </summary>
public static class LabItems
{
    /// <summary>The field that takes everything the template has no place of its own for.</summary>
    public const string DetailsKey = "details";
    private const string AgeCondition = "organoid_age";

    private static readonly Dictionary<string, Func<Item, object?>> Sources = new(StringComparer.Ordinal)
    {
        ["code"] = i => i.Code,
        ["type"] = i => i.Type,
        ["name"] = i => i.Label,
        ["count"] = i => i.Count,
        ["date_collected"] = i => Item.Day(i.Collected),
        ["date_fixed"] = i => Item.Day(i.Fixed),
        ["date_made"] = i => Item.Day(i.Made),
        ["date_sectioned"] = i => i.What == "slide" ? Item.Day(i.Made) : null,
        ["storage_unit"] = i => i.Place?.Unit,
        ["box"] = i => i.Place?.Box,
        ["position"] = i => i.Place?.Position,
        ["from"] = i => Lineage(i),
    };

    /// <summary>Template fields with these keys are filled in from each thing.</summary>
    public static IReadOnlyCollection<string> FieldKeys => Sources.Keys;

    /// <summary>What a thing was made from, as one line: "P-0001 A5", or several joined by commas.</summary>
    /// <remarks>
    /// This came out of <c>Details["From"]</c> until LabDomain 0.5.0 -- a line labtrack had already
    /// joined, with a well stuck to its code by a space, so a code containing a space read as a well.
    /// It is a list of codes now, and this is the only place that flattens one.
    /// </remarks>
    static string? Lineage(Item i) =>
        i.MadeFrom is { Count: > 0 } from ? string.Join(", ", from.Select(s => s.Named())) : null;

    /// <summary>"6 slides", "1 tube".</summary>
    public static string Count(Doc job)
    {
        var what = job.Items.Select(i => i.What ?? "").Distinct().ToList() is [{ Length: > 0 } one] ? one : "item";
        return job.Items.Count == 1 ? $"1 {what}" : $"{job.Items.Count} {what}s";
    }

    /// <summary>Whether a template says it is for these things ("items": ["slide", "coverslip"]).</summary>
    public static bool IsFor(LabelSchema schema, Doc job) =>
        schema.Items is { Count: > 0 } kinds && job.Items.All(i => kinds.Contains(i.What ?? "", StringComparer.OrdinalIgnoreCase));

    /// <summary>The template's conditions and fields that the things fill in; the rest is chosen on the Print screen, for all of them.</summary>
    public static HashSet<string> Provided(LabelSchema schema, Doc job)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in schema.Fields)
            if (Sources.ContainsKey(f.Key) || f.Key == DetailsKey) keys.Add(f.Key);
        foreach (var r in schema.Conditions)
            if (job.Items.Any(i => Has(i, r.Ref))) keys.Add(r.EffectiveKey);
        return keys;
    }

    private static bool Has(Item i, string condition) =>
        i.Of?.ContainsKey(condition) == true || (condition == AgeCondition && i.AgeDays is not null) || Records(i, condition).Any();

    private static IEnumerable<Exposure> Records(Item i, string condition) =>
        (i.Stains ?? new()).Concat(i.Exposures ?? new()).Where(x => x.Condition == condition);

    /// <summary>The Print screen's values with one thing's own in their place.</summary>
    public static FieldValues Values(LabelSchema schema, ConditionLibrary library, FieldValues all, Item item, IReadOnlySet<string> provided)
    {
        var v = all.Copy();
        var used = new HashSet<string>(StringComparer.Ordinal); // what has found its place
        foreach (var r in schema.Conditions)
        {
            var key = r.EffectiveKey;
            if (!provided.Contains(key)) continue;
            var def = library.Find(r.Ref);
            var records = Records(item, r.Ref).Select(x => ToRecord(x, def)).ToList();
            var text = item.Of?.GetValueOrDefault(r.Ref) ?? (r.Ref == AgeCondition ? item.AgeDays?.ToString(CultureInfo.InvariantCulture) : null);
            if (def is { HasFields: true })
            {
                if (def.IsSet) v[key] = records; else v[key] = records.LastOrDefault() ?? new ConditionRecord();
            }
            else if (def is { IsSet: true }) v[key] = text is null ? new List<string>() : new List<string> { text };
            else v[key] = text ?? "";
            if (records.Count > 0 || text is not null) { v.Disabled.Remove(key); used.Add(r.Ref); }
            else v.Disabled.Add(key); // others of the job have it; this one doesn't
        }
        foreach (var f in schema.Fields)
        {
            if (!Sources.TryGetValue(f.Key, out var source)) continue;
            var value = source(item);
            v[f.Key] = f.Type switch
            {
                FieldTypes.Date => value as DateTime?,
                FieldTypes.Integer => value is int n ? n : int.TryParse(value?.ToString(), out var p) ? p : null,
                FieldTypes.List => value is null ? new List<string>() : new List<string> { value.ToString()! },
                _ => value is DateTime d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
            };
            used.Add(f.Key);
        }
        if (schema.Fields.Any(f => f.Key == DetailsKey)) v[DetailsKey] = Rest(item, library, used);
        return v;
    }

    /// <summary>A record for LabelForge's condition: the days it was applied and ended go into its date fields, where it has them.</summary>
    private static ConditionRecord ToRecord(Exposure x, ConditionDef? def)
    {
        var r = x.Record is null ? new ConditionRecord() : ConditionRecord.FromJson(x.Record);
        void Date(string key, string? when)
        {
            if (Item.Day(when) is { } d && r.Text(key).Length == 0 && def?.Fields.Any(f => f.Key == key && f.Type == FieldKinds.Date) == true)
                r.Values[key] = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        Date("date", x.From);
        Date("applied", x.From);
        Date("withdrawn", x.Until);
        return r;
    }

    /// <summary>What the template has no place for, as "Name: value; Name: value".</summary>
    private static string Rest(Item item, ConditionLibrary library, HashSet<string> used)
    {
        var parts = new List<string>();
        void Add(string name, string? value) { if (!string.IsNullOrWhiteSpace(value)) parts.Add($"{name}: {value.Trim()}"); }
        string Name(string id) => library.Find(id)?.DisplayName ?? QrData.Humanize(id);

        if (!used.Contains("name")) Add("Label", item.Label);
        foreach (var (id, value) in item.Of ?? new())
            if (!used.Contains(id)) Add(Name(id), value);
        if (!used.Contains(AgeCondition)) Add("Age", item.AgeDays is { } age ? $"day {age}" : null);
        if (!used.Contains("count")) Add("Count", item.Count?.ToString(CultureInfo.InvariantCulture));
        if (!used.Contains("date_collected") && item.Collected != item.Fixed?[..10]) Add("Collected", item.Collected);
        if (!used.Contains("date_fixed")) Add("Fixed", item.Fixed?.Replace('T', ' '));
        if (!used.Contains("date_made") && !(used.Contains("date_sectioned") && item.What == "slide")) Add("Made", item.Made?.Replace('T', ' '));
        foreach (var x in (item.Exposures ?? new()).Concat(item.Stains ?? new()))
        {
            var def = library.Find(x.Condition);
            if (!used.Contains(x.Condition))
            {
                var days = (Item.Day(x.From), Item.Day(x.Until)) switch
                {
                    ({ } a, { } b) => $" ({a:yyyy-MM-dd} to {b:yyyy-MM-dd})",
                    ({ } a, null) => $" (from {a:yyyy-MM-dd})",
                    _ => "",
                };
                var text = x.Text is { Length: > 0 } t ? t
                         : x.Record is null ? "" : def is { HasFields: true } ? RecordRenderer.Render(def, ConditionRecord.FromJson(x.Record), library, detail: true)
                         : Plain(ConditionRecord.FromJson(x.Record));
                Add(Name(x.Condition), text.Length > 0 ? text + days : null);
            }
            else
            {
                // The days, where the condition has no date field for them (a staining's day).
                bool HasDate(params string[] keys) => def?.Fields.Any(f => keys.Contains(f.Key) && f.Type == FieldKinds.Date) == true;
                var name = item.Stains?.Contains(x) == true ? "Stained" : Name(x.Condition) + " from";
                if (!HasDate("date", "applied") && Item.Day(x.From) is { } from) Add(name, from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                if (!HasDate("withdrawn") && Item.Day(x.Until) is { } until) Add(Name(x.Condition) + " until", until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                if (def is not null && x.Record is not null) Unknown(def, ConditionRecord.FromJson(x.Record), "");
            }
        }
        if (item.Place is { } p)
        {
            var place = new List<string>();
            if (!used.Contains("storage_unit") && p.Unit is { Length: > 0 }) place.Add(p.Unit);
            if (p.Temperature is { } c) place.Add($"{c.ToString(CultureInfo.InvariantCulture)} °C");
            if (!used.Contains("box") && p.Box is { Length: > 0 }) place.Add($"box {p.Box}");
            if (!used.Contains("position") && p.Position is { Length: > 0 }) place.Add(p.Position);
            Add("Stored", string.Join(", ", place));
        }
        if (!used.Contains("from") && Lineage(item) is { Length: > 0 } madeFrom) Add("From", madeFrom);
        foreach (var (name, value) in item.Details ?? new())
            Add(name, value);
        return string.Join("; ", parts);

        // Values this phone's condition has no field for (a stain's secondary, with an older condition file).
        void Unknown(ConditionDef def, ConditionRecord r, string of)
        {
            var known = def.Fields.SelectMany(f => new[] { f.Key, f.UnitKey }).ToHashSet();
            var name = def.Fields.Select(f => r.Text(f.Key)).FirstOrDefault(t => t.Length > 0) ?? def.DisplayName;
            foreach (var (key, value) in r.Values)
                if (value is string s && !known.Contains(key)) Add($"{(of.Length > 0 ? of + " " : "")}{name} {QrData.Humanize(key).ToLowerInvariant()}", s);
            foreach (var f in def.Fields.Where(f => f.Type == FieldKinds.Items && f.Condition is not null))
                if (library.Find(f.Condition!) is { } child)
                    foreach (var one in r.Items(f.Key)) Unknown(child, one, child.Fields.Any(c => c.Type == FieldKinds.Items) ? "" : of.Length > 0 ? of : Position(def, r));
        }
        static string Position(ConditionDef def, ConditionRecord r) =>
            def.Fields.FirstOrDefault(f => f.Unique) is { } f ? f.ShortFor(r.Text(f.Key)) : "";
    }

    /// <summary>A record of a condition this phone doesn't have: its values one after another.</summary>
    private static string Plain(ConditionRecord r) =>
        string.Join(" ", r.Values.Select(p => p.Value switch
        {
            string s => s,
            List<ConditionRecord> l => string.Join(", ", l.Select(Plain)),
            _ => "",
        }).Where(s => s.Length > 0));

    /// <summary>
    /// The one thing in a labtrack job with this code, as a document of its own. labtrack gave LabelForge the whole
    /// job; a desktop program is looking at one slide's images, so it is sent that slide and not the rest.
    /// Null when the job has no such code.
    /// </summary>
    public static Doc? One(Doc job, string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var want = code.Trim();
        var item = job.Items.FirstOrDefault(i => string.Equals(i.Code, want, StringComparison.OrdinalIgnoreCase));
        if (item is null) return null;
        var one = Doc.FromJson(job.ToJson());
        one.Items.Clear();
        one.Items.Add(item);
        return one;
    }

    /// <summary>
    /// The first of these labtrack jobs holding this code, as a one-thing document. The jobs are the `LabJob` of the
    /// runs LabelForge has saved: labtrack's own document, kept when the labels were made, so the details can be
    /// passed on later without the slide's own QR code having to carry them.
    /// </summary>
    public static Doc? Find(IEnumerable<string?> jobsAsJson, string code)
    {
        foreach (var json in jobsAsJson)
        {
            if (string.IsNullOrWhiteSpace(json)) continue;
            Doc job;
            try { job = Doc.FromJson(json); }
            catch { continue; }   // a run saved by another version: passed over, not thrown
            if (One(job, code) is { } one) return one;
        }
        return null;
    }
}
