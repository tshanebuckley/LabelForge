using LabelForge.Core.Schema;

namespace LabelForge.App.Services;

/// <summary>Templates live as JSON files in the app's data folder; built-ins are copied there on first start.</summary>
public sealed class TemplateRepository
{
    public static readonly string[] BuiltIn = { "slide-standard", "slide-organoid", "tube-1-5ml", "calibration" };

    public SchemaStore Store { get; } = new(Path.Combine(FileSystem.AppDataDirectory, "templates"));

    // Seed here (not in App) because pages are built, and list templates, before App's constructor body runs.
    public TemplateRepository() => EnsureSeeded();

    public void EnsureSeeded()
    {
        if (!Preferences.Get("seeded-v1", false))
        {
            RestoreBuiltIns(overwrite: false);
            Preferences.Set("seeded-v1", true);
        }
        // v2: built-in templates now use the condition library instead of free-text list fields.
        if (!Preferences.Get("seeded-v2", false))
        {
            RestoreBuiltIns(overwrite: true);
            Preferences.Set("seeded-v2", true);
        }
        // v3: adds the organoid slide template (sections & stains); existing templates are kept.
        if (!Preferences.Get("seeded-v3", false))
        {
            RestoreBuiltIns(overwrite: false);
            Preferences.Set("seeded-v3", true);
        }
    }

    /// <summary>Copies the bundled templates into the store. With overwrite=false, existing files are kept.</summary>
    public int RestoreBuiltIns(bool overwrite)
    {
        var n = 0;
        foreach (var id in BuiltIn)
        {
            if (!overwrite && Store.Exists(id)) continue;
            using var stream = FileSystem.OpenAppPackageFileAsync($"templates/{id}.json").GetAwaiter().GetResult();
            using var reader = new StreamReader(stream);
            var schema = SchemaJson.Parse(reader.ReadToEnd());
            if (Store.Save(schema).IsValid) n++;
        }
        return n;
    }

    public IReadOnlyList<SchemaStore.Entry> List() => Store.List();
    public LabelSchema Load(string id) => Store.Load(id);
    public SchemaValidationResult Save(LabelSchema s) => Store.Save(s);
    public void Delete(string id) => Store.Delete(id);
}
