namespace LabelForge.App.Services;

/// <summary>
/// Files the user picks with the system's own "Save to… / Open from…" screen. On Android that lists Google Drive
/// (when the Drive app is installed and signed in), OneDrive, Nextcloud, USB storage and the phone itself; LabelForge
/// needs no account or set-up of its own for any of them.
/// A picked file is remembered (by a document link) so later saves update it and it can be deleted from here.
/// </summary>
public interface IDocumentFiles
{
    /// <summary>Lets the user pick a place and name; writes the content. Null if cancelled.</summary>
    Task<string?> CreateAsync(string suggestedName, string content);
    /// <summary>Lets the user pick a file; returns its link and text. Null if cancelled.</summary>
    Task<(string Link, string Text)?> OpenAsync();
    /// <summary>Overwrites a file picked earlier.</summary>
    Task WriteAsync(string link, string content);
    /// <summary>Deletes a file picked earlier; false if the place doesn't allow it.</summary>
    Task<bool> DeleteAsync(string link);
    /// <summary>"Google Drive · Ctx stain.json", or null if the file can't be reached any more.</summary>
    string? Describe(string link);
}

#if ANDROID
public sealed class AndroidDocumentFiles : IDocumentFiles
{
    private const int CreateCode = 0x4C46; // "LF"
    private const int OpenCode = 0x4C47;
    private static TaskCompletionSource<Android.Net.Uri?>? _pending;

    /// <summary>Called by MainActivity.OnActivityResult.</summary>
    public static bool OnActivityResult(int requestCode, Android.App.Result result, Android.Content.Intent? data)
    {
        if (requestCode is not (CreateCode or OpenCode)) return false;
        _pending?.TrySetResult(result == Android.App.Result.Ok ? data?.Data : null);
        return true;
    }

    private static Android.Content.ContentResolver Resolver => Android.App.Application.Context.ContentResolver!;

    private static async Task<Android.Net.Uri?> LaunchAsync(Android.Content.Intent intent, int code)
    {
        var activity = Platform.CurrentActivity ?? throw new InvalidOperationException("No window to show the file picker in.");
        _pending?.TrySetResult(null);
        _pending = new TaskCompletionSource<Android.Net.Uri?>();
        activity.StartActivityForResult(intent, code);
        var uri = await _pending.Task;
        if (uri is not null) Persist(uri);
        return uri;
    }

    /// <summary>Keeps access across restarts, so the file can be updated or deleted later.</summary>
    private static void Persist(Android.Net.Uri uri)
    {
        var flags = Android.Content.ActivityFlags.GrantReadUriPermission | Android.Content.ActivityFlags.GrantWriteUriPermission;
        try { Resolver.TakePersistableUriPermission(uri, flags); }
        catch
        {
            try { Resolver.TakePersistableUriPermission(uri, Android.Content.ActivityFlags.GrantReadUriPermission); } catch { /* access for this session only */ }
        }
    }

    public async Task<string?> CreateAsync(string suggestedName, string content)
    {
        var intent = new Android.Content.Intent(Android.Content.Intent.ActionCreateDocument);
        intent.AddCategory(Android.Content.Intent.CategoryOpenable);
        intent.SetType("application/json");
        intent.PutExtra(Android.Content.Intent.ExtraTitle, suggestedName);
        var uri = await LaunchAsync(intent, CreateCode);
        if (uri is null) return null;
        await WriteAsync(uri.ToString()!, content);
        return uri.ToString();
    }

    public async Task<(string Link, string Text)?> OpenAsync()
    {
        var intent = new Android.Content.Intent(Android.Content.Intent.ActionOpenDocument);
        intent.AddCategory(Android.Content.Intent.CategoryOpenable);
        intent.SetType("*/*"); // providers label .json files differently (application/json, text/plain, octet-stream)
        var uri = await LaunchAsync(intent, OpenCode);
        if (uri is null) return null;
        await using var stream = Resolver.OpenInputStream(uri) ?? throw new IOException("Couldn't read the file.");
        using var reader = new StreamReader(stream);
        return (uri.ToString()!, await reader.ReadToEndAsync());
    }

