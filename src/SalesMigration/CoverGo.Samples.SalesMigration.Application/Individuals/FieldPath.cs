using System.Text.Json.Nodes;

namespace CoverGo.Samples.SalesMigration.Application.Individuals;

// Reads and writes a value at a dotted path inside .fields[], e.g. "legacyId" or "legacy.id"
public static class FieldPath
{
    public static string? Read(JsonObject? fields, string path)
    {
        JsonNode? node = fields;
        foreach (var key in path.Split('.'))
        {
            node = (node as JsonObject)?[key];
        }

        // Only a JSON string counts
        // The lookup sends legacy ids as strings, and CoverGo never matches a string against a stored number
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    public static void Write(JsonObject fields, string path, string value)
    {
        var keys = path.Split('.');
        var parent = fields;
        foreach (var key in keys[..^1])
        {
            if (parent[key] is not JsonObject child)
            {
                child = [];
                parent[key] = child;
            }

            parent = child;
        }

        parent[keys[^1]] = value;
    }
}
