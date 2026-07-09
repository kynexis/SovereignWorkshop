using System.Text.Json;
using System.Text.Json.Serialization;

namespace SovereignMCPServer.Converters;

/// <summary>
/// Handles the case where an LLM sends an empty string, a JSON-encoded string, or a proper array.
/// Accepts: null → null, "" → null, ["a","b"] → ["a","b"], "single" → ["single"]
/// Also handles JSON-encoded strings like '"["a","b"]"' → ["a","b"]
/// </summary>
public class FlexibleStringArrayConverter : JsonConverter<string[]?>
{
    public override string[]? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        if (reader.TokenType == JsonTokenType.String)
        {
            var str = reader.GetString();
            if (string.IsNullOrWhiteSpace(str))
                return null;

            var trimmed = str.Trim();

            // Check if this string is actually a JSON-encoded array
            if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
            {
                try
                {
                    var parsed = JsonSerializer.Deserialize<List<string>>(trimmed, options);
                    if (parsed != null)
                    {
                        var filtered = parsed.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
                        return filtered.Length == 0 ? null : filtered;
                    }
                }
                catch
                {
                    // Not valid JSON array, treat as single string
                }
            }

            return [trimmed];
        }

        if (reader.TokenType == JsonTokenType.StartArray)
        {
            var list = new List<string>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType == JsonTokenType.String)
                {
                    var val = reader.GetString();
                    if (!string.IsNullOrWhiteSpace(val))
                        list.Add(val!.Trim());
                }
            }
            return list.Count == 0 ? null : [.. list];
        }

        return null;
    }

    public override void Write(Utf8JsonWriter writer, string[]? value, JsonSerializerOptions options)
    {
        if (value == null || value.Length == 0)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStartArray();
            foreach (var item in value)
                writer.WriteStringValue(item);
            writer.WriteEndArray();
        }
    }
}
