using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json.Serialization;

namespace SovereignMCPServer.Services;

public static class JsonSchemaHelper
{
    public static Dictionary<string, object> GenerateSchema(Type argType)
    {
        var properties = new Dictionary<string, object>();
        var required = new List<string>();

        foreach (var prop in argType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            string name = GetJsonPropertyName(prop);

            var schema = BuildSchema(prop.PropertyType);

            var unwrapped = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
            var isRequired = prop.GetCustomAttribute<RequiredAttribute>() != null
                || (Nullable.GetUnderlyingType(prop.PropertyType) == null && unwrapped != typeof(string));

            if (isRequired)
            {
                required.Add(name);
            }

            properties[name] = schema;
        }

        var result = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = properties
        };

        if (required.Count > 0)
        {
            result["required"] = required;
        }

        return result;
    }

    static string GetJsonPropertyName(PropertyInfo prop)
    {
        foreach (var data in prop.GetCustomAttributesData())
        {
            if (data.AttributeType.Name == "JsonPropertyNameAttribute" && data.ConstructorArguments.Count > 0)
            {
                return data.ConstructorArguments[0].Value as string ?? prop.Name;
            }
        }
        return prop.Name;
    }

    static string MapType(Type t)
    {
        var unwrapped = Nullable.GetUnderlyingType(t) ?? t;

        if (unwrapped == typeof(string)) return "string";
        if (unwrapped == typeof(int) || unwrapped == typeof(long)
            || unwrapped == typeof(short) || unwrapped == typeof(byte)
            || unwrapped == typeof(uint) || unwrapped == typeof(ulong)
            || unwrapped == typeof(ushort) || unwrapped == typeof(sbyte)) return "integer";
        if (unwrapped == typeof(float) || unwrapped == typeof(double)
            || unwrapped == typeof(decimal)) return "number";
        if (unwrapped == typeof(bool)) return "boolean";
        return "string";
    }

    static Dictionary<string, object> BuildSchema(Type t)
    {
        if (t.IsArray || (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>)))
        {
            var elementType = t.IsArray ? t.GetElementType()! : t.GetGenericArguments()[0];
            return new Dictionary<string, object>
            {
                ["type"] = "array",
                ["items"] = new Dictionary<string, object> { ["type"] = MapType(elementType) }
            };
        }

        return new Dictionary<string, object>
        {
            ["type"] = MapType(t)
        };
    }
}
