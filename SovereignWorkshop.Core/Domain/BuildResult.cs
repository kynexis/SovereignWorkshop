using System.Text.RegularExpressions;

namespace SovereignWorkshop.Core.Domain;

public record CompilerError(
    string FilePath,
    int Line,
    int Column,
    string ErrorCode,
    string Message,
    string Severity)
{
    /// <summary>
    /// Returns the error signature stripped of file path, line, and column.
    /// Used for Levenshtein-based recursion detection so position changes don't bypass the lock.
    /// </summary>
    public string GetSignature() => $"{Severity}:{ErrorCode}:{Message}";
}

public record BuildResult(
    bool Success,
    List<CompilerError> Errors,
    List<CompilerError> Warnings,
    int DurationMs,
    string? RawOutput);

/// <summary>
/// Parses dotnet build output into structured CompilerError records.
/// </summary>
public static class CompilerOutputParser
{
    // Matches: path/to/file.cs(123,45): error CS0168: The variable 'x' is declared but never used
    // Also matches: path/to/file.cs(123,45): warning CS0168: ...
    private static readonly Regex ErrorLineRegex = new(
        @"^(.+?)\((\d+),(\d+)\):\s*(error|warning)\s+(\w+)\s*:\s*(.+)$",
        RegexOptions.Compiled | RegexOptions.Multiline);

    public static BuildResult Parse(string stdout, string stderr, int durationMs)
    {
        var errors = new List<CompilerError>();
        var warnings = new List<CompilerError>();

        string combined = (stdout ?? string.Empty) + "\n" + (stderr ?? string.Empty);

        foreach (Match match in ErrorLineRegex.Matches(combined))
        {
            var filePath = match.Groups[1].Value.Trim();
            int line = int.TryParse(match.Groups[2].Value, out var l) ? l : 0;
            int column = int.TryParse(match.Groups[3].Value, out var c) ? c : 0;
            var severity = match.Groups[4].Value.Trim();
            var errorCode = match.Groups[5].Value.Trim();
            var message = match.Groups[6].Value.Trim();

            var error = new CompilerError(filePath, line, column, errorCode, message, severity);

            if (severity.Equals("error", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(error);
            }
            else
            {
                warnings.Add(error);
            }
        }

        // Build is successful if no "error CS" lines were found
        bool success = errors.Count == 0;

        return new BuildResult(success, errors, warnings, durationMs, combined.Trim());
    }
}
