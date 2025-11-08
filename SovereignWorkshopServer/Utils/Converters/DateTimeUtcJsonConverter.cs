using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SovereignWorkshopServer.Utils.Converters;

public class DateTimeUtcJsonConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        // Let default parsing handle offsets; if no offset, assume UTC
        var s = reader.GetString() ?? string.Empty;
        if (DateTimeOffset.TryParse(s, out var dto))
            return dto.UtcDateTime;
        if (DateTime.TryParse(s, out var dt))
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        return DateTime.UtcNow;
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        // Always write in UTC with 'Z'
        var utc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
        writer.WriteStringValue(utc.ToString("o")); // "o" format emits offset; for Utc it includes Z
    }
}