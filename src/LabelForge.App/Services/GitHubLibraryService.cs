using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace LabelForge.App.Services;

/// <summary>
/// The shared library: a GitHub repository with templates/*.json and conditions/*.json.
/// Anyone can browse and import from a public library without signing in. Publishing needs a GitHub sign-in with
/// write access to that repository (scope "public_repo"; "repo" if the library is private).
/// </summary>
public sealed class GitHubLibraryService
{
    private const string TokenKey = "github.token";
    private const string UserKey = "github.user";
    private readonly CloudConfig _config;

    public GitHubLibraryService(CloudConfig config) => _config = config;

    public sealed record Item(string Kind, string Name, string Path, string Sha);

    public string? SignedInAs => Preferences.Get(UserKey, (string?)null);

    // ------------------------------------------------------------------ sign-in

    public async Task<DeviceFlow.Code> StartSignInAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_config.GitHubClientId))
            throw new InvalidOperationException("No GitHub client ID yet. See README → Shared library, or enter one under Accounts → Advanced.");
        return await DeviceFlow.StartAsync("https://github.com/login/device/code",
            new Dictionary<string, string> { ["client_id"] = _config.GitHubClientId, ["scope"] = "public_repo" }, ct);
    }

    public async Task FinishSignInAsync(DeviceFlow.Code code, CancellationToken ct)
    {
        var o = await DeviceFlow.PollAsync("https://github.com/login/oauth/access_token", code, new Dictionary<string, string>
        {
            ["client_id"] = _config.GitHubClientId,
            ["device_code"] = code.DeviceCode,
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
        }, ct);
        var token = o["access_token"]!.ToString();
        await CloudConfig.SetSecretAsync(TokenKey, token);
        try
        {
            var me = await SendAsync(HttpMethod.Get, "https://api.github.com/user", null, ct, token);
            Preferences.Set(UserKey, me?["login"]?.ToString() ?? "GitHub");
        }
        catch { Preferences.Set(UserKey, "GitHub"); }
    }

    public async Task SignOutAsync()
    {
        await CloudConfig.SetSecretAsync(TokenKey, null);
        Preferences.Remove(UserKey);
    }

    // ------------------------------------------------------------------ library

    private string Repo => _config.LibraryRepo is { Length: > 0 } r && r.Contains('/')
        ? r : throw new InvalidOperationException("Set the shared library repository first (Printer tab → Accounts & sharing).");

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
        var token = await CloudConfig.GetSecretAsync(TokenKey)
                    ?? throw new UnauthorizedAccessException("Sign in to GitHub first (Printer tab → Accounts & sharing).");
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
        using var res = await DeviceFlow.Http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            var msg = (JsonNode.Parse(text.Length > 0 ? text : "{}") as JsonObject)?["message"]?.ToString() ?? res.ReasonPhrase;
            var friendly = res.StatusCode switch
            {
                HttpStatusCode.NotFound when method != HttpMethod.Get => "The library repository wasn't found, or your GitHub account can't write to it.",
                HttpStatusCode.Unauthorized => "GitHub sign-in expired. Sign in again.",
                HttpStatusCode.Forbidden when msg?.Contains("rate limit", StringComparison.OrdinalIgnoreCase) == true => "GitHub's limit for browsing without signing in was reached. Sign in or try again in an hour.",
                HttpStatusCode.Forbidden => "Your GitHub account can't write to the library repository.",
                HttpStatusCode.Conflict => "Someone changed this file at the same time. Try again.",
                _ => $"GitHub: {msg}",
            };
            throw new HttpRequestException(friendly, null, res.StatusCode);
        }
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }
}
