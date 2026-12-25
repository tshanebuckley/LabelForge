using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LabDomain;
using LabelForge.Core.Conditions;
using LabelForge.Core.Schema;

namespace LabelForge.Core.Jobs;

/// <summary>One field of a lablink message: a name, a scalar value and what it means.</summary>
public sealed record LinkField(string Name, object? Value, string Doc);

/// <summary>
/// Turns a scanned label's details into the fields of a lablink message (YAML with the meaning of each field as a
/// comment). Field names follow lablink's rules (a letter or '_', then letters, digits, '_', '.', '-'); values
/// become numbers or true/false where they plainly are, text otherwise; each field is documented with its name on
/// the label, its help text, units and where it came from, so the desktop can line it up with its own metadata.
/// </summary>
public static partial class LinkFields
{
    /// <summary>What LabelForge sends. The receiver's QR code lists the kinds it accepts.</summary>
    public const string PreferredKind = "labelforge.label";

    /// <summary>The field a labdomain document travels in, as its compact code: labdomain's own name for it.</summary>
    public const string DocumentField = LabDomain.Doc.LinkField;

    /// <summary>
    /// The receiver's kind for a labdomain document, if it accepts one. The name is labdomain's own
    /// (<see cref="LabDomain.Doc.LinkKind"/>, section 4 of its spec), so LabelForge and the receiver agree on it by both using
    /// labdomain rather than by agreeing anything with each other. Null when the receiver takes no such kind, and
    /// then flat fields are sent as before — so a desktop program that has not been updated is unaffected.
    /// </summary>
    public static string? DocumentKindOf(IReadOnlyList<string> kinds) =>
        kinds.FirstOrDefault(k => k.Equals(LabDomain.Doc.LinkKind, StringComparison.OrdinalIgnoreCase));

    /// <summary>The kind to send: LabelForge's own if the receiver accepts it, else one for metadata, else its first.</summary>
    public static string? ChooseKind(IReadOnlyList<string> kinds) =>
        kinds.FirstOrDefault(k => k.Equals(PreferredKind, StringComparison.OrdinalIgnoreCase))
        ?? kinds.FirstOrDefault(k => k.Contains("label", StringComparison.OrdinalIgnoreCase))
        ?? kinds.FirstOrDefault(k => k.Contains("metadata", StringComparison.OrdinalIgnoreCase))
        ?? kinds.FirstOrDefault();

    /// <summary>A sentence describing a message that carries labtrack's own document.</summary>
    public static string DocumentDescription(Doc document, LabelSchema? schema)
    {
        var item = document.Items.FirstOrDefault();
        var what = item?.Code is { Length: > 0 } c ? c : "one thing";
        var from = string.IsNullOrWhiteSpace(document.From) ? "labtrack" : document.From;
        return $"{what}, as {from} recorded it, passed on by LabelForge"
               + (schema is null ? "." : $" (the label was printed from \"{schema.Name}\").");
    }

    /// <summary>A sentence describing the message as a whole.</summary>
    public static string Description(QrData data, LabelSchema? schema) =>
        schema is null
            ? $"Label details scanned with LabelForge (template {data.TemplateId})."
            : $"Label details scanned with LabelForge; the label was printed from the template \"{schema.Name}\" ({schema.Id}).";

    /// <summary>The fields: the template first, then every detail on the label, in the label's order.</summary>
    public static List<LinkField> From(QrData data, LabelSchema? schema, ConditionLibrary? library)
    {
        var fields = new List<LinkField>
        {
            new("labelforge_template", data.TemplateId,
                schema is null ? "LabelForge template the label was printed from." : $"LabelForge template the label was printed from: {schema.Name}."),
        };
        var used = new HashSet<string>(StringComparer.Ordinal) { "labelforge_template" };
        foreach (var (key, raw) in data.Entries)
        {
            if (key.Length == 0) continue;
            var name = Unique(SafeName(key), used);
            fields.Add(new(name, Typed(raw), Doc(key, schema, library)));
        }
        return fields;
    }

    /// <summary>What a detail means, from the template and the condition library.</summary>
    public static string Doc(string key, LabelSchema? schema, ConditionLibrary? library)
    {
        var parts = new List<string>();
        if (schema?.Fields.FirstOrDefault(f => f.Key == key) is { } f)
        {
            parts.Add(f.DisplayLabel.TrimEnd('.') + ".");
            if (FirstSentence(f.Help) is { Length: > 0 } h) parts.Add(h);
            if (f.Type == FieldTypes.Date) parts.Add("A date (year-month-day).");
            if (f.Options is { Count: > 0 } o) parts.Add("One of: " + string.Join(", ", o) + ".");
        }
        else if (schema?.Repeat.Counter?.Name == key)
            parts.Add("Label number within the print run.");
        else
        {
            var refDef = schema?.Conditions.FirstOrDefault(c => (c.Key ?? c.Ref) == key);
            if (library?.Find(refDef?.Ref ?? key) is { } def)
            {
                parts.Add(def.DisplayName.TrimEnd('.') + ".");
                if (FirstSentence(def.Description) is { Length: > 0 } h) parts.Add(h);
                if (def.Fields is { Count: > 0 } subs)
                {
                    var units = subs.Where(s => s.Units.Count > 0)
                        .Select(s => $"{s.DisplayLabel} in {string.Join(" or ", s.Units.Select(u => u.Value))}").ToList();
                    if (units.Count > 0) parts.Add(string.Join("; ", units) + ".");
                }
            }
            else parts.Add(QrData.Humanize(key) + ".");
        }
        return string.Join(" ", parts);
    }

    /// <summary>The first sentence of a help text: what the field is (the rest is usually how to fill it in).</summary>
    private static string FirstSentence(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var t = text.Trim();
        var m = Regex.Match(t, @"^.*?[.!?](?=\s|$)");
        var first = (m.Success ? m.Value : t).Trim().TrimEnd('.');
        return first.Length > 0 ? first + "." : "";
    }

    /// <summary>A number or true/false where the text plainly is one (in the invariant format), else the text.</summary>
    public static object? Typed(string raw)
    {
        var s = raw.Trim();
        if (s.Length == 0) return null;
        if (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s.Equals("yes", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.Equals("false", StringComparison.OrdinalIgnoreCase) || s.Equals("no", StringComparison.OrdinalIgnoreCase)) return false;
        // Leading zeros are identifiers ("007"), not numbers.
        if (IntRegex().IsMatch(s) && !(s.Length > 1 && s.TrimStart('-')[0] == '0')
            && long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return l;
        if (DecRegex().IsMatch(s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        return raw.Replace("\r", "").Trim();
    }

    /// <summary>A name lablink accepts: "date sectioned" → "date_sectioned", "2nd" → "_2nd".</summary>
    public static string SafeName(string key)
    {
        var sb = new StringBuilder();
        foreach (var ch in key.Trim())
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.' or '-' ? ch : '_');
        var s = Regex.Replace(sb.ToString(), "_{2,}", "_").Trim('_');
        if (s.Length == 0) s = "field";
        if (!(char.IsAsciiLetter(s[0]) || s[0] == '_')) s = "_" + s;
        return s;
    }

    private static string Unique(string name, HashSet<string> used)
    {
        var n = name;
        for (var i = 2; !used.Add(n); i++) n = $"{name}_{i}";
        return n;
    }

    [GeneratedRegex(@"^-?\d{1,15}$")]
    private static partial Regex IntRegex();

    [GeneratedRegex(@"^-?\d+\.\d+$")]
    private static partial Regex DecRegex();
}
