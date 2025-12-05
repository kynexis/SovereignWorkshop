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
                return JsonSerializer.Deserialize<DecisionDetails>(json, _opts);
            }
            catch
            {
                return null;
            }
        }
    }
}