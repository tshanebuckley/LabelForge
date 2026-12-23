using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LabelForge.Core.Jobs;

namespace LabelForge.App.Services;

/// <summary>
/// The shared library: a GitHub repository with templates/*.json and conditions/*.json.
/// Anyone can browse and import from a public library without signing in. Publishing needs a GitHub sign-in with
/// token that can write to that repository: a fine-grained token the user makes and approves on github.com.
/// </summary>
public sealed class GitHubLibraryService
{
    // Two kinds of token, both fine-grained tokens the user makes and approves on github.com (no OAuth app):
    //  - the account token ("Connect to GitHub"): all repositories, Metadata read (names, descriptions, topics) and
    //    Repository creation — it lists the libraries and makes new ones, and can't read or change any files;
    //  - a token per library ("Link"): only that repository, Contents read and write — publishing and label pages.
    private const string AccountKey = "github.account";
    private const string AccountUserKey = "github.account.user";
    private const string LegacyTokenKey = "github.token";       // before: one token for the one library
    private const string LegacyUserKey = "github.user";
    private const string LinkedKey = "github.linked";           // which libraries have a token (names only)
    private const string LegacyRepoKey = "github.legacy.repo";  // the library the earlier single token was for
    private readonly CloudConfig _config;
    private static readonly HttpClient Http = CreateClient();

