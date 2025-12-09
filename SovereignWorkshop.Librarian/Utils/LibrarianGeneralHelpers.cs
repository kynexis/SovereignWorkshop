namespace SovereignWorkshop.Librarian.Utils;

public class LibrarianGeneralHelpers
{
    // Helper: returns true when a decision string should be considered final (i.e. no further LLM processing needed)
    public static bool IsFinalDecision(string? decision)
    {
        if (string.IsNullOrWhiteSpace(decision)) return false;
        return decision.Trim().ToLowerInvariant() switch
        {
            "accept" => true,
            "reject" => true,
            "merge" => true,
            "append" => true,
            // add other final states if you have them
            _ => false
        };
    }
    
    // Helper: create a deterministic GUID from a string input (use SHA256 and first 16 bytes).
    // This makes Chunk.Id stable for the same canonical text, improving idempotency across re-sends.
    public static Guid CreateDeterministicGuid(string input)
    {
        if (string.IsNullOrEmpty(input)) return Guid.NewGuid();
        var bytes = System.Text.Encoding.UTF8.GetBytes(input);
        using var sha = System.Security.Cryptography.SHA256.Create();
        var hash = sha.ComputeHash(bytes);
        // take first 16 bytes of hash to construct a GUID
        var guidBytes = new byte[16];
        Array.Copy(hash, 0, guidBytes, 0, 16);
        return new Guid(guidBytes);
    }
    // Helper: create a deterministic SHA256 hash string from input.
    // Used for the SourceHash field for integrity checking.
    public static string CreateSha256HashString(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var bytes = System.Text.Encoding.UTF8.GetBytes(input);
        using var sha = System.Security.Cryptography.SHA256.Create();
        var hashBytes = sha.ComputeHash(bytes);
        return BitConverter.ToString(hashBytes).Replace("-", string.Empty).ToLowerInvariant();
    }
}