using LabelForge.Core.Jobs;

namespace LabelForge.App.Services;

/// <summary>
/// Saved runs on this phone (app storage → runs/). A run can also have a copy in a file the user picked with the
/// system's "Save to…" screen (Google Drive, OneDrive, the phone's storage…); later saves update that copy too.
/// </summary>
public sealed class RunRepository
{
    private readonly IDocumentFiles _files;
    private readonly string _dir = Path.Combine(FileSystem.AppDataDirectory, "runs");

    public RunRepository(IDocumentFiles files)
    {
        _files = files;
        Directory.CreateDirectory(_dir);
    }

    /// <summary>One row in the Saved runs list.</summary>
    public sealed class Entry
    {
        public string RunId { get; init; } = "";
        public string Name { get; init; } = "";
        public string TemplateName { get; init; } = "";
        public string Summary { get; init; } = "";
        public DateTime SavedAtUtc { get; init; }
        public string LocalPath { get; init; } = "";
        /// <summary>Link to the copy the user saved elsewhere, if any.</summary>
        public string? CopyLink { get; set; }
        /// <summary>"Google Drive · Ctx stain.json"; null if there's no copy or it's gone.</summary>
        public string? CopyDescription { get; set; }
    }

    /// <param name="describeCopies">Ask Android where each copy is ("Google Drive · name.json"). Can be slow for
    /// cloud places, so call it off the main thread.</param>
    public List<Entry> List(bool describeCopies = false)
    {
        var list = new List<Entry>();
        foreach (var path in Directory.EnumerateFiles(_dir, "*.json"))
        {
            try
            {
                var r = SavedRun.FromJson(File.ReadAllText(path));
                var link = Preferences.Get(CopyKey(r.Id), (string?)null);
                list.Add(new Entry
                {
                    RunId = r.Id, Name = r.Name, TemplateName = r.TemplateName, Summary = r.Summary, SavedAtUtc = r.SavedAtUtc,
                    LocalPath = path, CopyLink = link,
                    CopyDescription = link is null ? null : describeCopies ? _files.Describe(link) ?? "saved elsewhere (can't be reached right now)" : "saved elsewhere",
                });
            }
            catch { /* not a run file: ignore */ }
        }
        return list.OrderByDescending(e => e.SavedAtUtc).ToList();
    }

    /// <summary>
    /// Saves on the phone; if the run has a copy elsewhere, updates it too. With <paramref name="newCopy"/>, first asks
    /// where to put a (new) copy. Returns a problem with the copy, if any (the phone copy is always saved).
    /// </summary>
    public async Task<string?> SaveAsync(SavedRun run, bool newCopy)
    {
        run.SavedAtUtc = DateTime.UtcNow;
        var json = run.ToJson();
        await WriteLocalAsync(run, json);

        var link = Preferences.Get(CopyKey(run.Id), (string?)null);
        try
        {
            if (newCopy)
            {
                var created = await _files.CreateAsync(run.FileName.Replace(".labelforge-run.json", ".json"), json);
                if (created is not null) Preferences.Set(CopyKey(run.Id), created);
                return null;
            }
            // Keep the link even if the copy can't be reached now (e.g. Drive offline); the next save tries again.
            if (link is not null) await _files.WriteAsync(link, json);
            return null;
        }
        catch (Exception ex) when (link is not null)
        {
            return $"its copy couldn't be updated ({ex.Message}). If you deleted or moved it, use \"Save to Google Drive or a file…\" to make a new one.";
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Opens a run file the user picks (Drive, Downloads…) and keeps a copy on the phone, linked to that file.</summary>
    public async Task<SavedRun?> ImportAsync()
    {
        var picked = await _files.OpenAsync();
        if (picked is null) return null;
        var run = SavedRun.FromJson(picked.Value.Text);
        await WriteLocalAsync(run, run.ToJson());
        Preferences.Set(CopyKey(run.Id), picked.Value.Link);
        return run;
    }

    public async Task<SavedRun> LoadAsync(Entry e) => SavedRun.FromJson(await File.ReadAllTextAsync(e.LocalPath));

    public void DeleteFromPhone(Entry e)
    {
        if (File.Exists(e.LocalPath)) File.Delete(e.LocalPath);
        Preferences.Remove(CopyKey(e.RunId));
    }

    /// <summary>Deletes the copy saved elsewhere. False if that place doesn't allow deleting from other apps.</summary>
    public async Task<bool> DeleteCopyAsync(Entry e)
    {
        if (e.CopyLink is null) return true;
        var ok = await _files.DeleteAsync(e.CopyLink);
        if (ok) { Preferences.Remove(CopyKey(e.RunId)); e.CopyLink = null; e.CopyDescription = null; }
        return ok;
    }

    /// <summary>
    /// Writes the phone copy safely: to a temporary file first, then swapped in, and only then are older files of the
    /// same run (e.g. under a previous name) removed. A full phone or a crash mid-save never loses the run.
    /// </summary>
    private async Task WriteLocalAsync(SavedRun run, string json)
    {
        var final = Path.Combine(_dir, run.FileName);
        var temp = final + ".tmp";
        await File.WriteAllTextAsync(temp, json);
        File.Move(temp, final, overwrite: true);
        foreach (var old in Directory.EnumerateFiles(_dir, "*.json"))
        {
            if (string.Equals(old, final, StringComparison.Ordinal)) continue;
            try { if (SavedRun.FromJson(File.ReadAllText(old)).Id == run.Id) File.Delete(old); }
            catch { /* not a run, or unreadable: leave it */ }
        }
    }

    private static string CopyKey(string runId) => "run-copy:" + runId;
}
