using LabelForge.Core.Schema;

namespace LabelForge.App.Services;

/// <summary>
/// Templates live as JSON files in the app's data folder. The built-in templates (organoid slide, tracked slide and tube) are copied there on
/// first start. The calibration label is read straight from the app package and isn't listed with the templates.
/// Other examples (standard slide, 1.5 ml tube) are in the repository under templates/examples for import.
/// </summary>
public sealed class TemplateRepository
{
    public static readonly string[] BuiltIn = { "slide-organoid", "slide-tracked", "tube-tracked" };

    /// <summary>Earlier built-ins that are no longer defaults; removed from the data folder once (v4).</summary>
    private static readonly string[] Retired = { "slide-standard", "tube-1-5ml", "calibration" };

    public SchemaStore Store { get; } = new(Path.Combine(FileSystem.AppDataDirectory, "templates"));

    // Seed here (not in App) because pages are built, and list templates, before App's constructor body runs.
    public TemplateRepository() => EnsureSeeded();

    public void EnsureSeeded()
    {
        if (!Preferences.Get("seeded-v4", false))
        {
            foreach (var id in Retired) Store.Delete(id);
            RestoreBuiltIns(overwrite: false);
            Preferences.Set("seeded-v4", true);
        }
        // v5: the organoid template prints dates with separators (yy-MM-dd).
        if (!Preferences.Get("seeded-v5", false))
        {
            RestoreBuiltIns(overwrite: true);
            Preferences.Set("seeded-v5", true);
        }
        // v6: collection and sectioning dates; optional infection and treatment conditions.
        if (!Preferences.Get("seeded-v6", false))
        {
            RestoreBuiltIns(overwrite: true);
            Preferences.Set("seeded-v6", true);
        }
        // v7: QR code on by default, automatic size, and on its own piece when the text wouldn't fit beside it.
        if (!Preferences.Get("seeded-v7", false))
        {
            RestoreBuiltIns(overwrite: true);
            Preferences.Set("seeded-v7", true);
        }
        // v8: scissor guides at the start of every label ("line"), the first one marking where to trim the lead.
        if (!Preferences.Get("seeded-v8", false))
        {
            RestoreBuiltIns(overwrite: true);
            Preferences.Set("seeded-v8", true);
        }
        // v9: slides and tubes sent by labtrack. Only the new ones: templates changed on this phone stay as they are.
        if (!Preferences.Get("seeded-v9", false))
        {
            RestoreBuiltIns(overwrite: false);
            Preferences.Set("seeded-v9", true);
        }
    }

    /// <summary>Copies the bundled templates into the store. With overwrite=false, existing files are kept.</summary>
    public int RestoreBuiltIns(bool overwrite)
    {
        var n = 0;
        foreach (var id in BuiltIn)
        {
            if (!overwrite && Store.Exists(id)) continue;
            if (Store.Save(LoadPackaged(id)).IsValid) n++;
        }
        return n;
    }

    /// <summary>A template bundled with the app (e.g. "calibration"), not from the data folder.</summary>
    public LabelSchema LoadPackaged(string id)
    {
        using var stream = FileSystem.OpenAppPackageFileAsync($"templates/{id}.json").GetAwaiter().GetResult();
        using var reader = new StreamReader(stream);
        return SchemaJson.Parse(reader.ReadToEnd());
    }

    public IReadOnlyList<SchemaStore.Entry> List() => Store.List();
    public LabelSchema Load(string id) => Store.Load(id);
    public SchemaValidationResult Save(LabelSchema s) => Store.Save(s);
    public void Delete(string id) => Store.Delete(id);
}
