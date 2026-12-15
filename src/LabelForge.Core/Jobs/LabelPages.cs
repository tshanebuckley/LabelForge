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

    public static string PathFor(string id) => $"{Folder}/{id}.md";

    /// <summary>
    /// The page's web address. <paramref name="pages"/>: the shorter GitHub Pages address
    /// (owner.github.io/repo/l/id; the repository must have Pages switched on). Otherwise the file on github.com,
    /// which works with no set-up.
    /// </summary>
    public static string Url(string repo, string branch, bool pages, string id)
    {
        var (owner, name) = Split(repo);
        if (pages)
        {
            var host = $"{owner.ToLowerInvariant()}.github.io";
            return name.Equals(host, StringComparison.OrdinalIgnoreCase)
                ? $"https://{host}/{Folder}/{id}"
                : $"https://{host}/{name}/{Folder}/{id}";
        }
        return $"https://github.com/{owner}/{name}/blob/{branch}/{Folder}/{id}.md";
    }

    /// <summary>The page id if <paramref name="url"/> is a label page of <paramref name="repo"/> (either address style).</summary>
    public static string? IdFromUrl(string? url, string repo)
    {
        if (string.IsNullOrWhiteSpace(url) || !repo.Contains('/')) return null;
        var (owner, name) = Split(repo);
        var id = $"(?<id>[{Alphabet}]{{{IdLength}}})";
        var patterns = new[]
        {
            $@"^https?://github\.com/{Regex.Escape(owner)}/{Regex.Escape(name)}/blob/[^/]+/{Folder}/{id}\.md$",
            $@"^https?://{Regex.Escape(owner)}\.github\.io/{Regex.Escape(name)}/{Folder}/{id}(\.html|\.md)?/?$",
            $@"^https?://{Regex.Escape(name)}/{Folder}/{id}(\.html|\.md)?/?$", // the owner.github.io repository itself
        };
        foreach (var p in patterns)
        {
            var m = Regex.Match(url.Trim(), p, RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups["id"].Value.ToLowerInvariant();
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
