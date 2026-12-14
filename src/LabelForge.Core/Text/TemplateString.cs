using System.Globalization;
using System.Text;

namespace LabelForge.Core.Text;

/// <summary>A value available to placeholders, with the format used when none is given and an optional short form.</summary>
public readonly record struct VarValue(object? Value, string? DefaultFormat = null, string? Short = null);

/// <summary>
/// Placeholder syntax: <c>{name}</c>, <c>{name:format}</c>, <c>{name|filter}</c>, <c>{name:format|filter}</c>.
/// Formats are .NET format strings ("000" pads to 3 digits, "yyyyMMdd" for dates).
/// Filters: short (a condition value's abbreviation), upper, lower, trim. Use <c>{{</c> and <c>}}</c> for literal braces.
/// </summary>
public static class TemplateString
{
    private readonly record struct Token(bool IsLiteral, string Text, string? Format, string[] Filters);

    public static IEnumerable<string> PlaceholderNames(string template)
    {
        foreach (var t in Tokenize(template, out _))
            if (!t.IsLiteral) yield return t.Text;
    }

    /// <summary>Returns a syntax error message, or null if the template is well formed.</summary>
    public static string? SyntaxError(string template)
    {
        Tokenize(template, out var error);
        return error;
    }

    public static string Render(string template, IReadOnlyDictionary<string, VarValue> vars, ICollection<string>? missing = null)
    {
        var sb = new StringBuilder();
        foreach (var t in Tokenize(template, out _))
        {
            if (t.IsLiteral) { sb.Append(t.Text); continue; }
            if (!vars.TryGetValue(t.Text, out var v))
            {
                missing?.Add(t.Text);
                sb.Append('{').Append(t.Text).Append('}');
                continue;
            }
            var s = t.Filters.Contains("short") && v.Short is { Length: > 0 } sh ? sh : FormatValue(v.Value, t.Format ?? v.DefaultFormat);
            foreach (var f in t.Filters)
            {
                s = f switch
                {
                    "upper" => s.ToUpperInvariant(),
                    "lower" => s.ToLowerInvariant(),
                    "trim" => s.Trim(),
                    _ => s,
                };
            }
            sb.Append(s);
        }
        return sb.ToString();
    }

    public static string FormatValue(object? value, string? format)
    {
        var inv = CultureInfo.InvariantCulture;
        return value switch
        {
            null => "",
            string s => s,
            int i => string.IsNullOrEmpty(format) ? i.ToString(inv) : i.ToString(format, inv),
            long l => string.IsNullOrEmpty(format) ? l.ToString(inv) : l.ToString(format, inv),
            double d => string.IsNullOrEmpty(format) ? d.ToString(inv) : d.ToString(format, inv),
            DateTime dt => dt.ToString(string.IsNullOrEmpty(format) ? "yyyy-MM-dd" : format, inv),
            bool b => b ? "yes" : "no",
            IEnumerable<string> list => string.Join(", ", list),
            _ => Convert.ToString(value, inv) ?? "",
        };
    }

    private static List<Token> Tokenize(string template, out string? error)
    {
        error = null;
        var tokens = new List<Token>();
        var lit = new StringBuilder();
        var i = 0;
        while (i < template.Length)
        {
            var c = template[i];
            if (c == '{' && i + 1 < template.Length && template[i + 1] == '{') { lit.Append('{'); i += 2; continue; }
            if (c == '}' && i + 1 < template.Length && template[i + 1] == '}') { lit.Append('}'); i += 2; continue; }
            if (c == '}') { error ??= $"Unmatched '}}' at position {i + 1}."; lit.Append(c); i++; continue; }
            if (c != '{') { lit.Append(c); i++; continue; }

            var end = template.IndexOf('}', i + 1);
            if (end < 0) { error ??= $"Unclosed '{{' at position {i + 1}."; lit.Append(template, i, template.Length - i); break; }

            if (lit.Length > 0) { tokens.Add(new Token(true, lit.ToString(), null, Array.Empty<string>())); lit.Clear(); }

            var body = template.Substring(i + 1, end - i - 1);
            var parts = body.Split('|');
            var head = parts[0];
            var filters = parts.Skip(1).Select(p => p.Trim().ToLowerInvariant()).Where(p => p.Length > 0).ToArray();
            string name = head, format = null!;
            var colon = head.IndexOf(':');
            if (colon >= 0) { name = head[..colon]; format = head[(colon + 1)..]; }
            name = name.Trim();
            if (name.Length == 0) error ??= $"Empty placeholder at position {i + 1}.";
            tokens.Add(new Token(false, name, string.IsNullOrEmpty(format) ? null : format, filters));
            i = end + 1;
        }
        if (lit.Length > 0) tokens.Add(new Token(true, lit.ToString(), null, Array.Empty<string>()));
        return tokens;
    }
}
