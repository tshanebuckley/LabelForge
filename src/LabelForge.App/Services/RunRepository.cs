using LabelForge.Core.Jobs;

namespace LabelForge.App.Services;

/// <summary>
/// Saved runs on this phone (app storage → runs/), plus their copies in Google Drive when signed in.
/// A run has one id everywhere, so saving it again replaces both copies instead of making duplicates.
/// </summary>
public sealed class RunRepository
{
    private readonly GoogleDriveService _drive;
    private readonly string _dir = Path.Combine(FileSystem.AppDataDirectory, "runs");

    public RunRepository(GoogleDriveService drive)
    {
        _drive = drive;
        Directory.CreateDirectory(_dir);
    }

    public GoogleDriveService Drive => _drive;

    /// <summary>One row in the Saved runs list, wherever the run is stored.</summary>
    public sealed class Entry
    {
        public string RunId { get; init; } = "";
        public string Name { get; set; } = "";
        public string TemplateName { get; set; } = "";
        public string Summary { get; set; } = "";
        public DateTime SavedAtUtc { get; set; }
        public string? LocalPath { get; set; }
        public string? DriveFileId { get; set; }
        public bool OnPhone => LocalPath is not null;
        public bool InDrive => DriveFileId is not null;
    }

    public List<Entry> ListLocal()
    {
        var list = new List<Entry>();
        foreach (var path in Directory.EnumerateFiles(_dir, "*.json"))
        {
            try
            {
                var r = SavedRun.FromJson(File.ReadAllText(path));
                list.Add(new Entry
                {
                    RunId = r.Id, Name = r.Name, TemplateName = r.TemplateName, Summary = r.Summary, SavedAtUtc = r.SavedAtUtc,
                    LocalPath = path, DriveFileId = Preferences.Get(DriveKey(r.Id), (string?)null),
                });
            }
            catch { /* not a run file: ignore */ }
        }
        return list;
    }

    /// <summary>Phone + Drive, merged by run id, newest first. <paramref name="driveError"/> explains a Drive problem.</summary>
    public async Task<(List<Entry> Runs, string? DriveError)> ListAllAsync(CancellationToken ct = default)
    {
        var byId = ListLocal().ToDictionary(e => e.RunId);
        string? error = null;
        if (_drive.IsSignedIn)
        {
            try
            {
                var remote = await _drive.ListAsync(ct);
                // Forget Drive links of files that were deleted in Drive.
                foreach (var e in byId.Values.Where(e => e.DriveFileId is not null && remote.All(r => r.FileId != e.DriveFileId)))
                {
                    e.DriveFileId = null;
                    Preferences.Remove(DriveKey(e.RunId));
                }
                foreach (var r in remote)
                {
                    var key = r.RunId.Length > 0 ? r.RunId : "drive:" + r.FileId;
                    if (byId.TryGetValue(key, out var e))
                    {
                        e.DriveFileId = r.FileId;
                        Preferences.Set(DriveKey(e.RunId), r.FileId);
                    }
                    else byId[key] = new Entry { RunId = key, Name = r.Name, TemplateName = r.TemplateName, Summary = r.Summary, SavedAtUtc = r.SavedAtUtc, DriveFileId = r.FileId };
                }
            }
            catch (Exception ex) { error = ex.Message; }
        }
        return (byId.Values.OrderByDescending(e => e.SavedAtUtc).ToList(), error);
    }

    /// <summary>Saves on the phone and, if wanted and signed in, to Drive. Returns a Drive problem, if any.</summary>
    public async Task<string?> SaveAsync(SavedRun run, bool toDrive, CancellationToken ct = default)
    {
        run.SavedAtUtc = DateTime.UtcNow;
        foreach (var old in ListLocal().Where(e => e.RunId == run.Id && e.LocalPath is not null)) File.Delete(old.LocalPath!); // name may have changed
        await File.WriteAllTextAsync(Path.Combine(_dir, run.FileName), run.ToJson(), ct);
        if (!toDrive || !_drive.IsSignedIn) return null;
        try
        {
            var id = await _drive.UploadAsync(run, Preferences.Get(DriveKey(run.Id), (string?)null), ct);
            Preferences.Set(DriveKey(run.Id), id);
            return null;
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // The linked Drive file was deleted there: upload a new one.
            Preferences.Remove(DriveKey(run.Id));
            try { Preferences.Set(DriveKey(run.Id), await _drive.UploadAsync(run, null, ct)); return null; }
            catch (Exception ex) { return ex.Message; }
        }
        catch (Exception ex) { return ex.Message; }
    }

    public async Task<SavedRun> LoadAsync(Entry e, CancellationToken ct = default)
    {
        if (e.LocalPath is not null && File.Exists(e.LocalPath)) return SavedRun.FromJson(await File.ReadAllTextAsync(e.LocalPath, ct));
        if (e.DriveFileId is null) throw new FileNotFoundException("This run isn't on the phone or in Drive any more.");
        var run = await _drive.DownloadAsync(e.DriveFileId, ct);
        // Keep a copy on the phone so it opens offline next time.
        await File.WriteAllTextAsync(Path.Combine(_dir, run.FileName), run.ToJson(), ct);
        Preferences.Set(DriveKey(run.Id), e.DriveFileId);
        return run;
    }

    public void DeleteLocal(Entry e)
    {
        if (e.LocalPath is not null && File.Exists(e.LocalPath)) File.Delete(e.LocalPath);
        e.LocalPath = null;
    }

    public async Task DeleteFromDriveAsync(Entry e, CancellationToken ct = default)
    {
        if (e.DriveFileId is null) return;
        try { await _drive.TrashAsync(e.DriveFileId, ct); }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { /* already gone */ }
        Preferences.Remove(DriveKey(e.RunId));
        e.DriveFileId = null;
    }

    private static string DriveKey(string runId) => "run-drive:" + runId;
}
