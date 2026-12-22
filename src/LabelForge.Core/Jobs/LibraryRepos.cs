using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LabelForge.Core.Jobs;

/// <summary>One GitHub repository LabelForge knows as a library. <paramref name="Holds"/>: what its
/// <see cref="LibraryFlag"/> file says it holds (comma-separated kinds), or "" when unknown (no flag read: anything).</summary>
public sealed record LibraryRepo(string FullName, bool Private, string Description, string DefaultBranch, string Holds = "")
{
    public string Owner => FullName.Split('/')[0];
    public string Name => FullName.Split('/') is { Length: > 1 } p ? p[1] : "";
    /// <summary>The kinds it holds (empty: unknown).</summary>
    public IReadOnlyList<string> Kinds => Holds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    /// <summary>True if it holds <paramref name="kind"/>, or nobody has said what it holds.</summary>
    public bool CanHold(string kind) => Kinds.Count == 0 || Kinds.Contains(kind, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The file at the root of a repository that marks it as a LabelForge library and says what it holds:
/// <code>
/// { "labelforge": 1, "holds": ["templates", "conditions", "labels"] }
/// </code>
/// templates: label templates (templates/); conditions: reusable condition sets (conditions/); labels: the
/// label pages QR codes link to (l/). One repository may hold any of them.
/// </summary>
public static class LibraryFlag
{
    public const string FileName = ".labelforge";
    public const string Templates = "templates", Conditions = "conditions", Labels = "labels";
    public static readonly string[] AllKinds = { Templates, Conditions, Labels };

    /// <summary>What a flag file says the repository holds (comma-separated, known kinds only, in order), or null
    /// if the text isn't a LabelForge flag. A flag without "holds" holds everything.</summary>
    public static string? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        JsonObject? o;
        try { o = JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { return null; }
        if (o is null || o["labelforge"] is null) return null;
        if (o["holds"] is not JsonArray holds) return string.Join(",", AllKinds);
        var named = holds.Select(h => h?.ToString().Trim().ToLowerInvariant()).ToHashSet();
        return string.Join(",", AllKinds.Where(named.Contains));
    }

    /// <summary>The flag file for a repository holding <paramref name="kinds"/>.</summary>
    public static string Text(IEnumerable<string> kinds) =>
        new JsonObject
        {
            ["labelforge"] = 1,
            ["holds"] = new JsonArray(AllKinds.Where(k => kinds.Contains(k, StringComparer.OrdinalIgnoreCase)).Select(k => (JsonNode)k).ToArray()),
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";

    /// <summary>How the kinds read on screen: "templates, conditions and label pages".</summary>
    public static string Describe(IReadOnlyList<string> kinds)
    {
        var names = kinds.Select(k => k == Labels ? "label pages" : k).ToList();
        return names.Count switch { 0 => "anything", 1 => names[0], _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1] };
    }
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
    public static LibraryRepo? FromGitHub(JsonNode? repo) =>
        repo?["full_name"]?.ToString() is { Length: > 0 } full
            ? new LibraryRepo(full, repo["private"]?.GetValue<bool>() == true, repo["description"]?.ToString() ?? "",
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
        catch (JsonException) { return new(); }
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
}
