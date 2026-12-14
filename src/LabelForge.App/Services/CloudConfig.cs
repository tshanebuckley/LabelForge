using System.Reflection;

namespace LabelForge.App.Services;

/// <summary>
/// OAuth client IDs for GitHub and Google. Built in from the GitHub repository's Actions variables
/// (LABELFORGE_GITHUB_CLIENT_ID, LABELFORGE_GOOGLE_CLIENT_ID, LABELFORGE_GOOGLE_CLIENT_SECRET) so lab mates don't
/// have to enter anything; can also be set on the Printer tab → Accounts. None of these are passwords: the Google
/// "secret" of a TV/limited-input client is not confidential (Google's own documentation says installed apps
/// can't keep one).
/// </summary>
public sealed class CloudConfig
{
    private static string? Built(string key) =>
        typeof(CloudConfig).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } v ? v.Trim() : null;

    private static string Get(string key) => Preferences.Get("cloud." + key, (string?)null) is { Length: > 0 } v ? v : Built(key) ?? "";
    private static void Set(string key, string value) => Preferences.Set("cloud." + key, (value ?? "").Trim());

    public string GitHubClientId { get => Get("GitHubClientId"); set => Set("GitHubClientId", value); }
    public string GoogleClientId { get => Get("GoogleClientId"); set => Set("GoogleClientId", value); }
    public string GoogleClientSecret { get => Get("GoogleClientSecret"); set => Set("GoogleClientSecret", value); }

    /// <summary>The shared library repository, "owner/name". Public, so anyone can browse and import.</summary>
    public string LibraryRepo
    {
        get => Preferences.Get("cloud.LibraryRepo", (string?)null) is { Length: > 0 } v ? v : Built("LibraryRepo") ?? "";
        set => Preferences.Set("cloud.LibraryRepo", (value ?? "").Trim().Trim('/'));
    }
    public string LibraryBranch
    {
        get => Preferences.Get("cloud.LibraryBranch", "main");
        set => Preferences.Set("cloud.LibraryBranch", string.IsNullOrWhiteSpace(value) ? "main" : value.Trim());
    }

    public bool HasBuiltInGitHub => Built("GitHubClientId") is not null;
    public bool HasBuiltInGoogle => Built("GoogleClientId") is not null;

    // ---- tokens: Android keystore-backed SecureStorage; the Windows test build (unpackaged) falls back to Preferences.
    public static async Task<string?> GetSecretAsync(string key)
    {
        try { return await SecureStorage.Default.GetAsync(key); }
        catch { return Preferences.Get("secret." + key, (string?)null); }
    }

    public static async Task SetSecretAsync(string key, string? value)
    {
        try
        {
            if (value is null) SecureStorage.Default.Remove(key);
            else await SecureStorage.Default.SetAsync(key, value);
        }
        catch
        {
            if (value is null) Preferences.Remove("secret." + key); else Preferences.Set("secret." + key, value);
        }
    }
}
