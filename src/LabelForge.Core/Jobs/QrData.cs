namespace LabelForge.Core.Jobs;

/// <summary>
/// Reads back the text that LabelForge puts in a label's QR code ("LabelForge {template}" then "key = value" lines).
/// </summary>
public sealed record QrData(string TemplateId, IReadOnlyList<(string Key, string Value)> Entries)
{
    public const string Header = "LabelForge";

    /// <summary>Null if the text isn't from a LabelForge label.</summary>
    public static QrData? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var first = lines[0].Trim();
        if (!first.StartsWith(Header + " ", StringComparison.Ordinal) && first != Header) return null;
        var entries = new List<(string, string)>();
        foreach (var raw in lines.Skip(1))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) continue;
            var eq = line.IndexOf(" = ", StringComparison.Ordinal);
            if (eq > 0) entries.Add((line[..eq].Trim(), line[(eq + 3)..].Trim()));
            else if (entries.Count > 0) entries[^1] = (entries[^1].Item1, entries[^1].Item2 + "\n" + line.Trim()); // wrapped value
            else entries.Add(("", line.Trim()));
        }
        return new QrData(first.Length > Header.Length ? first[(Header.Length + 1)..].Trim() : "", entries);
    }

    /// <summary>"date_sectioned" → "Date sectioned".</summary>
    public static string Humanize(string key)
    {
        if (key.Length == 0) return key;
        var s = key.Replace('_', ' ').Replace('.', ' ');
        return char.ToUpperInvariant(s[0]) + s[1..];
    }
}
