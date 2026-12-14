using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using LabelForge.Core.Jobs;

namespace LabelForge.App.Services;

/// <summary>
/// Saved runs in Google Drive, in a folder "LabelForge runs". Uses the drive.file scope: LabelForge can only see
/// files it created itself (on any of your devices), never the rest of your Drive.
/// Deleting moves the file to Drive's trash, where it stays recoverable for 30 days.
/// </summary>
public sealed class GoogleDriveService
{
    private const string RefreshKey = "google.refresh";
    private const string AccessKey = "google.access";
    private const string ExpiresKey = "google.expires";
    private const string EmailKey = "google.email";
    private const string FolderKey = "google.folder";
    private const string FolderName = "LabelForge runs";
    private const string Scopes = "https://www.googleapis.com/auth/drive.file email";
    private readonly CloudConfig _config;

    public GoogleDriveService(CloudConfig config) => _config = config;

    public sealed record RemoteRun(string FileId, string RunId, string Name, string TemplateName, string Summary, DateTime SavedAtUtc);

    public string? SignedInAs => Preferences.Get(EmailKey, (string?)null);
    public bool IsSignedIn => SignedInAs is not null;

    // ------------------------------------------------------------------ sign-in

    public async Task<DeviceFlow.Code> StartSignInAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_config.GoogleClientId) || string.IsNullOrWhiteSpace(_config.GoogleClientSecret))
            throw new InvalidOperationException("No Google client ID yet. See README → Google Drive, or enter one under Accounts → Advanced.");
        return await DeviceFlow.StartAsync("https://oauth2.googleapis.com/device/code",
            new Dictionary<string, string> { ["client_id"] = _config.GoogleClientId, ["scope"] = Scopes }, ct);
    }

    public async Task FinishSignInAsync(DeviceFlow.Code code, CancellationToken ct)
    {
        var o = await DeviceFlow.PollAsync("https://oauth2.googleapis.com/token", code, new Dictionary<string, string>
        {
            ["client_id"] = _config.GoogleClientId,
            ["client_secret"] = _config.GoogleClientSecret,
            ["device_code"] = code.DeviceCode,
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
        }, ct);
        await StoreTokensAsync(o);
        string email = "Google account";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://openidconnect.googleapis.com/v1/userinfo");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o["access_token"]!.ToString());
            using var res = await DeviceFlow.Http.SendAsync(req, ct);
            if (res.IsSuccessStatusCode && JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))?["email"]?.ToString() is { Length: > 0 } e) email = e;
        }
        catch { /* the name is only for display */ }
        Preferences.Set(EmailKey, email);
        Preferences.Remove(FolderKey);
    }

    public async Task SignOutAsync()
    {
        var refresh = await CloudConfig.GetSecretAsync(RefreshKey);
        if (refresh is not null)
        {
            try { await DeviceFlow.PostFormAsync("https://oauth2.googleapis.com/revoke", new Dictionary<string, string> { ["token"] = refresh }, default); }
            catch { /* offline: forgetting locally is enough */ }
        }
        await CloudConfig.SetSecretAsync(RefreshKey, null);
        await CloudConfig.SetSecretAsync(AccessKey, null);
        Preferences.Remove(ExpiresKey);
        Preferences.Remove(EmailKey);
        Preferences.Remove(FolderKey);
    }

    private static async Task StoreTokensAsync(JsonObject o)
    {
        await CloudConfig.SetSecretAsync(AccessKey, o["access_token"]!.ToString());
        if (o["refresh_token"]?.ToString() is { Length: > 0 } r) await CloudConfig.SetSecretAsync(RefreshKey, r);
        var seconds = o["expires_in"]?.GetValue<int>() ?? 3600;
        Preferences.Set(ExpiresKey, DateTime.UtcNow.AddSeconds(seconds - 60).ToString("o"));
    }

    private async Task<string> AccessTokenAsync(CancellationToken ct)
    {
        var token = await CloudConfig.GetSecretAsync(AccessKey);
        var expires = DateTime.TryParse(Preferences.Get(ExpiresKey, ""), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var e) ? e : DateTime.MinValue;
        if (token is not null && DateTime.UtcNow < expires) return token;

        var refresh = await CloudConfig.GetSecretAsync(RefreshKey)
                      ?? throw new UnauthorizedAccessException("Sign in to Google Drive first (Printer tab → Accounts & sharing).");
        var o = await DeviceFlow.PostFormAsync("https://oauth2.googleapis.com/token", new Dictionary<string, string>
        {
            ["client_id"] = _config.GoogleClientId,
            ["client_secret"] = _config.GoogleClientSecret,
            ["refresh_token"] = refresh,
            ["grant_type"] = "refresh_token",
        }, ct);
        if (o["error"]?.ToString() == "invalid_grant")
        {
            await SignOutAsync();
            throw new UnauthorizedAccessException("Google sign-in expired. Sign in again (Printer tab → Accounts & sharing).");
        }
        if (o["access_token"] is null) throw new HttpRequestException("Couldn't reach Google: " + (o["error_description"] ?? o["error"]));
        await StoreTokensAsync(o);
        return o["access_token"]!.ToString();
    }

    // ------------------------------------------------------------------ runs

    public async Task<List<RemoteRun>> ListAsync(CancellationToken ct = default)
    {
        var folder = await FolderIdAsync(ct);
        var q = Uri.EscapeDataString($"'{folder}' in parents and trashed = false");
        var list = new List<RemoteRun>();
        string? page = null;
        do
        {
            var url = $"https://www.googleapis.com/drive/v3/files?q={q}&pageSize=200&orderBy=modifiedTime desc" +
                      "&fields=nextPageToken,files(id,name,modifiedTime,appProperties)" + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
            var o = await SendAsync(HttpMethod.Get, url, null, ct) as JsonObject;
            foreach (var f in (o?["files"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                var p = f["appProperties"] as JsonObject;
                var name = p?["name"]?.ToString() ?? f["name"]!.ToString().Replace(".labelforge-run.json", "");
                var saved = DateTime.TryParse(p?["savedAt"]?.ToString() ?? f["modifiedTime"]?.ToString(), CultureInfo.InvariantCulture,
                                              DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : DateTime.MinValue;
                list.Add(new RemoteRun(f["id"]!.ToString(), p?["runId"]?.ToString() ?? "", name,
                                       p?["template"]?.ToString() ?? "", p?["summary"]?.ToString() ?? "", saved));
            }
            page = o?["nextPageToken"]?.ToString();
        } while (page is not null);
        return list;
    }

    public async Task<SavedRun> DownloadAsync(string fileId, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.googleapis.com/drive/v3/files/{fileId}?alt=media");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
        using var res = await DeviceFlow.Http.SendAsync(req, ct);
        await ThrowIfFailedAsync(res, ct);
        return SavedRun.FromJson(await res.Content.ReadAsStringAsync(ct));
    }

    /// <summary>Uploads a run; replaces the Drive file with the same run id if there is one. Returns the file id.</summary>
    public async Task<string> UploadAsync(SavedRun run, string? existingFileId = null, CancellationToken ct = default)
    {
        var folder = await FolderIdAsync(ct);
        if (existingFileId is null)
            existingFileId = (await ListAsync(ct)).FirstOrDefault(r => r.RunId == run.Id)?.FileId;

        static string Cut(string s, int n) => s.Length <= n ? s : s[..n]; // appProperties: 124 bytes per key + value
        var meta = new JsonObject
        {
            ["name"] = run.FileName,
            ["mimeType"] = "application/json",
            ["appProperties"] = new JsonObject
            {
                ["runId"] = run.Id,
                ["name"] = Cut(run.Name, 110),
                ["template"] = Cut(run.TemplateName, 100),
                ["summary"] = Cut(run.Summary, 110),
                ["savedAt"] = run.SavedAtUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            },
        };
        if (existingFileId is null) meta["parents"] = new JsonArray(folder);

        var boundary = "lf" + Guid.NewGuid().ToString("N");
        var body = new StringBuilder()
            .Append("--").Append(boundary).Append("\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n").Append(meta.ToJsonString()).Append("\r\n")
            .Append("--").Append(boundary).Append("\r\nContent-Type: application/json\r\n\r\n").Append(run.ToJson()).Append("\r\n")
            .Append("--").Append(boundary).Append("--").ToString();
        var url = existingFileId is null
            ? "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&fields=id"
            : $"https://www.googleapis.com/upload/drive/v3/files/{existingFileId}?uploadType=multipart&fields=id";
        using var req = new HttpRequestMessage(existingFileId is null ? HttpMethod.Post : HttpMethod.Patch, url)
        {
            Content = new StringContent(body, Encoding.UTF8),
        };
        req.Content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/related; boundary={boundary}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
        using var res = await DeviceFlow.Http.SendAsync(req, ct);
        await ThrowIfFailedAsync(res, ct);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))?["id"]?.ToString() ?? existingFileId ?? "";
    }

    /// <summary>Moves the file to Drive's trash (recoverable for 30 days).</summary>
    public async Task TrashAsync(string fileId, CancellationToken ct = default) =>
        await SendAsync(HttpMethod.Patch, $"https://www.googleapis.com/drive/v3/files/{fileId}", new JsonObject { ["trashed"] = true }, ct);

    private async Task<string> FolderIdAsync(CancellationToken ct)
    {
        if (Preferences.Get(FolderKey, (string?)null) is { Length: > 0 } cached) return cached;
        var q = Uri.EscapeDataString($"name = '{FolderName}' and mimeType = 'application/vnd.google-apps.folder' and trashed = false");
        var found = await SendAsync(HttpMethod.Get, $"https://www.googleapis.com/drive/v3/files?q={q}&fields=files(id)", null, ct) as JsonObject;
        var id = (found?["files"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()?["id"]?.ToString();
        if (id is null)
        {
            var created = await SendAsync(HttpMethod.Post, "https://www.googleapis.com/drive/v3/files?fields=id",
                new JsonObject { ["name"] = FolderName, ["mimeType"] = "application/vnd.google-apps.folder" }, ct);
            id = created?["id"]?.ToString() ?? throw new HttpRequestException("Couldn't create the Drive folder.");
        }
        Preferences.Set(FolderKey, id);
        return id;
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var res = await DeviceFlow.Http.SendAsync(req, ct);
        await ThrowIfFailedAsync(res, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    private static async Task ThrowIfFailedAsync(HttpResponseMessage res, CancellationToken ct)
    {
        if (res.IsSuccessStatusCode) return;
        var text = await res.Content.ReadAsStringAsync(ct);
        string? msg = null;
        try { msg = JsonNode.Parse(text)?["error"]?["message"]?.ToString(); } catch { }
        if (res.StatusCode == HttpStatusCode.NotFound) Preferences.Remove(FolderKey); // folder deleted in Drive: find or make it again next time
        throw new HttpRequestException(res.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Google sign-in expired. Sign in again.",
            HttpStatusCode.NotFound => "That file is no longer in Google Drive.",
            _ => "Google Drive: " + (msg ?? res.ReasonPhrase),
        }, null, res.StatusCode);
    }
}
