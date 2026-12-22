using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LabelForge.Core.Jobs;

/// <summary>One GitHub repository LabelForge knows as a library (templates, conditions, label pages).</summary>
public sealed record LibraryRepo(string FullName, bool Private, string Description, string DefaultBranch)
{
    public string Owner => FullName.Split('/')[0];
    public string Name => FullName.Split('/') is { Length: > 1 } p ? p[1] : "";
}

/// <summary>
/// Which of a GitHub account's repositories are LabelForge libraries, the list kept on the phone (so it isn't
/// looked up every time), and names for new libraries. A library made by LabelForge carries the topic
/// <see cref="Topic"/> and a description starting "LabelForge library"; one made by hand is recognised by
/// "labelforge" in its name, or because it was used as the library on this phone.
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

    /// <summary>A repository from GitHub's JSON (the list or one repository), or null without a full name.</summary>
    public static LibraryRepo? FromGitHub(JsonNode? repo) =>
        repo?["full_name"]?.ToString() is { Length: > 0 } full
            ? new LibraryRepo(full, repo["private"]?.GetValue<bool>() == true, repo["description"]?.ToString() ?? "",
                repo["default_branch"]?.ToString() is { Length: > 0 } b ? b : "main")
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
