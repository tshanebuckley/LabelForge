using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LabelForge.Core.Jobs;

/// <summary>One GitHub repository LabelForge knows as a library. <paramref name="Holds"/>: the one kind its
/// <see cref="LibraryFlag"/> file says it holds, or "" when that isn't known (no flag read yet).</summary>
public sealed record LibraryRepo(string FullName, bool Private, string Description, string DefaultBranch, string Holds = "")
{
    public string Owner => FullName.Split('/')[0];
    public string Name => FullName.Split('/') is { Length: > 1 } p ? p[1] : "";
    /// <summary>True if its flag says it holds <paramref name="kind"/> (a library holds one kind only).</summary>
    public bool CanHold(string kind) => Holds.Equals(kind, StringComparison.OrdinalIgnoreCase);
    public bool IsMarked => Holds.Length > 0;
}

/// <summary>
/// The file at the root of a repository that marks it as a LabelForge library and says which one kind it holds:
/// <code>
/// { "labelforge": 1, "holds": "templates" }
/// </code>
/// templates: label templates (templates/); conditions: modules, the reusable pieces templates are built from
/// (conditions/); labels: a label store, the pages QR codes link to (l/). Kinds never share a repository.
/// </summary>
public static class LibraryFlag
{
    public const string FileName = ".labelforge";
    public const string Templates = "templates", Conditions = "conditions", Labels = "labels";
    public static readonly string[] AllKinds = { Templates, Conditions, Labels };

    /// <summary>The kind a flag file names: "templates", "conditions" ("modules" too) or "labels"; "" when the
    /// file is a LabelForge flag that names none or several (it has to be chosen); null when it isn't a flag.</summary>
    public static string? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        JsonObject? o;
        try { o = JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { return null; }
        if (o is null || o["labelforge"] is null) return null;
        var named = o["holds"] switch
        {
            JsonArray a => a.Select(h => Known(h?.ToString())).Where(k => k is not null).Distinct().ToList(),
            JsonValue v => new List<string?> { Known(v.ToString()) }.Where(k => k is not null).ToList(),
            _ => new List<string?>(),
        };
        return named.Count == 1 ? named[0]! : "";
    }

    private static string? Known(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        Templates or "template" => Templates,
        Conditions or "condition" or "modules" or "module" => Conditions,
        Labels or "label" or "label pages" or "store" => Labels,
        _ => null,
    };

    /// <summary>The flag file for a repository holding <paramref name="kind"/>.</summary>
    public static string Text(string kind) =>
        new JsonObject { ["labelforge"] = 1, ["holds"] = Known(kind) ?? throw new ArgumentException("Unknown kind: " + kind) }
            .ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";

    /// <summary>How a kind reads on screen.</summary>
    public static string Describe(string kind) => kind switch
    {
        Templates => "templates",
        Conditions => "modules (conditions)",
        Labels => "label pages (a label store)",
        _ => "not marked yet",
    };
}

/// <summary>
/// Which of a GitHub account's repositories are LabelForge libraries, the list kept on the phone (so it isn't
/// looked up every time), and names for new libraries. A library is marked by its <see cref="LibraryFlag"/> file;
/// where that can't be read (a private repository LabelForge isn't linked to), by the topic <see cref="Topic"/>,
/// a description starting "LabelForge library" (libraries made in LabelForge), or "labelforge" in its name.
/// </summary>
public static class LibraryRepos
{
    public const string Topic = "labelforge-library";
    public const string DescriptionStart = "LabelForge library";
    public const string NewDescription = DescriptionStart + ": label templates, conditions and label pages.";
    public const string SuggestedName = "labelforge-library";

    /// <summary>True for a repository that looks like a LabelForge library from GitHub's list.</summary>
    public static bool IsLibrary(string fullName, string? description, IEnumerable<string>? topics) =>
        (topics ?? []).Contains(Topic, StringComparer.OrdinalIgnoreCase)
        || (description ?? "").StartsWith(DescriptionStart, StringComparison.OrdinalIgnoreCase)
        || (fullName.Split('/').LastOrDefault() ?? "").Contains("labelforge", StringComparison.OrdinalIgnoreCase);

