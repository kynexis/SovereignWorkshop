using System.Globalization;

namespace SovereignWorkshopServer.Utils.Converters;

public class ParseClientCreatedUtcToUtc
{
    // TODO: Delete helper class and ensure explicit DateTimeKind.Utc everywhere.
    
    // Helper: parse client-provided createdUtc string into a DateTime in UTC.
    // - If value contains offset or 'Z' we respect it and convert to UTC.
    // - If value contains no offset, treat it as local time then convert to UTC.
    // - If value is null/empty or parsing fails, return DateTime.UtcNow.
    public static DateTime Parse(string? createdUtc)
    {
        if (string.IsNullOrWhiteSpace(createdUtc))
            return DateTime.UtcNow;

        try
        {
            var s = createdUtc.Trim();
            // If contains 'Z' or a timezone offset (basic check)
            if (s.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("+") || s.Contains("-"))
            {
                if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                {
                    return dto.UtcDateTime;
                }
            }

            // No explicit offset: parse as local and convert to UTC
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dtLocal))
            {
                return DateTime.SpecifyKind(dtLocal, DateTimeKind.Local).ToUniversalTime();
            }
        }
        catch
        {
            // fall back
        }

        return DateTime.UtcNow;
    }
    
}