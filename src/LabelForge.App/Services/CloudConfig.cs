namespace LabelForge.App.Services;

/// <summary>
/// Settings for the shared library, and secure storage for the GitHub token. Nothing here is built into the app.
/// </summary>
public sealed class CloudConfig
{
    /// <summary>The templates library, "owner/name".</summary>
    public string LibraryRepo
    {
        get => Preferences.Get("cloud.LibraryRepo", "");
        set => Preferences.Set("cloud.LibraryRepo", LabelForge.Core.Jobs.LibraryRepos.Normalize(value));
    }

    /// <summary>The modules library (conditions). Until one is chosen, the templates library (as before).</summary>
    public string ConditionsRepo
    {
        get => Preferences.Get("cloud.ConditionsRepo", "") is { Length: > 0 } r ? r : LibraryRepo;
        set => Preferences.Set("cloud.ConditionsRepo", LabelForge.Core.Jobs.LibraryRepos.Normalize(value));
    }
    public string ConditionsBranch
    {
        get => Preferences.Get("cloud.ConditionsRepo", "").Length > 0 ? Preferences.Get("cloud.ConditionsBranch", "main") : LibraryBranch;
        set => Preferences.Set("cloud.ConditionsBranch", string.IsNullOrWhiteSpace(value) ? "main" : value.Trim());
    }

    /// <summary>The label store: where the pages QR codes link to are saved (chosen with the QR code). Until one is
    /// chosen, the library (as before there were two).</summary>
    public string StoreRepo
    {
        get => Preferences.Get("cloud.StoreRepo", "") is { Length: > 0 } r ? r : LibraryRepo;
        set => Preferences.Set("cloud.StoreRepo", LabelForge.Core.Jobs.LibraryRepos.Normalize(value));
    }
    /// <summary>A label store of its own is chosen (not the templates library standing in for it).</summary>
    public bool HasOwnStore => Preferences.Get("cloud.StoreRepo", "").Length > 0;
    /// <summary>A modules library of its own is chosen.</summary>
    public bool HasOwnConditions => Preferences.Get("cloud.ConditionsRepo", "").Length > 0;

    public string StoreBranch
    {
        get => Preferences.Get("cloud.StoreRepo", "").Length > 0 ? Preferences.Get("cloud.StoreBranch", "main") : LibraryBranch;
        set => Preferences.Set("cloud.StoreBranch", string.IsNullOrWhiteSpace(value) ? "main" : value.Trim());
    }

    /// <summary>The LabelForge libraries this phone knows (found on GitHub, made here or entered by hand), kept so
    /// the list doesn't have to be looked up every time; <see cref="LibrariesCheckedAt"/> says when GitHub was asked.</summary>
    public List<LabelForge.Core.Jobs.LibraryRepo> Libraries
    {
        get => LabelForge.Core.Jobs.LibraryRepos.FromJson(Preferences.Get("cloud.Libraries", "[]"));
        set => Preferences.Set("cloud.Libraries", LabelForge.Core.Jobs.LibraryRepos.ToJson(value));
    }

    public DateTimeOffset? LibrariesCheckedAt
    {
        get => DateTimeOffset.TryParse(Preferences.Get("cloud.LibrariesCheckedAt", ""), out var t) ? t : null;
        set => Preferences.Set("cloud.LibrariesCheckedAt", value?.ToString("o") ?? "");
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
