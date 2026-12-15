using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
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
    /// GitHub's "new fine-grained token" page, filled in for LabelForge: contents read/write, owner of the library,
    /// one year. The user picks the library repository there and approves; GitHub shows exactly what's granted.
    /// </summary>
    public string NewTokenUrl
    {
        get
        {
            var owner = _config.LibraryRepo.Split('/')[0];
            var q = new List<string>
            {
                "name=" + Uri.EscapeDataString($"LabelForge {DateTime.Now:yyyy-MM-dd HHmm}"),
                "description=" + Uri.EscapeDataString("LabelForge app: publish templates and conditions to the shared library. Pick only the library repository below."),
                "expires_in=365",
                "contents=write",
            };
            if (owner.Length > 0 && _config.LibraryRepo.Contains('/')) q.Add("target_name=" + Uri.EscapeDataString(owner));
            return "https://github.com/settings/personal-access-tokens/new?" + string.Join("&", q);
        }
    }

    /// <summary>Checks a pasted token against the library repository and keeps it (in the phone's secure storage).</summary>
    public async Task ConnectAsync(string token, CancellationToken ct = default)
    {
        token = token.Trim();
        if (token.Length < 20 || token.Any(char.IsWhiteSpace))
            throw new ArgumentException("That doesn't look like a GitHub token. Copy the whole token (it starts with github_pat_) and paste again.");
        var repo = await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Repo}", null, ct, token)
                   ?? throw new InvalidOperationException("GitHub didn't answer.");
        UseCanonicalName(repo);
        string login = repo["owner"]?["login"]?.ToString() ?? "GitHub";
        try { login = (await SendAsync(HttpMethod.Get, "https://api.github.com/user", null, ct, token))?["login"]?.ToString() ?? login; }
        catch { /* some tokens can't read the profile; the name is only for display */ }
        await CloudConfig.SetSecretAsync(TokenKey, token);
        Preferences.Set(UserKey, login);
    }

    public async Task SignOutAsync()
    {
        await CloudConfig.SetSecretAsync(TokenKey, null);
        Preferences.Remove(UserKey);
    }

    // ------------------------------------------------------------------ library

    private string Repo => _config.LibraryRepo is { Length: > 0 } r && r.Contains('/')
        ? r : throw new InvalidOperationException("Enter the library repository in Library settings (top of this screen).");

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

    private async Task<FileData?> GetFileAsync(string path, CancellationToken ct)
    {
        try
        {
            var o = await SendAsync(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/contents/{path}?ref={Uri.EscapeDataString(_config.LibraryBranch)}", null, ct) as JsonObject;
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