    public GitHubLibraryService(CloudConfig config)
    {
        _config = config;
        // An earlier connection (one token for the library) becomes that library's link.
        if (Preferences.ContainsKey(LegacyUserKey) && !Preferences.ContainsKey(LinkedKey) && HasLibrary)
        {
            SetLinked(_config.LibraryRepo, true);
            Preferences.Set(LegacyRepoKey, _config.LibraryRepo);
        }
    }

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LabelForge", "1.0"));
        return c;
    }

    public sealed record Item(string Kind, string Name, string Path, string Sha);

    /// <summary>The GitHub account connected for listing and making libraries, or null.</summary>
    public string? AccountUser => Preferences.Get(AccountUserKey, (string?)null);
    /// <summary>Who LabelForge is connected as, for display: the account, or the user of an earlier connection.</summary>
    public string? SignedInAs => AccountUser ?? Preferences.Get(LegacyUserKey, (string?)null);
    public CloudConfig Config => _config;
    /// <summary>A templates library is chosen.</summary>
    public bool HasLibrary => Has(LibraryFlag.Templates);
    /// <summary>The library (templates and conditions) has a token: LabelForge can publish there.</summary>
    public bool CanPublish => CanSave(LibraryFlag.Templates);
    /// <summary>A label store is chosen (where label pages go).</summary>
    public bool HasStore => Has(LibraryFlag.Labels);
    /// <summary>The label store has a token: label pages can be saved when printing.</summary>
    public bool CanSavePages => CanSave(LibraryFlag.Labels);

    /// <summary>The chosen library for <paramref name="kind"/> (templates, conditions = modules, labels), or "".</summary>
    public string RepoFor(string kind) => kind switch
    {
        LibraryFlag.Conditions => _config.ConditionsRepo,
        LibraryFlag.Labels => _config.StoreRepo,
        _ => _config.LibraryRepo,
    };

    private string BranchFor(string kind) => kind switch
    {
        LibraryFlag.Conditions => _config.ConditionsBranch,
        LibraryFlag.Labels => _config.StoreBranch,
        _ => _config.LibraryBranch,
    };

    /// <summary>A library is chosen for <paramref name="kind"/>, and its flag doesn't say it holds something else
    /// (kinds never share a repository; an old shared library that isn't marked yet still counts).</summary>
    public bool Has(string kind)
    {
        var repo = RepoFor(kind);
        if (!repo.Contains('/')) return false;
        var known = _config.Libraries.FirstOrDefault(l => l.FullName.Equals(repo, StringComparison.OrdinalIgnoreCase));
        return known is null || !known.IsMarked || known.CanHold(kind);
    }
    /// <summary>The chosen library for <paramref name="kind"/> is linked: LabelForge can save there.</summary>
    public bool CanSave(string kind) => Has(kind) && IsLinked(RepoFor(kind));
    public string WebUrlFor(string kind) => $"https://github.com/{RepoFor(kind)}";

    /// <summary>Chooses <paramref name="repo"/> as the library for the kind it holds (a library holds one kind).</summary>
    public void UseFor(LibraryRepo repo)
    {
        switch (repo.Holds)
        {
            case LibraryFlag.Templates: Use(repo); break;
            case LibraryFlag.Conditions:
                _config.Libraries = LibraryRepos.With(_config.Libraries, repo);
                _config.ConditionsRepo = repo.FullName;
                _config.ConditionsBranch = repo.DefaultBranch;
                break;
            case LibraryFlag.Labels: UseStore(repo); break;
            default: throw new InvalidOperationException($"Link {repo.FullName} and choose what it holds first.");
        }
    }

    private static string RepoKey(string repo) => "github.repo." + repo.ToLowerInvariant();

    public bool IsLinked(string repo) => LinkedNames().Contains(repo, StringComparer.OrdinalIgnoreCase);

    private static List<string> LinkedNames() =>
        Preferences.Get(LinkedKey, "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

    private static void SetLinked(string repo, bool linked)
    {
        var names = LinkedNames().Where(n => !n.Equals(repo, StringComparison.OrdinalIgnoreCase)).ToList();
        if (linked) names.Add(repo);
        Preferences.Set(LinkedKey, string.Join("\n", names));
    }

    /// <summary>The token for calls about <paramref name="repo"/>: its link, else (an earlier connection) the old
    /// single token, else the account token (enough to read public repositories with a higher rate limit).</summary>
    private static async Task<string?> TokenForRepoAsync(string repo) =>
        await CloudConfig.GetSecretAsync(RepoKey(repo))
        ?? (IsLegacy(repo) ? await CloudConfig.GetSecretAsync(LegacyTokenKey) : null)
        ?? await CloudConfig.GetSecretAsync(AccountKey);

    private static bool IsLegacyName(string repo) => Preferences.Get(LegacyRepoKey, "").Equals(repo, StringComparison.OrdinalIgnoreCase);

    private static bool IsLegacy(string repo) =>
        Preferences.Get(LegacyRepoKey, "").Equals(repo, StringComparison.OrdinalIgnoreCase) && LinkedNames().Contains(repo, StringComparer.OrdinalIgnoreCase);

    private static async Task<string?> TokenForUrlAsync(string url)
    {
        var m = Regex.Match(url, @"^https://api\.github\.com/repos/(?<o>[^/?]+)/(?<n>[^/?]+)");
        return m.Success ? await TokenForRepoAsync($"{m.Groups["o"].Value}/{m.Groups["n"].Value}") : await CloudConfig.GetSecretAsync(AccountKey);
    }

    private static string Query(params string?[] parts) =>
        "https://github.com/settings/personal-access-tokens/new?" + string.Join("&", parts.Where(p => p is not null));

    private static string Q(string key, string value) => key + "=" + Uri.EscapeDataString(value);

    // ------------------------------------------------------------------ the account (list and make libraries)

    /// <summary>GitHub's new-token page filled in for the account token: Metadata read and Repository creation
    /// read/write, one year. The user chooses "All repositories" there (GitHub has no link parameter for it).</summary>
    public string AccountTokenUrl => Query(
        Q("name", $"LabelForge account {DateTime.Now:yyMMdd-HHmm}"),
        Q("description", "LabelForge app: list your LabelForge libraries and make new ones. Choose All repositories below. It can't read or change files."),
        "expires_in=365", "metadata=read", "repository_creation=write");

    /// <summary>Checks a pasted account token and keeps it in secure storage, then refreshes the list of libraries.</summary>
    public async Task ConnectAccountAsync(string token, CancellationToken ct = default)
    {
        token = CheckShape(token);
        JsonNode? first;
        try { first = (await SendAsync(HttpMethod.Get, "https://api.github.com/user/repos?per_page=1", null, ct, token) as JsonArray)?.FirstOrDefault(); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized) { throw NotAccepted(); }
        string login = first?["owner"]?["login"]?.ToString() ?? "GitHub";
        try { login = (await SendAsync(HttpMethod.Get, "https://api.github.com/user", null, ct, token))?["login"]?.ToString() ?? login; }
        catch { /* the name is only for display */ }
        await CloudConfig.SetSecretAsync(AccountKey, token);
        Preferences.Set(AccountUserKey, login);
        await KeepExpiryAsync(AccountKey, "https://api.github.com/user", token, ct);
        try { await RefreshLibrariesAsync(ct); } catch { /* the list can be refreshed later */ }
    }

    public async Task DisconnectAccountAsync()
    {
        await CloudConfig.SetSecretAsync(AccountKey, null);
        Preferences.Remove(AccountUserKey);
        Preferences.Remove(AccountKey + ExpiresSuffix);
    }

    // ------------------------------------------------------------------ links (one token per library)

    /// <summary>GitHub's new-token page filled in for linking <paramref name="repo"/>: Contents read/write, one year,
    /// its owner. The user picks "Only select repositories" → that repository there.</summary>
    public string LinkTokenUrl(string repo) => Query(
        // GitHub wants every token's name different and at most 40 characters: the date and time keep a new token
        // for the same library apart ("LabelForge " 11 + name 17 + " yyMMdd-HHmm" 12 = 40)
        Q("name", $"LabelForge {Shorten(repo.Split('/').Last(), 17)} {DateTime.Now:yyMMdd-HHmm}"),
        Q("description", $"LabelForge app: publish templates, conditions and label pages to {repo}. Choose Only select repositories → {repo} below."),
        "expires_in=365", "contents=write", Q("target_name", repo.Split('/')[0]));

    /// <summary>Checks a pasted token against <paramref name="repo"/> and keeps it as that library's link; adds the
    /// <see cref="LibraryFlag"/> file if it has none. Returns a note for the user, or null.</summary>
    public async Task<string?> LinkAsync(string repo, string token, string? kind = null, CancellationToken ct = default)
    {
        token = CheckShape(token);
        JsonNode? found;
        try { found = await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{repo}", null, ct, token); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized) { throw NotAccepted(); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException($"This token can't see {repo}. When making it, choose \"Only select repositories\" and pick {repo}.");
        }
        // reading its files shows the token has Contents (an empty repository answers 404, which is fine)
        try { await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{repo}/contents/", null, ct, token); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { }
        catch (HttpRequestException e) when (Refused(e) && e.StatusCode == HttpStatusCode.Forbidden)
        {
            throw new InvalidOperationException("This token can't read the repository's files. Make it with Contents: read and write.");
        }
        // What it holds: its flag file, written now if it has none. Before keeping the token: a token that can't
        // write there (read-only, or made for another library) must not replace one that works.
        var r = LibraryRepos.FromGitHub(found);
        var planned = r is null ? null : _config.Libraries.FirstOrDefault(k => k.FullName.Equals(r.FullName, StringComparison.OrdinalIgnoreCase))?.Holds;
        string? wrote = null;
        if (r is not null)
        {
            try
            {
                var (holds, w, existing) = await EnsureFlagAsync(r, kind ?? (planned is { Length: > 0 } p ? p : null), token, ct);
                // Writing the flag proved the token can save there; with a flag already there, a dry run does.
                // (no flag and nothing written: any file at the top of the repository will do)
                if (!w && (existing ?? await AnyFileAsync(r, token, ct)) is { } probe && !await CanWriteAsync(r, probe, token, ct))
                    throw new HttpRequestException("can't write", null, HttpStatusCode.Forbidden);
                r = r with { Holds = holds };
                if (w) wrote = $"Linked. LabelForge added {LibraryFlag.FileName} to it: a library of {LibraryFlag.Describe(holds)}.";
                else if (holds.Length == 0) wrote = $"Linked. Its {LibraryFlag.FileName} doesn't name one kind: choose what it holds (What it holds).";
                else if (kind is not null && kind != holds) wrote = $"Linked. Its {LibraryFlag.FileName} already says it holds {LibraryFlag.Describe(holds)}; change that with What it holds.";
            }
            catch (HttpRequestException e) when (Refused(e))
            {
                throw new InvalidOperationException($"This token can't save to {repo}. Make it with \"Only select repositories\" → {repo} and Contents: read and write.");
            }
            catch (HttpRequestException e) { wrote = $"Linked, but {LibraryFlag.FileName} couldn't be added ({e.Message}). Try What it holds later."; }
        }

        var renewed = IsLinked(repo);
        await CloudConfig.SetSecretAsync(RepoKey(repo), token);
        SetLinked(repo, true);
        await KeepExpiryAsync(RepoKey(repo), $"https://api.github.com/repos/{repo}", token, ct);
        if (renewed) await DropLegacyAsync(repo); // the new token replaces the earlier single connection too
        if (r is null) return null;
        _config.Libraries = LibraryRepos.With(_config.Libraries, r);
        ChooseIfOnly(_config.Libraries);
        if (renewed && wrote is null) wrote = $"The new token is in use for {repo}. Revoke the old one on GitHub (Manage tokens) when you like.";
        return wrote;
    }

    public async Task UnlinkAsync(string repo)
    {
        await CloudConfig.SetSecretAsync(RepoKey(repo), null);
        Preferences.Remove(RepoKey(repo) + ExpiresSuffix);
        SetLinked(repo, false);
        await DropLegacyAsync(repo);
    }

    private static async Task DropLegacyAsync(string repo)
    {
        if (IsLegacyName(repo))
        {
            await CloudConfig.SetSecretAsync(LegacyTokenKey, null); // the earlier connection was this library's
            Preferences.Remove(LegacyUserKey);
            Preferences.Remove(LegacyRepoKey);
        }
    }

    /// <summary>GitHub said no to the token (403/404), not "too many requests" (also a 403).</summary>
    private static bool Refused(HttpRequestException e) =>
        e.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound
        && !e.Message.Contains("limit", StringComparison.OrdinalIgnoreCase);

    private static InvalidOperationException NotAccepted() =>
        new("GitHub doesn't accept this token. Copy the whole token again (it's shown only once after Generate token), or make another one.");

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max];

    // ------------------------------------------------------------------ when tokens run out

    private const string ExpiresSuffix = ".expires";

    /// <summary>When the library's link token runs out (GitHub says so with each answer), or null if it doesn't or
    /// isn't known.</summary>
    public DateTimeOffset? LinkExpires(string repo) => Expiry(RepoKey(repo));

    /// <summary>When the account token runs out, or null.</summary>
    public DateTimeOffset? AccountExpires => Expiry(AccountKey);

    private static DateTimeOffset? Expiry(string key) =>
        DateTimeOffset.TryParse(Preferences.Get(key + ExpiresSuffix, ""), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// <summary>Asks GitHub once when <paramref name="token"/> runs out and keeps the answer next to it.</summary>
    private static async Task KeepExpiryAsync(string key, string url, string token, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (res.Headers.TryGetValues("github-authentication-token-expiration", out var v) && LibraryRepos.ParseTokenExpiry(v.FirstOrDefault()) is { } at)
                Preferences.Set(key + ExpiresSuffix, at.ToString("O"));
            else if (res.StatusCode == HttpStatusCode.Unauthorized)
                Preferences.Set(key + ExpiresSuffix, DateTimeOffset.UtcNow.ToString("O")); // already expired or revoked
            else if (res.IsSuccessStatusCode)
                Preferences.Set(key + ExpiresSuffix, "never"); // a token without an end date: not asked again
        }
        catch { /* only for showing when to renew */ }
    }

    private static string CheckShape(string token)
    {
        token = token.Trim();
        if (token.Length < 20 || token.Any(char.IsWhiteSpace))
            throw new ArgumentException("That doesn't look like a GitHub token. Copy the whole token (it starts with github_pat_) and paste again.");
        return token;
    }

    // ------------------------------------------------------------------ which libraries (kept on the phone)

    /// <summary>The libraries this phone knows, the active one always among them.</summary>
    public IReadOnlyList<LibraryRepo> Libraries
    {
        get
        {
            var list = _config.Libraries;
            if (HasLibrary && !list.Any(l => l.FullName.Equals(_config.LibraryRepo, StringComparison.OrdinalIgnoreCase)))
                list = LibraryRepos.With(list, new LibraryRepo(_config.LibraryRepo, false, "", _config.LibraryBranch));
            if (HasStore && !list.Any(l => l.FullName.Equals(_config.StoreRepo, StringComparison.OrdinalIgnoreCase)))
                list = LibraryRepos.With(list, new LibraryRepo(_config.StoreRepo, false, "", _config.StoreBranch));
            if (Has(LibraryFlag.Conditions) && !list.Any(l => l.FullName.Equals(_config.ConditionsRepo, StringComparison.OrdinalIgnoreCase)))
                list = LibraryRepos.With(list, new LibraryRepo(_config.ConditionsRepo, false, "", _config.ConditionsBranch));
            return list;
        }
    }

    /// <summary>
    /// Asks GitHub which LabelForge libraries there are and keeps the list. With the account connected: every
    /// repository it can see (yours, your organisations', shared with you). Otherwise: the public repositories of
    /// the active library's owner. Libraries kept before that this look can't see stay in the list.
    /// </summary>
    public async Task<IReadOnlyList<LibraryRepo>> RefreshLibrariesAsync(CancellationToken ct = default)
    {
        var token = await CloudConfig.GetSecretAsync(AccountKey);
        string? owner;
        string url;
        if (!string.IsNullOrEmpty(token)) { owner = AccountUser; url = "https://api.github.com/user/repos?per_page=100&sort=updated&affiliation=owner,collaborator,organization_member"; }
        else if (LibraryFlag.AllKinds.Select(RepoFor).FirstOrDefault(n => n.Contains('/')) is { } any)
        { owner = any.Split('/')[0]; url = $"https://api.github.com/users/{Uri.EscapeDataString(owner)}/repos?per_page=100&sort=updated"; }
        else throw new InvalidOperationException("Connect to GitHub (above) to list your libraries, or add a repository below.");

        var all = new List<(LibraryRepo Repo, bool Marked)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var page = 1; page <= 10; page++)   // up to 1000 repositories
        {
            var list = await SendAsync(HttpMethod.Get, $"{url}&page={page}", null, ct, token) as JsonArray ?? [];
            foreach (var o in list)
                if (LibraryRepos.FromGitHub(o) is { } r && seen.Add(r.FullName))
                    all.Add((r, LibraryRepos.IsLibrary(o) || IsLinked(r.FullName) || IsChosen(r.FullName)));
            if (list.Count < 100) break;
        }
        // The flag file says it's a library and what it holds. It can be read in public repositories and linked ones
        // (the account token sees no files); the 300 most recently changed are asked, a few at a time. Where it
        // can't be read, the name, description or topic decide.
        var flags = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        using (var gate = new SemaphoreSlim(6))
            await Task.WhenAll(all.Where(a => !a.Repo.Private || IsLinked(a.Repo.FullName)).Take(300).Select(async a =>
            {
                await gate.WaitAsync(ct);
                try { var f = await ReadFlagAsync(a.Repo, ct); lock (flags) flags[a.Repo.FullName] = f; }
                finally { gate.Release(); }
            }));
        var found = all
            .Where(a => flags.GetValueOrDefault(a.Repo.FullName) is not null || a.Marked)
            .Select(a => a.Repo with { Holds = flags.GetValueOrDefault(a.Repo.FullName)
                                              ?? _config.Libraries.FirstOrDefault(k => k.FullName.Equals(a.Repo.FullName, StringComparison.OrdinalIgnoreCase))?.Holds ?? "" })
            .ToList();
        // keep what this look couldn't have seen (another account's, added by hand); drop what it saw that isn't a
        // library, and the listed account's libraries that are gone (not the active or linked ones: offline or hidden)
        var kept = LibraryRepos.Merge(found, _config.Libraries, r =>
            !seen.Contains(r.FullName)
            && (owner is null || !r.Owner.Equals(owner, StringComparison.OrdinalIgnoreCase)
                || IsLinked(r.FullName) || IsChosen(r.FullName)));
        _config.Libraries = kept;
        _config.LibrariesCheckedAt = DateTimeOffset.Now;
        await FillExpiriesAsync(token, ct);
        ChooseIfOnly(kept);
        if (HasLibrary && kept.FirstOrDefault(l => l.FullName.Equals(_config.LibraryRepo, StringComparison.OrdinalIgnoreCase)) is { } lib)
            _config.LibraryRepo = lib.FullName; // GitHub's own capitals
        if (_config.HasOwnStore && kept.FirstOrDefault(l => l.FullName.Equals(_config.StoreRepo, StringComparison.OrdinalIgnoreCase)) is { } store)
            _config.StoreRepo = store.FullName;
        if (_config.HasOwnConditions && kept.FirstOrDefault(l => l.FullName.Equals(_config.ConditionsRepo, StringComparison.OrdinalIgnoreCase)) is { } mods)
            _config.ConditionsRepo = mods.FullName;
        return Libraries;
    }

    /// <summary>End dates for tokens saved before LabelForge kept them (or a token without one known yet).</summary>
    private static async Task FillExpiriesAsync(string? accountToken, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(accountToken) && !Preferences.ContainsKey(AccountKey + ExpiresSuffix))
            await KeepExpiryAsync(AccountKey, "https://api.github.com/user", accountToken, ct);
        foreach (var repo in LinkedNames().Take(20))
        {
            if (Preferences.ContainsKey(RepoKey(repo) + ExpiresSuffix)) continue;
            var token = await CloudConfig.GetSecretAsync(RepoKey(repo)) ?? (IsLegacy(repo) ? await CloudConfig.GetSecretAsync(LegacyTokenKey) : null);
            if (!string.IsNullOrEmpty(token)) await KeepExpiryAsync(RepoKey(repo), $"https://api.github.com/repos/{repo}", token, ct);
        }
    }

    private bool IsChosen(string repo) => LibraryFlag.AllKinds.Any(k => repo.Equals(RepoFor(k), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// For each kind with no usable library chosen (none, or one marked for another kind), the only library that
    /// holds it is chosen. A library in use is never switched away from here (that's the user's choice).
    /// </summary>
    private void ChooseIfOnly(IReadOnlyList<LibraryRepo> list)
    {
        foreach (var kind in LibraryFlag.AllKinds)
        {
            if (Has(kind)) continue;
            if (list.Where(l => l.CanHold(kind)).ToList() is [var only]) UseFor(only);
        }
    }

    /// <summary>What <paramref name="repo"/>'s flag file says it holds, or null without one (or none readable).</summary>
    private static async Task<string?> ReadFlagAsync(LibraryRepo repo, CancellationToken ct)
    {
        try
        {
            var o = await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{repo.FullName}/contents/{LibraryFlag.FileName}", null, ct) as JsonObject;
            return o?["content"]?.ToString() is { } b64 ? LibraryFlag.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64.Replace("\n", "")))) : null;
        }
        catch (HttpRequestException) { return null; }
        catch (FormatException) { return null; }
    }

    /// <summary>Makes <paramref name="repo"/> the library browsed for templates and conditions (and published to).</summary>
    public void Use(LibraryRepo repo)
    {
        _config.Libraries = LibraryRepos.With(_config.Libraries, repo);
        _config.LibraryRepo = repo.FullName;
        _config.LibraryBranch = repo.DefaultBranch;
    }

    /// <summary>Makes <paramref name="repo"/> the label store: label pages are saved there when printing (chosen
    /// with the QR code). Labels printed with another store still open from the scanner.</summary>
    public void UseStore(LibraryRepo repo)
    {
        _config.Libraries = LibraryRepos.With(_config.Libraries, repo);
        _config.StoreRepo = repo.FullName;
        _config.StoreBranch = repo.DefaultBranch;
    }

    /// <summary>The kind <paramref name="repo"/> holds, from its flag; writes the flag first if it has none, with
    /// <paramref name="kind"/> (needs the library linked). Returns the kind ("" if it must be chosen) and whether
    /// the flag was just written.</summary>
    /// <summary>The flag of <paramref name="repo"/> read with <paramref name="token"/>, written if it has none and a
    /// kind is given. <c>Existing</c> is the file that was already there (left as it is), else null.</summary>
    private async Task<(string Holds, bool Wrote, JsonObject? Existing)> EnsureFlagAsync(LibraryRepo repo, string? kind, string token, CancellationToken ct)
    {
        // read with the token being linked: the account token sees no files, and an earlier link may have run out
        JsonObject? file;
        try { file = await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{repo.FullName}/contents/{LibraryFlag.FileName}", null, ct, token) as JsonObject; }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { file = null; }
        if (file is not null)
        {
            string? holds = null;
            try { if (file["content"]?.ToString() is { } b64) holds = LibraryFlag.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64.Replace("\n", "")))); }
            catch (FormatException) { }
            return (holds ?? "", false, file); // there is a file: never overwritten here (What it holds does that)
        }
        if (kind is null) return ("", false, null);
        await SendAsync(HttpMethod.Put, $"https://api.github.com/repos/{repo.FullName}/contents/{LibraryFlag.FileName}", new JsonObject
        {
            ["message"] = "LabelForge: a library of " + LibraryFlag.Describe(kind),
            ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(LibraryFlag.Text(kind))),
        }, ct, token);
        return (kind, true, null);
    }

    /// <summary>
    /// A dry run of saving: puts the flag file back with its own contents but a version (sha) that isn't its own.
    /// GitHub checks the token's permission before the version, so a token that can't write there is refused
    /// (403/404) and one that can gets "not the current version" (409/422) — nothing is saved either way. Should
    /// GitHub ever take it anyway, the file is unchanged (its own contents). Only a clear refusal counts against
    /// the token: anything else (offline, an answer not expected) lets the link go ahead as before.
    /// </summary>
    /// <summary>A file at the top of <paramref name="repo"/> with its contents, for the dry run; null for an empty
    /// repository or when none can be read.</summary>
    private static async Task<JsonObject?> AnyFileAsync(LibraryRepo repo, string token, CancellationToken ct)
    {
        try
        {
            var top = await SendOnceAsync(HttpMethod.Get, $"https://api.github.com/repos/{repo.FullName}/contents/", null, ct, token) as JsonArray;
            var small = top?.OfType<JsonObject>().FirstOrDefault(f => f["type"]?.ToString() == "file" && (f["size"]?.GetValue<long>() ?? long.MaxValue) < 100_000);
            if (small?["path"]?.ToString() is not { } path) return null;
            return await SendOnceAsync(HttpMethod.Get, $"https://api.github.com/repos/{repo.FullName}/contents/{Uri.EscapeDataString(path)}", null, ct, token) as JsonObject;
        }
        catch (HttpRequestException) { return null; }
    }

    private static async Task<bool> CanWriteAsync(LibraryRepo repo, JsonObject existing, string token, CancellationToken ct)
    {
        var sha = existing["sha"]?.ToString() ?? "";
        var content = (existing["content"]?.ToString() ?? "").Replace("\n", "");
        var path = Uri.EscapeDataString(existing["path"]?.ToString() ?? LibraryFlag.FileName);
        if (content.Length == 0) return true; // nothing to put back safely: not tried
        var notIt = sha.StartsWith('0') ? new string('f', 40) : new string('0', 40);
        try
        {
            await SendOnceAsync(HttpMethod.Put, $"https://api.github.com/repos/{repo.FullName}/contents/{path}", new JsonObject
            {
                ["message"] = "LabelForge: link check (not saved)",
                ["content"] = content,
                ["sha"] = notIt,
            }, ct, token);
            return true; // taken after all: same contents, nothing changed
        }
        catch (HttpRequestException e) when (Refused(e)) { return false; }
        catch (HttpRequestException) { return true; } // 409/422 (or a rate limit): it may write; anything else: not known, don't block
    }

    /// <summary>Changes what a linked library holds (rewrites its flag file). It stops being the chosen library for
    /// what it held before.</summary>
    public async Task SetHoldsAsync(LibraryRepo repo, string kind, CancellationToken ct = default)
    {
        var token = await LinkTokenAsync(repo.FullName);
        var existing = await GetFileAsync(LibraryFlag.FileName, ct, repo.FullName, repo.DefaultBranch);
        var body = new JsonObject
        {
            ["message"] = "LabelForge: a library of " + LibraryFlag.Describe(kind),
            ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(LibraryFlag.Text(kind))),
        };
        if (existing is not null) body["sha"] = existing.Sha;
        await SendAsync(HttpMethod.Put, $"https://api.github.com/repos/{repo.FullName}/contents/{LibraryFlag.FileName}", body, ct, token);
        var changed = repo with { Holds = kind };
        _config.Libraries = LibraryRepos.With(_config.Libraries, changed);
        ChooseIfOnly(_config.Libraries);
    }

    /// <summary>Looks up a repository typed by hand (owner/name or its address) and adds it to the list (and makes
    /// it the active library if none is). When it can't be read (offline) it is added as typed, on branch main.</summary>
    public async Task<LibraryRepo> AddAsync(string typed, CancellationToken ct = default)
    {
        var name = LibraryRepos.Normalize(typed);
        if (!Regex.IsMatch(name, @"^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$"))
            throw new ArgumentException("Enter the repository as owner/name, for example your-lab/labelforge-library.");
        LibraryRepo repo;
        try { repo = LibraryRepos.FromGitHub(await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{name}", null, ct)) ?? new(name, false, "", "main"); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException($"GitHub has no repository {name} that LabelForge can see. For a private one, connect to GitHub first (or link it: it's added when linked).");
        }
        catch (HttpRequestException) { repo = new(name, false, "", "main"); }
        repo = repo with { Holds = await ReadFlagAsync(repo, ct) ?? "" };
        _config.Libraries = LibraryRepos.With(_config.Libraries, repo);
        ChooseIfOnly(_config.Libraries);
        return repo;
    }

    /// <summary>
    /// Makes a new repository on the connected account for a library (GitHub writes its first README; the
    /// description marks it as a LabelForge library) and adds it to the list. It still needs linking before
    /// LabelForge can save to it: the account token can't change files.
    /// </summary>
    public async Task<LibraryRepo> CreateLibraryAsync(string name, bool isPrivate, string kind, CancellationToken ct = default)
    {
        var token = await CloudConfig.GetSecretAsync(AccountKey)
                    ?? throw new UnauthorizedAccessException("Connect to GitHub first (Library settings).");
        name = name.Trim();
        if (LibraryRepos.NameProblem(name) is { } problem) throw new ArgumentException(problem);
        JsonNode? made;
        try
        {
            made = await SendAsync(HttpMethod.Post, "https://api.github.com/user/repos", new JsonObject
            {
                ["name"] = name,
                ["description"] = $"{LibraryRepos.DescriptionStart}: {LibraryFlag.Describe(kind)}.",
                ["private"] = isPrivate,
                ["auto_init"] = true,   // GitHub writes the README, so the account token needs no Contents
                ["has_issues"] = false,
                ["has_projects"] = false,
                ["has_wiki"] = false,
            }, ct, token);
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("The account token can't make repositories. On GitHub, give it Repository creation: read and write and \"All repositories\" (Manage tokens, then edit it), or connect again with a new account token.");
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            throw new InvalidOperationException($"GitHub didn't make \"{name}\": {e.Message.Replace("GitHub: ", "")} (a repository with that name may exist already: refresh the list, or pick another name).");
        }
        var repo = LibraryRepos.FromGitHub(made) ?? throw new InvalidOperationException("GitHub didn't say what it made.");
        repo = repo with { Holds = kind }; // its flag is written when it's linked (the account token can't write files)
        _config.Libraries = LibraryRepos.With(_config.Libraries, repo);
        ChooseIfOnly(_config.Libraries);
        return repo;
    }

    // ------------------------------------------------------------------ library

    private string Repo => _config.LibraryRepo is { Length: > 0 } r && r.Contains('/')
        ? r : throw new InvalidOperationException("Choose a library in Library settings (top of this screen).");

    private string RepoOf(string kind) => RepoFor(kind) is { Length: > 0 } r && r.Contains('/')
        ? r : throw new InvalidOperationException(kind == LibraryFlag.Conditions
            ? "Choose a modules library in Library settings (top of this screen)."
            : "Choose a templates library in Library settings (top of this screen).");

    private string Store => _config.StoreRepo is { Length: > 0 } r && r.Contains('/')
        ? r : throw new InvalidOperationException("Choose where label pages go: Print → On the label → QR code → a link.");

    /// <summary>Lists templates/ or conditions/ in the library. Missing folder = empty list.</summary>
    public async Task<List<Item>> ListAsync(string kind, CancellationToken ct = default)
    {
        var url = $"https://api.github.com/repos/{RepoOf(kind)}/contents/{kind}?ref={Uri.EscapeDataString(BranchFor(kind))}";
        JsonNode? res;
        try { res = await SendAsync(HttpMethod.Get, url, null, ct); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { return new(); }
        return (res as JsonArray ?? new JsonArray())
            .OfType<JsonObject>()
            .Where(o => o["type"]?.ToString() == "file" && (o["name"]?.ToString() ?? "").EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .Select(o => new Item(kind, Path.GetFileNameWithoutExtension(o["name"]!.ToString()), o["path"]!.ToString(), o["sha"]?.ToString() ?? ""))
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<string> DownloadAsync(Item item, CancellationToken ct = default) =>
        (await GetFileAsync(item.Path, ct, RepoOf(item.Kind), BranchFor(item.Kind)))?.Text ?? throw new FileNotFoundException(item.Path);

    /// <summary>Creates or updates templates/{id}.json or conditions/{id}.json. Returns the commit's web URL.</summary>
    public async Task<string?> PublishAsync(string kind, string id, string json, string message, CancellationToken ct = default)
    {
        var repo = RepoOf(kind);
        var token = await RequireTokenAsync(repo);
        var path = $"{kind}/{id}.json";
        var existing = await GetFileAsync(path, ct, repo, BranchFor(kind));
        if (existing?.Text == json) return null; // nothing changed
        var body = new JsonObject
        {
            ["message"] = message,
            ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)),
            ["branch"] = BranchFor(kind),
        };
        if (existing is not null) body["sha"] = existing.Sha;
        var res = await SendAsync(HttpMethod.Put, $"https://api.github.com/repos/{repo}/contents/{path}", body, ct, token);
        return res?["commit"]?["html_url"]?.ToString();
    }

    public string WebUrl => $"https://github.com/{_config.LibraryRepo}";

    // ------------------------------------------------------------------ label pages (QR codes that link to the details)

    /// <summary>The web address of a label page (see <see cref="LabelPages.PageName"/>), or null without a library repository.</summary>
    public string? LinkFor(string pageName) =>
        HasStore ? LabelPages.Url(_config.StoreRepo, _config.StoreBranch, _config.PagesLinks, pageName) : null;

    /// <summary>The page name if a scanned address is one of the label store's pages.</summary>
    public string? PageNameFrom(string url) => HasStore ? LabelPages.PageNameFromUrl(url, _config.StoreRepo) : null;

    /// <summary>The library and page a scanned address links to: the active library first, then the others this
    /// phone knows, so labels printed before switching libraries still open.</summary>
    public (LibraryRepo Repo, string Page)? PageFrom(string url)
    {
        foreach (var lib in Libraries.OrderBy(l => l.FullName.Equals(_config.StoreRepo, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            if (LabelPages.PageNameFromUrl(url, lib.FullName) is { } page) return (lib, page);
        return null;
    }

    /// <summary>The next running number for the day's label pages (1 for a day with none yet).</summary>
    public async Task<int> NextPageCountAsync(DateTime day, CancellationToken ct = default)
    {
        var url = $"https://api.github.com/repos/{Store}/contents/{LabelPages.DayFolder(day)}?ref={Uri.EscapeDataString(_config.StoreBranch)}";
        try
        {
            var list = await SendAsync(HttpMethod.Get, url, null, ct) as JsonArray;
            return LabelPages.NextCount((list ?? new JsonArray()).OfType<JsonObject>().Select(o => o["name"]?.ToString() ?? ""));
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            // No folder for today yet (or an empty repository) — unless the repository itself can't be seen, in
            // which case the count is unknown, not 1. (That call throws with an explanation.)
            if (e.StatusCode == HttpStatusCode.NotFound) await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Store}", null, ct);
            return 1;
        }
    }

    /// <summary>True if the label store is private (scanned links then need a GitHub sign-in to open).</summary>
    /// Also corrects the repository name's capitals to GitHub's own (Pages addresses are case-sensitive).
    public async Task<bool> IsPrivateAsync(CancellationToken ct = default)
    {
        var repo = await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Store}", null, ct);
        if (repo?["full_name"]?.ToString() is { } full && full != _config.StoreRepo && full.Equals(_config.StoreRepo, StringComparison.OrdinalIgnoreCase))
        {
            if (_config.HasOwnStore) _config.StoreRepo = full;
            else _config.LibraryRepo = full; // the store is still the old shared library
        }
        return repo?["private"]?.GetValue<bool>() == true;
    }

    private void UseCanonicalName(JsonNode? repo)
    {
        if (repo?["full_name"]?.ToString() is { } full && full != _config.LibraryRepo
            && full.Equals(_config.LibraryRepo, StringComparison.OrdinalIgnoreCase))
            _config.LibraryRepo = full;
    }

    /// <summary>The details on a label page in the label store, or null if there's no such page.</summary>
    public async Task<QrData?> ReadPageAsync(string pageName, CancellationToken ct = default) =>
        LabelPages.ParseMarkdown((await GetFileAsync(LabelPages.PathFor(pageName), ct, Store, _config.StoreBranch))?.Text);

    /// <summary>The details on a label page in <paramref name="repo"/> (any library this phone knows).</summary>
    public async Task<QrData?> ReadPageAsync(LibraryRepo repo, string pageName, CancellationToken ct = default) =>
        repo.FullName.Equals(_config.StoreRepo, StringComparison.OrdinalIgnoreCase)
            ? await ReadPageAsync(pageName, ct)
            : LabelPages.ParseMarkdown((await GetFileAsync(LabelPages.PathFor(pageName), ct, repo.FullName, repo.DefaultBranch))?.Text);

    /// <summary>
    /// Saves new files in one commit (a batch of label pages is one change in the repository's history).
    /// A brand-new, empty repository has no commit to build on: then each file is saved on its own.
    /// </summary>
    public async Task SaveFilesAsync(IReadOnlyList<(string Path, string Text)> files, string message, CancellationToken ct = default)
    {
        var token = await RequireTokenAsync(_config.StoreRepo);
        var branch = Uri.EscapeDataString(_config.StoreBranch);
        string head;
        try
        {
            head = (await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Store}/git/ref/heads/{branch}", null, ct, token))
                   ?["object"]?["sha"]?.ToString() ?? throw new InvalidOperationException("GitHub didn't say where the branch is.");
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            foreach (var (path, text) in files)
            {
                var body = new JsonObject
                {
                    ["message"] = message,
                    ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)),
                    ["branch"] = _config.StoreBranch,
                };
                await SendAsync(HttpMethod.Put, $"https://api.github.com/repos/{Store}/contents/{path}", body, ct, token);
            }
            return;
        }

        for (var attempt = 0; ; attempt++)
        {
            var baseTree = (await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Store}/git/commits/{head}", null, ct, token))?["tree"]?["sha"]?.ToString();
            var entries = new JsonArray();
            foreach (var (path, text) in files)
                entries.Add(new JsonObject { ["path"] = path, ["mode"] = "100644", ["type"] = "blob", ["content"] = text });
            var tree = (await SendAsync(HttpMethod.Post, $"https://api.github.com/repos/{Store}/git/trees",
                new JsonObject { ["base_tree"] = baseTree, ["tree"] = entries }, ct, token))?["sha"]?.ToString();
            var commit = (await SendAsync(HttpMethod.Post, $"https://api.github.com/repos/{Store}/git/commits",
                new JsonObject { ["message"] = message, ["tree"] = tree, ["parents"] = new JsonArray(head) }, ct, token))?["sha"]?.ToString();
            try
            {
                await SendAsync(HttpMethod.Patch, $"https://api.github.com/repos/{Store}/git/refs/heads/{branch}",
                    new JsonObject { ["sha"] = commit, ["force"] = false }, ct, token);
                return;
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.UnprocessableEntity && attempt < 2)
            {
                // Someone saved to the library at the same moment: build on their change and try again.
                head = (await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Store}/git/ref/heads/{branch}", null, ct, token))
                       ?["object"]?["sha"]?.ToString() ?? head;
            }
        }
    }

    /// <summary>A library's link token (to save there): the library's own by default.</summary>
    private Task<string> RequireTokenAsync(string? repo = null) => LinkTokenAsync(repo ?? _config.LibraryRepo);

    private static async Task<string> LinkTokenAsync(string repo)
    {
        if (repo.Contains('/') && LinkedNames().Contains(repo, StringComparer.OrdinalIgnoreCase)
            && (await CloudConfig.GetSecretAsync(RepoKey(repo)) ?? (IsLegacy(repo) ? await CloudConfig.GetSecretAsync(LegacyTokenKey) : null)) is { } token)
            return token;
        if (repo.Contains('/')) SetLinked(repo, false); // e.g. restored from a backup: settings come back, secure tokens don't
        throw new UnauthorizedAccessException($"Link {(repo.Contains('/') ? repo : "the library")} first: Templates → Shared library → Library settings → Link.");
    }

    // ------------------------------------------------------------------ http

    private sealed record FileData(string Text, string Sha);

    private async Task<FileData?> GetFileAsync(string path, CancellationToken ct, string? repo = null, string? branch = null)
    {
        try
        {
            var o = await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{repo ?? Repo}/contents/{path}?ref={Uri.EscapeDataString(branch ?? _config.LibraryBranch)}", null, ct) as JsonObject;
            if (o?["content"]?.ToString() is not { } b64) return null;
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(b64.Replace("\n", "")));
            return new FileData(text, o["sha"]?.ToString() ?? "");
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { return null; }
    }

    private static async Task<JsonNode?> SendAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct, string? token = null)
    {
        var implicitToken = token is null;
        token ??= await TokenForUrlAsync(url); // the repository's link, else the account: private libraries work, higher rate limit
        try { return await SendOnceAsync(method, url, body, ct, token); }
        catch (HttpRequestException e) when (implicitToken && !string.IsNullOrEmpty(token) && method == HttpMethod.Get
                                             && e.StatusCode == HttpStatusCode.Unauthorized)
        {
            // An expired or revoked token: public libraries can still be read without one. If that fails too (a
            // private library), the token's problem is the one to report.
            try { return await SendOnceAsync(method, url, body, ct, null); }
            catch (HttpRequestException) { throw e; }
        }
    }

    private static async Task<JsonNode?> SendOnceAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct, string? token)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrEmpty(token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var res = await Http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            string? msg;
            try { msg = (JsonNode.Parse(text.Length > 0 ? text : "{}") as JsonObject)?["message"]?.ToString(); }
            catch { msg = null; } // GitHub sometimes answers errors with a web page
            msg ??= $"HTTP {(int)res.StatusCode} {res.ReasonPhrase}";
            var friendly = res.StatusCode switch
            {
                HttpStatusCode.NotFound when !string.IsNullOrEmpty(token) => "GitHub can't find the repository with this token. Link it again, choosing \"Only select repositories\" and that repository.",
                HttpStatusCode.Unauthorized => "The GitHub token isn't valid any more (expired or revoked). Make a new one: Library settings → the library → New token (or Connect to GitHub → New token).",
                HttpStatusCode.Forbidden when msg?.Contains("rate limit", StringComparison.OrdinalIgnoreCase) == true => "GitHub's limit for browsing without signing in was reached. Sign in or try again in an hour.",
                HttpStatusCode.Forbidden => "The GitHub token can't do this. A library's link needs Contents: read and write, made for that library (Only select repositories → it); the account token Repository creation. Library settings → New token makes a replacement.",
                HttpStatusCode.Conflict => "Someone changed this file at the same time. Try again.",
                _ => $"GitHub: {msg}",
            };
            throw new HttpRequestException(friendly, null, res.StatusCode);
        }
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }
}
