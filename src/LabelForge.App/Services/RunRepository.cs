using LabelForge.Core.Jobs;

namespace LabelForge.App.Services;

/// <summary>Saved runs on this phone (app storage → runs/).</summary>
public sealed class RunRepository
{
    private readonly string _dir = Path.Combine(FileSystem.AppDataDirectory, "runs");

    public RunRepository() => Directory.CreateDirectory(_dir);

    /// <summary>One row in the Saved runs list.</summary>
    public sealed class Entry
    {
        public string RunId { get; init; } = "";
        public string Name { get; init; } = "";
        public string TemplateName { get; init; } = "";
        public string Summary { get; init; } = "";
        public DateTime SavedAtUtc { get; init; }
        public string LocalPath { get; init; } = "";
    }

    public List<Entry> List()
    {
        var list = new List<Entry>();
        foreach (var path in Directory.EnumerateFiles(_dir, "*.json"))
        {
            try
            {
                var r = SavedRun.FromJson(File.ReadAllText(path));
                list.Add(new Entry { RunId = r.Id, Name = r.Name, TemplateName = r.TemplateName, Summary = r.Summary, SavedAtUtc = r.SavedAtUtc, LocalPath = path });
            }
            catch { /* not a run file: ignore */ }
        }
        return list.OrderByDescending(e => e.SavedAtUtc).ToList();
    }

    public async Task SaveAsync(SavedRun run)
    {
        run.SavedAtUtc = DateTime.UtcNow;
        await WriteLocalAsync(run, run.ToJson());
    }

    public async Task<SavedRun> LoadAsync(Entry e) => SavedRun.FromJson(await File.ReadAllTextAsync(e.LocalPath));

    /// <summary>
    /// The thing with this code, as labtrack recorded it, from the runs saved here: newest first, so a slide
    /// relabelled after staining is found as it is now. labtrack's whole document is kept with each run
    /// (<see cref="SavedRun.LabJob"/>), which is why the slide's own QR code does not have to carry it.
    /// </summary>
    public LabDomain.Doc? FindLabItem(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var jobs = List().OrderByDescending(e => e.SavedAtUtc).Select(e =>
        {
            try { return SavedRun.FromJson(File.ReadAllText(e.LocalPath)).LabJob; }
            catch { return null; }   // a run this version cannot read is passed over, not thrown
        });
        return LabelForge.Core.Jobs.LabItems.Find(jobs, code);
    }

    public void DeleteFromPhone(Entry e)
    {
        if (File.Exists(e.LocalPath)) File.Delete(e.LocalPath);
        Preferences.Remove(CopyKey(e.RunId)); // a link to a copy kept by an earlier version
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