    public async Task WriteAsync(string link, string content)
    {
        var uri = Android.Net.Uri.Parse(link)!;
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        Stream? stream;
        try { stream = Resolver.OpenOutputStream(uri, "wt"); }        // "write, truncate first"
        catch (Java.Lang.Exception)
        {
            // Some providers only accept "w", and not all of them empty the file first: a shorter text would leave
            // the end of the old one behind and the run wouldn't open. JSON allows trailing spaces, so pad to the old size.
            var oldSize = SizeOf(uri);
            if (oldSize > bytes.Length)
                bytes = bytes.Concat(Enumerable.Repeat((byte)' ', (int)(oldSize - bytes.Length))).ToArray();
            stream = Resolver.OpenOutputStream(uri, "w");
        }
        await using (stream ?? throw new IOException("Couldn't write the file."))
            await stream.WriteAsync(bytes);
    }

    private static long SizeOf(Android.Net.Uri uri)
    {
        try
        {
            using var c = Resolver.Query(uri, new[] { Android.Provider.IOpenableColumns.Size }, null, null, null);
            return c is not null && c.MoveToFirst() && !c.IsNull(0) ? c.GetLong(0) : 0;
        }
        catch { return 0; }
    }

    public Task<bool> DeleteAsync(string link)
    {
        try
        {
            var ok = Android.Provider.DocumentsContract.DeleteDocument(Resolver, Android.Net.Uri.Parse(link)!);
            Release(link);
            return Task.FromResult(ok);
        }
        catch { return Task.FromResult(false); }
    }

    public string? Describe(string link)
    {
        try
        {
            var uri = Android.Net.Uri.Parse(link)!;
            using var c = Resolver.Query(uri, new[] { Android.Provider.IOpenableColumns.DisplayName }, null, null, null);
            if (c is null || !c.MoveToFirst()) return null;
            var name = c.GetString(0) ?? "file";
            var where = uri.Authority switch
            {
                { } a when a.StartsWith("com.google.android.apps.docs") => "Google Drive",
                { } a when a.Contains("onedrive", StringComparison.OrdinalIgnoreCase) => "OneDrive",
                { } a when a.Contains("nextcloud", StringComparison.OrdinalIgnoreCase) => "Nextcloud",
                { } a when a.Contains("externalstorage") || a.Contains("media") => "This device",
                { } a => a,
                _ => "File",
            };
            return $"{where} · {name}";
        }
        catch { return null; } // deleted elsewhere, or access was removed
    }

    private static void Release(string link)
    {
        try
        {
            Resolver.ReleasePersistableUriPermission(Android.Net.Uri.Parse(link)!,
                Android.Content.ActivityFlags.GrantReadUriPermission | Android.Content.ActivityFlags.GrantWriteUriPermission);
        }
        catch { }
    }
}
#endif

/// <summary>Windows test build: a "LabelForge runs" folder in Documents, plus the standard open picker.</summary>
public sealed class FolderDocumentFiles : IDocumentFiles
{
    private static string Folder
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LabelForge runs");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public async Task<string?> CreateAsync(string suggestedName, string content)
    {
        var path = Path.Combine(Folder, suggestedName);
        await File.WriteAllTextAsync(path, content);
        return path;
    }

    public async Task<(string Link, string Text)?> OpenAsync()
    {
        var picked = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Open a saved run" });
        if (picked is null) return null;
        return (picked.FullPath, await File.ReadAllTextAsync(picked.FullPath));
    }

    public Task WriteAsync(string link, string content) => File.WriteAllTextAsync(link, content);

    public Task<bool> DeleteAsync(string link)
    {
        if (!File.Exists(link)) return Task.FromResult(false);
        File.Delete(link);
        return Task.FromResult(true);
    }

    public string? Describe(string link) => File.Exists(link) ? $"Documents · {Path.GetFileName(link)}" : null;
}
