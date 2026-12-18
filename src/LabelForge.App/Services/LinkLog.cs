namespace LabelForge.App.Services;

/// <summary>
/// What the lablink link did, step by step, with times: the desktop code scanned, Bluetooth permission, advertising,
/// Bluetooth connections seen, the handshake, each message and answer, and why the link closed. Kept in memory for
/// the screen (About → lablink log, or "Log" on the link card) and appended to lablink-log.txt in the app's data
/// folder, so it survives a restart and can be shared.
/// </summary>
public static class LinkLog
{
    private const int Keep = 600;
    private static readonly object Gate = new();
    private static readonly List<string> Lines = new();
    private static bool _loaded;

    /// <summary>Raised (on any thread) after a line is added.</summary>
    public static event Action? Changed;

    public static string PathName => Path.Combine(FileSystem.AppDataDirectory, "lablink-log.txt");

    public static void Add(string text)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {text}";
        lock (Gate)
        {
            Load();
            Lines.Add(line);
            if (Lines.Count > Keep) Lines.RemoveRange(0, Lines.Count - Keep);
            try { File.AppendAllText(PathName, line + "\n"); } catch { /* the log never breaks the link */ }
        }
        System.Diagnostics.Debug.WriteLine("lablink: " + text);
#if ANDROID
        Android.Util.Log.Info("LabelForge.lablink", text);
#endif
        Changed?.Invoke();
    }

    public static IReadOnlyList<string> Snapshot()
    {
        lock (Gate) { Load(); return Lines.ToList(); }
    }

    public static string Text() => string.Join("\n", Snapshot());

    public static void Clear()
    {
        lock (Gate)
        {
            Lines.Clear();
            _loaded = true;
            try { File.WriteAllText(PathName, ""); } catch { }
        }
        Changed?.Invoke();
    }

    // under Gate: the lines from earlier runs, once; the file is cut back to the last lines kept
    private static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(PathName)) return;
            var old = File.ReadAllLines(PathName);
            Lines.AddRange(old.Skip(Math.Max(0, old.Length - Keep)));
            if (old.Length > Keep) File.WriteAllLines(PathName, Lines);
        }
        catch { }
    }
}
