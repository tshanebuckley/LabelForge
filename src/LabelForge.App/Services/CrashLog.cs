namespace LabelForge.App.Services;

/// <summary>Writes unhandled exceptions to a text file, so start-up crashes can be diagnosed.</summary>
public static class CrashLog
{
    public static string PathName
    {
        get
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var dir = string.IsNullOrEmpty(docs) ? Path.GetTempPath() : Path.Combine(docs, "LabelForge");
            return Path.Combine(dir, "crash-log.txt");
        }
    }

    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Write("UnobservedTaskException", e.Exception); e.SetObserved(); };
    }

    public static void Write(string where, Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            File.AppendAllText(PathName, $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} {where}\n{ex}\n\n");
        }
        catch { /* never throw from the crash logger */ }
    }
}