    /// <summary>A repository from GitHub's JSON (the list or one repository), or null without a full name.
    /// The kept list's own JSON also carries "holds".</summary>
    public static LibraryRepo? FromGitHub(JsonNode? node) =>
        node is JsonObject repo && repo["full_name"]?.ToString() is { Length: > 0 } full
            ? new LibraryRepo(full, repo["private"] is JsonValue p && p.TryGetValue<bool>(out var priv) && priv, repo["description"]?.ToString() ?? "",
                repo["default_branch"]?.ToString() is { Length: > 0 } b ? b : "main", repo["holds"]?.ToString() ?? "")
            : null;

    public static bool IsLibrary(JsonNode? repo) =>
        repo?["full_name"]?.ToString() is { } full && IsLibrary(full, repo["description"]?.ToString(),
            (repo["topics"] as JsonArray)?.Select(t => t?.ToString() ?? ""));

    /// <summary>
    /// The kept list after a look on GitHub: the libraries found, plus those kept before that the look couldn't
    /// see (another account's, or one entered by hand) — <paramref name="keep"/> says which old ones stay
    /// (e.g. not those of the account just listed, which would have been found). Sorted by name.
    /// </summary>
    public static List<LibraryRepo> Merge(IEnumerable<LibraryRepo> found, IEnumerable<LibraryRepo> before, Func<LibraryRepo, bool> keep)
    {
        var all = new Dictionary<string, LibraryRepo>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in before.Where(keep)) all[r.FullName] = r;
        foreach (var r in found) all[r.FullName] = r;
        return all.Values.OrderBy(r => r.FullName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The list with <paramref name="repo"/> in it (added, or its details updated).</summary>
    public static List<LibraryRepo> With(IEnumerable<LibraryRepo> list, LibraryRepo repo) =>
        Merge(new[] { repo }, list, _ => true);

    public static string ToJson(IEnumerable<LibraryRepo> list) =>
        new JsonArray(list.Select(r => (JsonNode)new JsonObject
        {
            ["full_name"] = r.FullName, ["private"] = r.Private, ["description"] = r.Description, ["default_branch"] = r.DefaultBranch,
            ["holds"] = r.Holds,
        }).ToArray()).ToJsonString();

    public static List<LibraryRepo> FromJson(string? json)
    {
        try { return (JsonNode.Parse(json ?? "[]") as JsonArray ?? []).Select(FromGitHub).OfType<LibraryRepo>().ToList(); }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return new(); } // a damaged list: start again
    }

    /// <summary>Why a new repository name won't do (GitHub's rules), or null when it will.</summary>
    public static string? NameProblem(string? name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return "Give the new library a name.";
        if (name.Length > 100) return "That name is too long (GitHub allows 100 characters).";
        if (!Regex.IsMatch(name, "^[A-Za-z0-9._-]+$")) return "Use only letters, digits, - _ and . (no spaces).";
        if (name is "." or "..") return "That name isn't allowed.";
        return null;
    }

    /// <summary>"owner/name" from what was typed or pasted: a github.com address, owner/name, with or without .git.</summary>
    public static string Normalize(string? text)
    {
        var t = (text ?? "").Trim();
        var m = Regex.Match(t, @"github\.com[/:](?<o>[^/\s]+)/(?<n>[^/\s?#]+)", RegexOptions.IgnoreCase);
        if (m.Success) t = $"{m.Groups["o"].Value}/{m.Groups["n"].Value}";
        t = t.Trim().Trim('/');
        if (t.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) t = t[..^4];
        return t;
    }

    /// <summary>GitHub writes "2027-12-22 05:00:00 UTC" or "2027-12-22 05:00:00 -0500".</summary>
    public static DateTimeOffset? ParseTokenExpiry(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().Replace(" UTC", " +0000");
        var m = System.Text.RegularExpressions.Regex.Match(t, @"^(\d{4}-\d{2}-\d{2})[ T](\d{2}:\d{2}:\d{2})\s*([+-]\d{2}):?(\d{2})$");
        if (m.Success && DateTimeOffset.TryParse($"{m.Groups[1]}T{m.Groups[2]}{m.Groups[3]}:{m.Groups[4]}",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at)) return at;
        return DateTimeOffset.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out at) ? at : null;
    }
}
