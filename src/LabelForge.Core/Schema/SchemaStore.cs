using System.Text;

namespace LabelForge.Core.Schema;

/// <summary>Saves templates as one JSON file per template in a folder.</summary>
public sealed class SchemaStore
{
    public string Directory { get; }

    public SchemaStore(string directory)
    {
        Directory = directory;
        System.IO.Directory.CreateDirectory(directory);
    }

    public sealed record Entry(string Id, string Name, string? Description, string Path, string? LoadError);

    public IReadOnlyList<Entry> List()
    {
        var result = new List<Entry>();
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*.json"))
        {
            try
            {
                var s = SchemaJson.Parse(File.ReadAllText(path));
                result.Add(new Entry(s.Id, string.IsNullOrWhiteSpace(s.Name) ? s.Id : s.Name, s.Description, path, null));
            }
            catch (Exception ex)
            {
                var id = System.IO.Path.GetFileNameWithoutExtension(path);
                result.Add(new Entry(id, id, null, path, ex.Message));
            }
        }
        return result.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public bool Exists(string id) => File.Exists(PathFor(id));

    public LabelSchema Load(string id) => SchemaJson.Parse(File.ReadAllText(PathFor(id)));

    /// <summary>Validates, then writes atomically (temp file + move) so a crash never leaves half a template.</summary>
    public SchemaValidationResult Save(LabelSchema schema)
    {
        var validation = SchemaValidator.Validate(schema);
        if (!validation.IsValid) return validation;

        var path = PathFor(schema.Id);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, SchemaJson.Serialize(schema), Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
        return validation;
    }

    public void Delete(string id)
    {
        var path = PathFor(id);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Returns an id based on <paramref name="baseId"/> that no stored template uses yet.</summary>
    public string UniqueId(string baseId)
    {
        var id = MakeId(baseId);
        if (!Exists(id)) return id;
        for (var i = 2; ; i++)
        {
            var candidate = $"{id}-{i}";
            if (!Exists(candidate)) return candidate;
        }
    }

    public static string MakeId(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in text.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch)) sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var id = sb.ToString().Trim('-');
        return id.Length == 0 ? "template" : id;
    }

    private string PathFor(string id) => System.IO.Path.Combine(Directory, MakeId(id) + ".json");
}
