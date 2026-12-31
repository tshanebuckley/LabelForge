using LabelForge.Core.Conditions;
using LabDomain;

namespace LabelForge.App.Services;

/// <summary>The condition library: one JSON file per condition in the app's data folder.</summary>
public sealed class ConditionRepository
{
    /// <summary>Built-ins: the organoid slide conditions.</summary>
    public static readonly string[] BuiltIn = { "antibody_stain", "section", "panel", "cell_line", "organoid_type", "organoid_age",
                                                       "virus_infection", "agent", "treatment", "medium" };

    /// <summary>Earlier built-ins that are no longer defaults; removed once (v3). Examples remain in conditions/examples.</summary>
    private static readonly string[] Retired = { "treatment", "genotype", "timepoint", "sex", "stain", "tissue" };

    private ConditionLibrary? _library;

    public ConditionStore Store { get; } = new(Path.Combine(FileSystem.AppDataDirectory, "conditions"));

    public event Action? Changed;

    public ConditionRepository()
    {
        if (!Preferences.Get("conditions-seeded-v3", false))
        {
            foreach (var id in Retired) Store.Delete(id);
            RestoreBuiltIns(overwrite: false);
            Preferences.Set("conditions-seeded-v3", true);
        }
        // v4: dilution is a number after "1:", organoid age a number printed as d45 ("day 45" in the QR code).
        if (!Preferences.Get("conditions-seeded-v4", false))
        {
            RestoreOne("antibody_stain", overwrite: true);
            RestoreOne("organoid_age", overwrite: true);
            Preferences.Set("conditions-seeded-v4", true);
        }
        // v5: virus infection and treatment (with agents) as optional record sets. Replaces the old one-line treatment.
        if (!Preferences.Get("conditions-seeded-v5", false))
        {
            foreach (var id in new[] { "virus_infection", "agent", "treatment" }) RestoreOne(id, overwrite: true);
            Preferences.Set("conditions-seeded-v5", true);
        }
        // v6: stain colours print as short codes (R, G, FR…), the QR code keeps full names; shorter QR wording for
        // infections and treatments so the code stays scannable on 19 mm tape.
        if (!Preferences.Get("conditions-seeded-v6", false))
        {
            foreach (var id in new[] { "antibody_stain", "virus_infection", "treatment", "agent" }) RestoreOne(id, overwrite: true);
            Preferences.Set("conditions-seeded-v6", true);
        }
        // v7: the medium (from labtrack), and a stain's secondary antibody. An antibody condition changed on this phone
        // keeps its changes: only the new field is added to it.
        if (!Preferences.Get("conditions-seeded-v7", false))
        {
            RestoreOne("medium", overwrite: false);
            AddField("antibody_stain", "secondary", after: "host");
            Preferences.Set("conditions-seeded-v7", true);
        }
    }

    /// <summary>Current library (cached until something is saved or deleted).</summary>
    public ConditionLibrary Library => _library ??= Store.LoadLibrary();

    public IReadOnlyList<ConditionStore.Entry> List() => Store.List();
    public Condition Load(string id) => Store.Load(id);

    public LabelForge.Core.Schema.SchemaValidationResult Save(Condition c)
    {
        var r = Store.Save(c);
        if (r.IsValid) Invalidate();
        return r;
    }

    public void Delete(string id) { Store.Delete(id); Invalidate(); }

    public int RestoreBuiltIns(bool overwrite)
    {
        var n = 0;
        foreach (var id in BuiltIn) if (RestoreOne(id, overwrite)) n++;
        Invalidate();
        return n;
    }

    private bool RestoreOne(string id, bool overwrite)
    {
        if (!overwrite && Store.Exists(id)) return false;
        return Store.Save(Packaged(id)).IsValid;
    }

    private static Condition Packaged(string id)
    {
        using var stream = FileSystem.OpenAppPackageFileAsync($"conditions/{id}.json").GetAwaiter().GetResult();
        using var reader = new StreamReader(stream);
        return ConditionStore.Parse(reader.ReadToEnd());
    }

    /// <summary>Adds a field the built-in condition has gained to this phone's copy of it, if it isn't there.</summary>
    private void AddField(string id, string key, string after)
    {
        try
        {
            if (!Store.Exists(id)) return;
            var mine = Store.Load(id);
            var packaged = Packaged(id);
            if (!mine.HasFields || mine.Fields.Any(f => f.Key == key) || packaged.Fields.FirstOrDefault(f => f.Key == key) is not { } field) return;
            var at = mine.Fields.FindIndex(f => f.Key == after);
            mine.Fields.Insert(at < 0 ? mine.Fields.Count : at + 1, field);
            // The wording for the QR code too, if it is still the built-in's from before.
            if (mine.DetailFormat == "{target} {dilution} {host} {color}") mine.DetailFormat = packaged.DetailFormat;
            Store.Save(mine);
        }
        catch (Exception) { /* a damaged copy stays as it is; the Conditions tab says what is wrong with it */ }
    }

    private void Invalidate()
    {
        _library = null;
        Changed?.Invoke();
    }
}
