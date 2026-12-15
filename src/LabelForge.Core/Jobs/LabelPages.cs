using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LabelForge.Core.Jobs;

/// <summary>
/// Label pages: one small Markdown file per printed label, kept in a GitHub repository, so the label's QR code
/// only has to hold a short web address. Any phone camera opens it in the browser; LabelForge's own scanner reads
/// the details back from the page.
/// </summary>
public static class LabelPages
{
    /// <summary>Folder in the repository (short, because it is part of every address).</summary>
    public const string Folder = "l";

    /// <summary>Lower-case Crockford base 32 (no i, l, o, u): easy to read out, 5 bits per character.</summary>
    private const string Alphabet = "0123456789abcdefghjkmnpqrstvwxyz";

    /// <summary>8 characters = 40 random bits: no realistic chance of two labels getting the same page.</summary>
    public const int IdLength = 8;

    /// <summary>Digits of the day's counter (001_…): fixed, so every address of a day has the same length.</summary>
    public const int CountDigits = 3;

    /// <summary>Stands in for a page id in the preview (same length, so the code has the same size).</summary>
    public static readonly string PlaceholderId = new('0', IdLength);

    public static string NewId()
    {
        Span<byte> bytes = stackalloc byte[IdLength];
        RandomNumberGenerator.Fill(bytes);
        var sb = new StringBuilder(IdLength);
        foreach (var b in bytes) sb.Append(Alphabet[b & 31]);
        return sb.ToString();
    }

    /// <summary>
    /// A page's name inside <see cref="Folder"/>: a folder for the day, then the day's running number and a random
    /// id, e.g. "2026-12-14/007_k3q9x2ma". The number keeps a day's pages in print order; the id makes the name
    /// unique even if two phones print on the same day.
    /// </summary>
    public static string PageName(DateTime day, int count, string id) =>
        $"{day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}/{count.ToString(new string('0', CountDigits), System.Globalization.CultureInfo.InvariantCulture)}_{id}";

    /// <summary>The preview's stand-in name for today (same length as the real ones).</summary>
    public static string PlaceholderName(DateTime day) => PageName(day, 1, PlaceholderId);

    /// <summary>The day's folder in the repository, e.g. "l/2026-12-14".</summary>
    public static string DayFolder(DateTime day) =>
        $"{Folder}/{day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>The next running number for a day, from the file names already in its folder (highest + 1).</summary>
    public static int NextCount(IEnumerable<string> fileNames)
    {
        var max = 0;
        foreach (var f in fileNames)
        {
            var m = Regex.Match(f, @"^(\d+)_");
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n)) max = Math.Max(max, n);
        }
        return max + 1;
    }

    public static string PathFor(string pageName) => $"{Folder}/{pageName}.md";

    /// <summary>
    /// The page's web address. <paramref name="pages"/>: the shorter GitHub Pages address
    /// (owner.github.io/repo/l/day/name; the repository must have Pages switched on). Otherwise the file on
    /// github.com, which works with no set-up. Both follow the branch (not a fixed commit).
    /// </summary>
    public static string Url(string repo, string branch, bool pages, string pageName)
    {
        var (owner, name) = Split(repo);
        if (pages)
        {
            var host = $"{owner.ToLowerInvariant()}.github.io";
            return name.Equals(host, StringComparison.OrdinalIgnoreCase)
                ? $"https://{host}/{Folder}/{pageName}"
                : $"https://{host}/{name}/{Folder}/{pageName}";
        }
        return $"https://github.com/{owner}/{name}/blob/{branch}/{Folder}/{pageName}.md";
    }

    /// <summary>The page name if <paramref name="url"/> is a label page of <paramref name="repo"/> (either address style).</summary>
    public static string? PageNameFromUrl(string? url, string repo)
    {
        if (string.IsNullOrWhiteSpace(url) || !repo.Contains('/')) return null;
        var (owner, name) = Split(repo);
        var page = $@"(?<page>\d{{4}}-\d{{2}}-\d{{2}}/\d{{{CountDigits},}}_[{Alphabet}]{{{IdLength}}})";
        var patterns = new[]
        {
            $@"^https?://github\.com/{Regex.Escape(owner)}/{Regex.Escape(name)}/blob/[^/]+/{Folder}/{page}\.md$",
            $@"^https?://{Regex.Escape(owner)}\.github\.io/{Regex.Escape(name)}/{Folder}/{page}(\.html|\.md)?/?$",
            $@"^https?://{Regex.Escape(name)}/{Folder}/{page}(\.html|\.md)?/?$", // the owner.github.io repository itself
        };
        foreach (var p in patterns)
        {
            var m = Regex.Match(url.Trim(), p, RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups["page"].Value.ToLowerInvariant();
        }
        return null;
    }

    /// <summary>
    /// The page: a heading, a readable table of every detail, and the same details as LabelForge's QR text in a
    /// code block (which LabelForge's scanner reads back with <see cref="ParseMarkdown"/>).
    /// </summary>
    public static string Markdown(LabelRecord rec, string heading, string templateName, DateTime printed,
                                  Func<string, string>? displayName = null)
    {
        var data = QrData.Parse(rec.AllData);
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(Safe(heading.Length > 0 ? heading : templateName)).AppendLine();
        sb.Append("Printed ").Append(printed.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture))
          .Append(" with LabelForge · template ").AppendLine(Cell(templateName)).AppendLine();
        if (data is not null && data.Entries.Count > 0)
        {
            sb.AppendLine("| Detail | Value |").AppendLine("|---|---|");
            foreach (var (key, value) in data.Entries)
                sb.Append("| ").Append(Cell(displayName?.Invoke(key) ?? QrData.Humanize(key))).Append(" | ")
                  .Append(Cell(value.Replace("; ", "\n"))).AppendLine(" |");
            sb.AppendLine();
        }
        // The same details as text, for LabelForge's scanner (and for copying).
        sb.AppendLine("## Data").AppendLine();
        sb.AppendLine("```text").AppendLine(Safe(rec.AllData).Replace("```", "'''")).AppendLine("```");
        return sb.ToString();
    }

    /// <summary>The label's details from a page made by <see cref="Markdown"/>, or null.</summary>
    public static QrData? ParseMarkdown(string? markdown)
    {
        if (markdown is null) return null;
        var m = Regex.Match(markdown.Replace("\r\n", "\n"), "```text\n(?<d>.*?)\n```", RegexOptions.Singleline);
        return m.Success ? QrData.Parse(m.Groups["d"].Value) : null;
    }

    private static (string Owner, string Name) Split(string repo)
    {
        var parts = repo.Trim().Trim('/').Split('/');
        return (parts[0], parts.Length > 1 ? parts[1] : "");
    }

    /// <summary>GitHub Pages runs pages through Liquid: break up its {{ }} and {% %} so values print as typed.</summary>
    private static string Safe(string s) => s.Replace("{{", "{ {").Replace("{%", "{ %").Replace("%}", "% }").Replace("}}", "} }");

    private static string Cell(string s)
    {
        var e = new StringBuilder();
        foreach (var ch in Safe(s))
        {
            if (ch == '\n') e.Append("<br>");
            else if (ch is '|' or '\\' or '*' or '_' or '`' or '<' or '>' or '[' or ']' or '#') e.Append('\\').Append(ch);
            else if (ch != '\r') e.Append(ch);
        }
        return e.ToString();
    }
}
