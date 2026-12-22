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
    private const string TokenKey = "github.token";
    private const string UserKey = "github.user";
    private readonly CloudConfig _config;
    private static readonly HttpClient Http = CreateClient();

    public GitHubLibraryService(CloudConfig config) => _config = config;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LabelForge", "1.0"));
        return c;
    }

    public sealed record Item(string Kind, string Name, string Path, string Sha);

    public string? SignedInAs => Preferences.Get(UserKey, (string?)null);
    public CloudConfig Config => _config;
    public bool HasLibrary => _config.LibraryRepo.Contains('/');

    // ------------------------------------------------------------------ connecting (no OAuth app, nothing built in)

    /// <summary>
    /// GitHub's "new fine-grained token" page, filled in for LabelForge: contents read/write, one year, the
    /// library's owner. <paramref name="create"/>: also Repository creation read/write, which lets the token make new
    /// repositories and nothing more (not change settings or delete; Administration would); the user then chooses
    /// "All repositories", so the new ones are covered. Without it the user picks only the library repositories.
    /// GitHub shows exactly what's granted before approving.
    /// </summary>
    public string NewTokenUrl(bool create)
    {
        var owner = _config.LibraryRepo.Split('/')[0];
        var q = new List<string>
        {
            "name=" + Uri.EscapeDataString($"LabelForge {DateTime.Now:yyyy-MM-dd HHmm}"),
            "description=" + Uri.EscapeDataString(create
                ? "LabelForge app: list, create and publish to LabelForge libraries. Choose All repositories below."
                : "LabelForge app: publish templates, conditions and label pages to the library. Pick only the library repositories below."),
            "expires_in=365",
            "contents=write",
        };
        if (create) q.Add("repository_creation=write");
        if (owner.Length > 0 && _config.LibraryRepo.Contains('/')) q.Add("target_name=" + Uri.EscapeDataString(owner));
        return "https://github.com/settings/personal-access-tokens/new?" + string.Join("&", q);
    }

    /// <summary>Checks a pasted token (against the library repository, if one is chosen) and keeps it in the
    /// phone's secure storage; then refreshes the list of libraries the token can see.</summary>
    public async Task ConnectAsync(string token, CancellationToken ct = default)
    {
        token = token.Trim();
        if (token.Length < 20 || token.Any(char.IsWhiteSpace))
            throw new ArgumentException("That doesn't look like a GitHub token. Copy the whole token (it starts with github_pat_) and paste again.");
        JsonNode? repo;
        if (HasLibrary)
        {
            repo = await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Repo}", null, ct, token)
                   ?? throw new InvalidOperationException("GitHub didn't answer.");
            UseCanonicalName(repo);
        }
        else
            repo = (await SendAsync(HttpMethod.Get, "https://api.github.com/user/repos?per_page=1", null, ct, token) as JsonArray)?.FirstOrDefault();
        string login = repo?["owner"]?["login"]?.ToString() ?? "GitHub";
        try { login = (await SendAsync(HttpMethod.Get, "https://api.github.com/user", null, ct, token))?["login"]?.ToString() ?? login; }
        catch { /* some tokens can't read the profile; the name is only for display */ }
        await CloudConfig.SetSecretAsync(TokenKey, token);
        Preferences.Set(UserKey, login);
        try { await RefreshLibrariesAsync(ct); } catch { /* the list can be refreshed later */ }
    }

    public async Task SignOutAsync()
    {
        await CloudConfig.SetSecretAsync(TokenKey, null);
        Preferences.Remove(UserKey);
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
            return list;
        }
    }

    /// <summary>
    /// Asks GitHub which LabelForge libraries there are and keeps the list. Connected: every repository the token
    /// can see (yours, your organisations', shared with you). Not connected: the public repositories of the active
    /// library's owner. Libraries kept before that this look can't see stay in the list.
    /// </summary>
    public async Task<IReadOnlyList<LibraryRepo>> RefreshLibrariesAsync(CancellationToken ct = default)
    {
        var token = await CloudConfig.GetSecretAsync(TokenKey);
        string? owner = null;
        string url;
        if (!string.IsNullOrEmpty(token)) { owner = SignedInAs; url = "https://api.github.com/user/repos?per_page=100&sort=updated&affiliation=owner,collaborator,organization_member"; }
        else if (HasLibrary) { owner = _config.LibraryRepo.Split('/')[0]; url = $"https://api.github.com/users/{Uri.EscapeDataString(owner)}/repos?per_page=100&sort=updated"; }
        else throw new InvalidOperationException("Connect GitHub (below) to list your libraries, or enter a library repository.");

        var found = new List<LibraryRepo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var page = 1; page <= 10; page++)   // up to 1000 repositories
        {
            var list = await SendAsync(HttpMethod.Get, $"{url}&page={page}", null, ct) as JsonArray ?? [];
            foreach (var o in list)
            {
                if (LibraryRepos.FromGitHub(o) is not { } r) continue;
                seen.Add(r.FullName);
                if (LibraryRepos.IsLibrary(o) || r.FullName.Equals(_config.LibraryRepo, StringComparison.OrdinalIgnoreCase)) found.Add(r);
            }
            if (list.Count < 100) break;
        }
        // keep what this look couldn't have seen (another account's, entered by hand); drop what it saw that isn't a
        // library, and the listed account's libraries that are gone (the active one stays: it may be offline or hidden)
        var kept = LibraryRepos.Merge(found, _config.Libraries, r =>
            !seen.Contains(r.FullName)
            && (owner is null || !r.Owner.Equals(owner, StringComparison.OrdinalIgnoreCase)
                || r.FullName.Equals(_config.LibraryRepo, StringComparison.OrdinalIgnoreCase)));
        _config.Libraries = kept;
        _config.LibrariesCheckedAt = DateTimeOffset.Now;
        if (!HasLibrary && kept.Count == 1) Use(kept[0]); // the only library: no need to choose
        if (HasLibrary && kept.FirstOrDefault(l => l.FullName.Equals(_config.LibraryRepo, StringComparison.OrdinalIgnoreCase)) is { } active)
            _config.LibraryRepo = active.FullName; // GitHub's own capitals
        return Libraries;
    }

    /// <summary>Makes <paramref name="repo"/> the active library (templates, conditions and new label pages go there)
    /// and keeps it in the list. Labels printed with another library still open from the scanner.</summary>
    public void Use(LibraryRepo repo)
    {
        _config.Libraries = LibraryRepos.With(_config.Libraries, repo);
        _config.LibraryRepo = repo.FullName;
        _config.LibraryBranch = repo.DefaultBranch;
    }

    /// <summary>Looks up a repository typed by hand (owner/name or its address) and makes it the active library.
    /// When it can't be read (offline, or private without a sign-in) it is used as typed, on branch main.</summary>
    public async Task<LibraryRepo> UseAsync(string typed, CancellationToken ct = default)
    {
        var name = LibraryRepos.Normalize(typed);
        if (!Regex.IsMatch(name, @"^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$"))
            throw new ArgumentException("Enter the repository as owner/name, for example your-lab/labelforge-library.");
        LibraryRepo repo;
        try { repo = LibraryRepos.FromGitHub(await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{name}", null, ct)) ?? new(name, false, "", "main"); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException(SignedInAs is null
                ? $"GitHub has no public repository {name}. For a private one, connect GitHub first."
                : $"GitHub has no repository {name} that this token can see.");
        }
        catch (HttpRequestException) { repo = new(name, false, "", "main"); }
        Use(repo);
        return repo;
    }

    /// <summary>
    /// Makes a new repository on the connected account for a library, with a README, LabelForge's topic and
    /// description, and makes it the active library. Needs a token with Administration (or Repository creation)
    /// write on all repositories.
    /// </summary>
    public async Task<LibraryRepo> CreateLibraryAsync(string name, bool isPrivate, CancellationToken ct = default)
    {
        var token = await RequireTokenAsync();
        name = name.Trim();
        if (LibraryRepos.NameProblem(name) is { } problem) throw new ArgumentException(problem);
        JsonNode? made;
        try
        {
            made = await SendAsync(HttpMethod.Post, "https://api.github.com/user/repos", new JsonObject
            {
                ["name"] = name,
                ["description"] = LibraryRepos.NewDescription,
                ["private"] = isPrivate,
                ["auto_init"] = false,
                ["has_issues"] = false,
                ["has_projects"] = false,
                ["has_wiki"] = false,
            }, ct, token);
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("This GitHub token can't make repositories. On GitHub, give it Repository creation: read and write and \"All repositories\" (Manage tokens, then edit it), or make a new token with \"Let LabelForge list and make libraries\" ticked, and connect again.");
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            throw new InvalidOperationException($"GitHub didn't make \"{name}\": {e.Message.Replace("GitHub: ", "")} (a repository with that name may exist already: choose it from the list, or pick another name).");
        }
        var repo = LibraryRepos.FromGitHub(made) ?? throw new InvalidOperationException("GitHub didn't say what it made.");
        // the first commit makes the default branch; then the topic, which marks it as a LabelForge library
        var readme = $"# {name}\n\nA LabelForge library: label templates (`templates/`), conditions (`conditions/`) and the label pages that QR codes link to (`l/`, a folder for each day).\n\nMade by the LabelForge app.\n";        await SendAsync(HttpMethod.Put, $"https://api.github.com/repos/{repo.FullName}/contents/README.md", new JsonObject
        {
            ["message"] = "LabelForge library",
            ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(readme)),
        }, ct, token);
        try
        {
            await SendAsync(HttpMethod.Put, $"https://api.github.com/repos/{repo.FullName}/topics",
                new JsonObject { ["names"] = new JsonArray(LibraryRepos.Topic) }, ct, token);
        }
        catch { /* needs Administration, which LabelForge doesn't ask for: the description marks it as a library */ }
        try { repo = LibraryRepos.FromGitHub(await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{repo.FullName}", null, ct, token)) ?? repo; }
        catch { }
        Use(repo);
        return repo;
    }

    // ------------------------------------------------------------------ library

    private string Repo => _config.LibraryRepo is { Length: > 0 } r && r.Contains('/')
        ? r : throw new InvalidOperationException("Choose a library in Library settings (top of this screen).");

    /// <summary>Lists templates/ or conditions/ in the library. Missing folder = empty list.</summary>
    public async Task<List<Item>> ListAsync(string kind, CancellationToken ct = default)
    {
        var url = $"https://api.github.com/repos/{Repo}/contents/{kind}?ref={Uri.EscapeDataString(_config.LibraryBranch)}";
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
        (await GetFileAsync(item.Path, ct))?.Text ?? throw new FileNotFoundException(item.Path);

    /// <summary>Creates or updates templates/{id}.json or conditions/{id}.json. Returns the commit's web URL.</summary>
    public async Task<string?> PublishAsync(string kind, string id, string json, string message, CancellationToken ct = default)
    {
        var token = await RequireTokenAsync();
        var path = $"{kind}/{id}.json";
        var existing = await GetFileAsync(path, ct);
        if (existing?.Text == json) return null; // nothing changed
        var body = new JsonObject
        {
            ["message"] = message,
            ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)),
            ["branch"] = _config.LibraryBranch,
        };
        if (existing is not null) body["sha"] = existing.Sha;
        var res = await SendAsync(HttpMethod.Put, $"https://api.github.com/repos/{Repo}/contents/{path}", body, ct, token);
        return res?["commit"]?["html_url"]?.ToString();
    }

    public string WebUrl => $"https://github.com/{_config.LibraryRepo}";

    // ------------------------------------------------------------------ label pages (QR codes that link to the details)

    /// <summary>The web address of a label page (see <see cref="LabelPages.PageName"/>), or null without a library repository.</summary>
    public string? LinkFor(string pageName) =>
        HasLibrary ? LabelPages.Url(_config.LibraryRepo, _config.LibraryBranch, _config.PagesLinks, pageName) : null;

    /// <summary>The page name if a scanned address is one of this library's label pages.</summary>
    public string? PageNameFrom(string url) => HasLibrary ? LabelPages.PageNameFromUrl(url, _config.LibraryRepo) : null;

    /// <summary>The library and page a scanned address links to: the active library first, then the others this
    /// phone knows, so labels printed before switching libraries still open.</summary>
    public (LibraryRepo Repo, string Page)? PageFrom(string url)
    {
        foreach (var lib in Libraries.OrderBy(l => l.FullName.Equals(_config.LibraryRepo, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            if (LabelPages.PageNameFromUrl(url, lib.FullName) is { } page) return (lib, page);
        return null;
    }

    /// <summary>The next running number for the day's label pages (1 for a day with none yet).</summary>
    public async Task<int> NextPageCountAsync(DateTime day, CancellationToken ct = default)
    {
        var url = $"https://api.github.com/repos/{Repo}/contents/{LabelPages.DayFolder(day)}?ref={Uri.EscapeDataString(_config.LibraryBranch)}";
        try
        {
            var list = await SendAsync(HttpMethod.Get, url, null, ct) as JsonArray;
            return LabelPages.NextCount((list ?? new JsonArray()).OfType<JsonObject>().Select(o => o["name"]?.ToString() ?? ""));
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            // No folder for today yet (or an empty repository) — unless the repository itself can't be seen, in
            // which case the count is unknown, not 1. (That call throws with an explanation.)
            if (e.StatusCode == HttpStatusCode.NotFound) await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Repo}", null, ct);
            return 1;
        }
    }

    /// <summary>True if the library repository is private (scanned links then need a GitHub sign-in to open).</summary>
    /// Also corrects the repository name's capitals to GitHub's own (Pages addresses are case-sensitive).
    public async Task<bool> IsPrivateAsync(CancellationToken ct = default)
    {
        var repo = await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Repo}", null, ct);
        UseCanonicalName(repo);
        return repo?["private"]?.GetValue<bool>() == true;
    }

    private void UseCanonicalName(JsonNode? repo)
    {
        if (repo?["full_name"]?.ToString() is { } full && full != _config.LibraryRepo
            && full.Equals(_config.LibraryRepo, StringComparison.OrdinalIgnoreCase))
            _config.LibraryRepo = full;
    }

    /// <summary>The details on a label page, or null if there's no such page.</summary>
    public async Task<QrData?> ReadPageAsync(string pageName, CancellationToken ct = default) =>
        LabelPages.ParseMarkdown((await GetFileAsync(LabelPages.PathFor(pageName), ct))?.Text);

    /// <summary>The details on a label page in <paramref name="repo"/> (any library this phone knows).</summary>
    public async Task<QrData?> ReadPageAsync(LibraryRepo repo, string pageName, CancellationToken ct = default) =>
        repo.FullName.Equals(_config.LibraryRepo, StringComparison.OrdinalIgnoreCase)
            ? await ReadPageAsync(pageName, ct)
            : LabelPages.ParseMarkdown((await GetFileAsync(LabelPages.PathFor(pageName), ct, repo.FullName, repo.DefaultBranch))?.Text);

    /// <summary>
    /// Saves new files in one commit (a batch of label pages is one change in the repository's history).
    /// A brand-new, empty repository has no commit to build on: then each file is saved on its own.
    /// </summary>
    public async Task SaveFilesAsync(IReadOnlyList<(string Path, string Text)> files, string message, CancellationToken ct = default)
    {
        var token = await RequireTokenAsync();
        var branch = Uri.EscapeDataString(_config.LibraryBranch);
        string head;
        try
        {
            head = (await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/git/ref/heads/{branch}", null, ct, token))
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
                    ["branch"] = _config.LibraryBranch,
                };
                await SendAsync(HttpMethod.Put, $"https://api.github.com/repos/{Repo}/contents/{path}", body, ct, token);
            }
            return;
        }

        for (var attempt = 0; ; attempt++)
        {
            var baseTree = (await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/git/commits/{head}", null, ct, token))?["tree"]?["sha"]?.ToString();
            var entries = new JsonArray();
            foreach (var (path, text) in files)
                entries.Add(new JsonObject { ["path"] = path, ["mode"] = "100644", ["type"] = "blob", ["content"] = text });
            var tree = (await SendAsync(HttpMethod.Post, $"https://api.github.com/repos/{Repo}/git/trees",
                new JsonObject { ["base_tree"] = baseTree, ["tree"] = entries }, ct, token))?["sha"]?.ToString();
            var commit = (await SendAsync(HttpMethod.Post, $"https://api.github.com/repos/{Repo}/git/commits",
                new JsonObject { ["message"] = message, ["tree"] = tree, ["parents"] = new JsonArray(head) }, ct, token))?["sha"]?.ToString();
            try
            {
                await SendAsync(HttpMethod.Patch, $"https://api.github.com/repos/{Repo}/git/refs/heads/{branch}",
                    new JsonObject { ["sha"] = commit, ["force"] = false }, ct, token);
                return;
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.UnprocessableEntity && attempt < 2)
            {
                // Someone saved to the library at the same moment: build on their change and try again.
                head = (await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/git/ref/heads/{branch}", null, ct, token))
                       ?["object"]?["sha"]?.ToString() ?? head;
            }
        }
    }

    private async Task<string> RequireTokenAsync()
    {
        var token = await CloudConfig.GetSecretAsync(TokenKey);
        if (token is not null) return token;
        Preferences.Remove(UserKey); // e.g. restored from a backup: settings come back, the secure token doesn't
        throw new UnauthorizedAccessException("Connect GitHub first: Templates → Shared library → Library settings.");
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
        token ??= await CloudConfig.GetSecretAsync(TokenKey); // signed in: private libraries work and the rate limit is higher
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
                HttpStatusCode.NotFound when !string.IsNullOrEmpty(token) => "GitHub can't find the library repository with this token. When making the token, choose \"Only select repositories\" and pick the library.",
                HttpStatusCode.Unauthorized => "The GitHub token isn't valid any more (expired or revoked). Connect GitHub again.",
                HttpStatusCode.Forbidden when msg?.Contains("rate limit", StringComparison.OrdinalIgnoreCase) == true => "GitHub's limit for browsing without signing in was reached. Sign in or try again in an hour.",
                HttpStatusCode.Forbidden => "The GitHub token can't write to the library repository. Make a new token with Contents: read and write.",
                HttpStatusCode.Conflict => "Someone changed this file at the same time. Try again.",
                _ => $"GitHub: {msg}",
            };
            throw new HttpRequestException(friendly, null, res.StatusCode);
        }
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }
}
