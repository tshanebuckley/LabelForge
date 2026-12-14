using LabelForge.Core.Conditions;

namespace LabelForge.App.Services;

/// <summary>The condition library: one JSON file per condition in the app's data folder.</summary>
public sealed class ConditionRepository
{
    public static readonly string[] BuiltIn = { "treatment", "genotype", "timepoint", "sex", "stain", "tissue" };

    private ConditionLibrary? _library;

    public ConditionStore Store { get; } = new(Path.Combine(FileSystem.AppDataDirectory, "conditions"));

    public event Action? Changed;

    public ConditionRepository()
    {
        if (!Preferences.Get("conditions-seeded-v1", false))
        {
            RestoreBuiltIns(overwrite: false);
            Preferences.Set("conditions-seeded-v1", true);
        }
    }

    /// <summary>Current library (cached until something is saved or deleted).</summary>
    public ConditionLibrary Library => _library ??= Store.LoadLibrary();

    public IReadOnlyList<ConditionStore.Entry> List() => Store.List();
    public ConditionDef Load(string id) => Store.Load(id);

    public LabelForge.Core.Schema.SchemaValidationResult Save(ConditionDef c)
    {
        var r = Store.Save(c);
        if (r.IsValid) Invalidate();
        return r;
    }

    public void Delete(string id) { Store.Delete(id); Invalidate(); }

    public int RestoreBuiltIns(bool overwrite)
    {
        var n = 0;
        foreach (var id in BuiltIn)
        {
            if (!overwrite && Store.Exists(id)) continue;
            using var stream = FileSystem.OpenAppPackageFileAsync($"conditions/{id}.json").GetAwaiter().GetResult();
            using var reader = new StreamReader(stream);
            if (Store.Save(ConditionStore.Parse(reader.ReadToEnd())).IsValid) n++;
        }
        Invalidate();
        return n;
    }

    private void Invalidate()
    {
        _library = null;
        Changed?.Invoke();
    }
}
