using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using SovereignWorkshop.Core.Models.MCP;

namespace SovereignWorkshop.Core.Models.MCP
{
    /// <summary>
    /// Helper extensions to convert the project's InputSchema / PropertyDetails model into an
    /// OpenAI/GPT-OSS-style JSON Schema object. Uses System.Text.Json so callers can serialize directly.
    /// The implementation is defensive (null checks) because various projects may have slightly different shapes.
    /// </summary>
    public static class InputSchemaExtensions
    {
        /// <summary>
        /// Convert InputSchema into a System.Text.Json.JsonElement representing a JSON Schema object
        /// suitable for OpenAI-style "function" definitions (type/properties/required).
        /// Returns null if input is null.
        /// </summary>
        public static JsonElement? ToOpenAiJsonSchema(this InputSchema? schema)
        {
            if (schema == null) return null;

            // Build a plain-object representation (Dictionary) that System.Text.Json will serialize into the required
            // JSON Schema shape. We avoid relying on concrete runtime types other than what InputSchema exposes.
            var dict = ConvertToDictionary(schema);

            // Serialize -> parse into JsonDocument -> return root element (clone to allow disposal)
            var serialized = JsonSerializer.Serialize(dict);
            using var doc = JsonDocument.Parse(serialized);
            return doc.RootElement.Clone();
        }

        // Convert input schema into a plain dictionary shaped like a JSON Schema object.
        private static Dictionary<string, object?> ConvertToDictionary(InputSchema schema)
        {
            var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

            // type
            var type = schema.Type;
            result["type"] = string.IsNullOrWhiteSpace(type) ? "object" : type;

            // properties
            var properties = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (schema.Properties != null)
            {
                foreach (var kv in schema.Properties)
                {
                    if (kv.Key == null) continue;
                    properties[kv.Key] = ConvertPropertySafe(kv.Value);
                }
            }
            result["properties"] = properties;

            // required - normalize to array of strings
            var requiredList = new List<string>();
            if (schema.Required != null)
            {
                foreach (var r in schema.Required)
                {
                    if (!string.IsNullOrWhiteSpace(r))
                        requiredList.Add(r);
                }
            }
            result["required"] = requiredList;

            return result;
        }

        // Defensive conversion of a property definition
        private static object ConvertPropertySafe(PropertyDetails? prop)
        {
            if (prop == null)
            {
                return new Dictionary<string, object?> { ["type"] = "object" };
            }

            var dict = new Dictionary<string, object?>();

            if (!string.IsNullOrWhiteSpace(prop.Type))
            {
                dict["type"] = prop.Type;
            }

            if (!string.IsNullOrWhiteSpace(prop.Description))
            {
                dict["description"] = prop.Description;
            }

            if (prop.Enum != null && prop.Enum.Count > 0)
            {
                // Ensure we produce a string[] or list of simple values
                dict["enum"] = prop.Enum;
            }

            if (prop.Properties != null && prop.Properties.Count > 0)
            {
                var nested = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in prop.Properties)
                {
                    nested[kv.Key] = ConvertPropertySafe(kv.Value);
                }
                dict["properties"] = nested;
            }

            if (prop.Items != null)
            {
                dict["items"] = ConvertPropertySafe(prop.Items);
            }

            if (prop.Default != null)
            {
                dict["default"] = prop.Default;
            }

            // nullable may be absent on some shapes; include only when true
            if (prop.Nullable)
            {
                dict["nullable"] = true;
            }

            // If nothing meaningful was added, make it an object type fallback
            if (dict.Count == 0)
            {
                dict["type"] = "object";
            }

            return dict;
        }
    }
}