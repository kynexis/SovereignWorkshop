using System.Text.Json;
using SovereignWorkshop.Core.Models.Librarian;

namespace SovereignWorkshop.Librarian.Repositories
{
    public static class ArchivalDecisionHelpers
    {
        private static readonly JsonSerializerOptions _opts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public static string SerializeDetails(DecisionDetails details) =>
            JsonSerializer.Serialize(details, _opts);

        public static DecisionDetails? TryParseDetails(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                // Defensive: if the incoming string is itself a quoted JSON string (double-serialized),
                // unescape it first so we get the real inner JSON.
                var trimmed = json.Trim();
                if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
                {
                    // Deserialize the outer JSON string to unescape sequences like "\n" -> actual newline
                    trimmed = System.Text.Json.JsonSerializer.Deserialize<string>(trimmed) ?? string.Empty;
                }

                // Normalize excessive blank lines and whitespace: collapse runs of 3+ newlines to 2 newlines.
                // This prevents very long sequences of empty lines from propagating into stored JSON fields.
                trimmed = System.Text.RegularExpressions.Regex.Replace(trimmed, @"(\r?\n){3,}", "\n\n");

                return JsonSerializer.Deserialize<DecisionDetails>(trimmed, _opts);
            }
            catch
            {
                return null;
            }
        }
    }
}