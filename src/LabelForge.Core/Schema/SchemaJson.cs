using System.Text.Json;
using System.Text.Json.Serialization;

namespace LabelForge.Core.Schema;

public static class SchemaJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static LabelSchema Parse(string json)
    {
        var schema = JsonSerializer.Deserialize<LabelSchema>(json, Options)
                     ?? throw new JsonException("Template file is empty.");
        schema.Label ??= new LabelGeometry();
        schema.Fields ??= new();
        schema.Conditions ??= new();
        schema.Repeat ??= new RepeatDef();
        schema.Repeat.Axes ??= new();
        schema.Lines ??= new();
        return schema;
    }

    public static string Serialize(LabelSchema schema) => JsonSerializer.Serialize(schema, Options);

    /// <summary>Deep copy via JSON round-trip.</summary>
    public static LabelSchema Clone(LabelSchema schema) => Parse(Serialize(schema));
}
