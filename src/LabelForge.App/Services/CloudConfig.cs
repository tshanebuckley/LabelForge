namespace LabelForge.App.Services;

/// <summary>
/// Settings for the shared library, and secure storage for the GitHub token. Nothing here is built into the app.
/// </summary>
public sealed class CloudConfig
{
    /// <summary>The shared library repository, "owner/name". Public, so anyone can browse and import.</summary>
    public string LibraryRepo
    {
        get => Preferences.Get("cloud.LibraryRepo", "");
        set => Preferences.Set("cloud.LibraryRepo", (value ?? "").Trim().Trim('/').Replace("https://github.com/", ""));
    }
    public string LibraryBranch
    {
        get => Preferences.Get("cloud.LibraryBranch", "main");
        set => Preferences.Set("cloud.LibraryBranch", string.IsNullOrWhiteSpace(value) ? "main" : value.Trim());
    }

    /// <summary>
    /// QR links use the shorter GitHub Pages address (owner.github.io/repo/l/id) instead of the file on github.com.
    /// Needs Pages switched on for the repository; a shorter address means a smaller QR code.
    /// </summary>
    public bool PagesLinks
    {
        get => Preferences.Get("cloud.PagesLinks", false);
        set => Preferences.Set("cloud.PagesLinks", value);
    }

    // ---- secrets: Android keystore-backed SecureStorage; the Windows test build (unpackaged) falls back to Preferences.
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
