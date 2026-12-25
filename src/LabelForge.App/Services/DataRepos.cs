using System.Text.Json;
using LabDomain.GitHub;

namespace LabelForge.App.Services;

/// <summary>
/// The data repositories this phone knows (labtrack pushes graphs and samples to them). They answer what a code on a
/// label stands for, so that scanning a slide's old label prints a new one with what is recorded now.
///
/// Templates, modules and label pages keep their own settings (<see cref="GitHubLibraryService"/>); this is only
/// about data, which LabelForge reads and never writes.
/// </summary>
public sealed class DataRepos
{
    private const string ListKey = "data.repos";
    private const string TokenKey = "data.token.";
    private readonly Dictionary<string, string?> _tokens = new(StringComparer.OrdinalIgnoreCase);

    public sealed record Known(string Name, bool Private);

    /// <summary>The repositories, in the order they were added.</summary>
    public IReadOnlyList<Known> All =>
        JsonSerializer.Deserialize<List<Known>>(Preferences.Get(ListKey, "[]")) ?? new List<Known>();

    public bool Any => All.Count > 0;

    private static void Save(IEnumerable<Known> all) => Preferences.Set(ListKey, JsonSerializer.Serialize(all.ToList()));

    /// <summary>Where contents already read are kept, so that they are read once.</summary>
    private static string Cache => Path.Combine(FileSystem.CacheDirectory, "labdomain");

    private async Task<string?> TokenAsync(string name)
    {
        if (!_tokens.TryGetValue(name, out var token))
            _tokens[name] = token = await CloudConfig.GetSecretAsync(TokenKey + name.ToLowerInvariant());
        return token;
    }

    public async Task<Repository> RepoAsync(string name) => new(name, await TokenAsync(name), Cache);

    /// <summary>
    /// Checks the repository (and the token, where there is one), then remembers it. Says what it holds, so that a
    /// repository of templates isn't added here by mistake.
    /// </summary>
    public async Task<Known> AddAsync(string typed, string? token)
    {
        var name = Repository.ReadName(typed) ?? throw new InvalidOperationException($"\"{typed.Trim()}\" isn't a repository: write owner/name.");
        token = token?.Trim() is { Length: > 0 } t ? t : null;
        var info = await new Repository(name, token).InfoAsync();
        if (info.Role is not Role.Data)
            throw new InvalidOperationException(info.Role is null
                ? $"{info.Name} doesn't say what it holds. labtrack marks a repository when it first pushes to it."
                : $"{info.Name} holds {info.Role.ToString()!.ToLowerInvariant()}, not data. Data repositories are the ones labtrack pushes graphs to.");
        await CloudConfig.SetSecretAsync(TokenKey + info.Name.ToLowerInvariant(), token);
        _tokens[info.Name] = token;
        var all = All.Where(r => !r.Name.Equals(info.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        all.Add(new Known(info.Name, info.Private));
        Save(all);
        return all[^1];
    }

    public async Task ForgetAsync(string name)
    {
        Save(All.Where(r => !r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
        await CloudConfig.SetSecretAsync(TokenKey + name.ToLowerInvariant(), null);
        _tokens.Remove(name);
    }

    /// <summary>Whether a scanned text could be a code on a label: "SL-A0004", "RL-12".</summary>
    public static bool LooksLikeCode(string text)
    {
        var s = text.Trim();
        if (s.Length is < 3 or > 24 || !s.Contains('-')) return false;
        var parts = s.Split('-');
        return parts.Length == 2 && parts[0].Length > 0 && parts[0].All(char.IsAsciiLetter)
               && parts[1].Length > 0 && parts[1].All(char.IsAsciiLetterOrDigit) && parts[1].Any(char.IsAsciiDigit);
    }

    public sealed record Found(string Repo, LabDomain.GitHub.Known What);

    /// <summary>
    /// What a code stands for, from every repository this phone knows. Normally one; two computers may have given the
    /// same code before they had letters, and then the person picks. Repositories that can't be reached are reported.
    /// </summary>
    public async Task<(List<Found> Found, List<string> Problems)> LookUpAsync(string code)
    {
        var (found, problems) = (new List<Found>(), new List<string>());
        foreach (var repo in All)
        {
            try
            {
                var there = await (await RepoAsync(repo.Name)).LookUpAsync(code);
                found.AddRange(there.Select(k => new Found(repo.Name, k)));
            }
            catch (GitHubException e) { problems.Add($"{repo.Name}: {e.Message}"); }
        }
        return (found, problems);
    }
}
