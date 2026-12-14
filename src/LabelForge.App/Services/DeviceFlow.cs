using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace LabelForge.App.Services;

/// <summary>
/// OAuth "device flow" (RFC 8628), used for both GitHub and Google: the app shows a short code, you open the
/// sign-in page in any browser (on this phone or another device), enter the code and approve. No redirect back
/// into the app is needed, so it works the same on phones without Google services.
/// </summary>
public static class DeviceFlow
{
    public static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LabelForge", "1.0"));
        return c;
    }

    public sealed record Code(string DeviceCode, string UserCode, string VerificationUrl, TimeSpan Interval, DateTime ExpiresUtc);

    /// <summary>The token endpoint's answer: either tokens or an OAuth error code.</summary>
    public sealed record Answer(JsonObject Json)
    {
        public string? Error => Json["error"]?.ToString();
        public string? AccessToken => Json["access_token"]?.ToString();
    }

    public static async Task<Code> StartAsync(string url, IDictionary<string, string> form, CancellationToken ct)
    {
        var o = await PostFormAsync(url, form, ct);
        if (o["error"] is { } e) throw new InvalidOperationException(Describe(e.ToString(), o["error_description"]?.ToString()));
        var interval = o["interval"]?.GetValue<int>() ?? 5;
        var expires = o["expires_in"]?.GetValue<int>() ?? 900;
        return new Code(
            o["device_code"]!.ToString(),
            o["user_code"]!.ToString(),
            (o["verification_uri"] ?? o["verification_url"])!.ToString(),
            TimeSpan.FromSeconds(Math.Max(interval, 1)),
            DateTime.UtcNow.AddSeconds(expires));
    }

    /// <summary>Polls until the user approves, refuses, the code expires or <paramref name="ct"/> is cancelled.</summary>
    public static async Task<JsonObject> PollAsync(string url, Code code, IDictionary<string, string> form, CancellationToken ct)
    {
        var wait = code.Interval;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > code.ExpiresUtc) throw new TimeoutException("The code expired. Start again.");
            await Task.Delay(wait, ct);
            var o = await PostFormAsync(url, form, ct);
            switch (o["error"]?.ToString())
            {
                case null when o["access_token"] is not null: return o;
                case "authorization_pending": continue;
                case "slow_down": wait += TimeSpan.FromSeconds(5); continue;
                case "expired_token": throw new TimeoutException("The code expired. Start again.");
                case "access_denied": throw new OperationCanceledException("Sign-in was refused.");
                case { } err: throw new InvalidOperationException(Describe(err, o["error_description"]?.ToString()));
                default: throw new InvalidOperationException("Unexpected answer from the sign-in server.");
            }
        }
    }

    public static async Task<JsonObject> PostFormAsync(string url, IDictionary<string, string> form, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var res = await Http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        try { return JsonNode.Parse(text) as JsonObject ?? new JsonObject { ["error"] = "bad_response" }; }
        catch { return new JsonObject { ["error"] = "bad_response", ["error_description"] = $"HTTP {(int)res.StatusCode}" }; }
    }

    private static string Describe(string error, string? description) => error switch
    {
        "invalid_client" => "The app's client ID isn't accepted. Check it under Accounts → Advanced.",
        "unauthorized_client" or "device_flow_disabled" => "Device sign-in isn't enabled for this client ID (GitHub: OAuth app settings → Enable Device Flow).",
        "invalid_scope" => "The sign-in server refused the requested access.",
        _ => string.IsNullOrWhiteSpace(description) ? $"Sign-in failed ({error})." : $"Sign-in failed: {description}",
    };
}
