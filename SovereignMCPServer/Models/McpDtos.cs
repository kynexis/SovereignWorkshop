using System.Text.Json.Serialization;

namespace SovereignMCPServer.Models;

// --- MAIN ---
public record ToolInfo(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("input_schema")] object? InputSchema
);

public record ToolResponse(
    [property: JsonPropertyName("result")] object? Result = null,
    [property: JsonPropertyName("error")] string? Error = null
);

public record ToolExecutionRequest(
    [property: JsonPropertyName("tool_name")] string ToolName,
    [property: JsonPropertyName("payload")] string Payload
);

// --- TOOLS ---

// read_file tool
public record ReadFileArgs(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("offset")] int Offset = 1,
    [property: JsonPropertyName("limit")] int? Limit = null
);

// edit_file tool
public record EditFileArgs(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("oldString")] string OldString,
    [property: JsonPropertyName("newString")] string NewString,
    [property: JsonPropertyName("replaceAll")] bool? ReplaceAll = false
);

// list_directory tool
public record ListDirectoryArgs(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("offset")] int Offset = 0,
    [property: JsonPropertyName("limit")] int? Limit = null
);

// grep tool
public record GrepArgs(
    [property: JsonPropertyName("pattern")] string Pattern,
    [property: JsonPropertyName("path")] string Path = "",
    [property: JsonPropertyName("include")] string? Include = null,
    [property: JsonPropertyName("limit")] int? Limit = null
);

// glob tool
public record GlobArgs(
    [property: JsonPropertyName("pattern")] string Pattern,
    [property: JsonPropertyName("path")] string Path = "",
    [property: JsonPropertyName("limit")] int? Limit = null
);

// --- RESULT DTOs ---

public record FileContentResult(
    [property: JsonPropertyName("content")] string Content,
    [property: JsonPropertyName("total_lines")] int TotalLines
);

public record EditFileResult(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("replacements")] int Replacements
);

public record DirectoryEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("is_directory")] bool IsDirectory
);

public record DirectoryContentResult(
    [property: JsonPropertyName("entries")] DirectoryEntry[] Entries,
    [property: JsonPropertyName("total")] int Total
);

// Grep results
public record GrepMatch(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("line_text")] string LineText
);

public record GrepResult(
    [property: JsonPropertyName("matches")] GrepMatch[] Matches,
    [property: JsonPropertyName("truncated")] bool Truncated
);

// Glob results
public record GlobResult(
    [property: JsonPropertyName("paths")] string[] Paths,
    [property: JsonPropertyName("truncated")] bool Truncated
);

// write_file tool
public record WriteFileArgs(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("content")] string Content
);

// Write file results
public record WriteFileResult(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("existed")] bool Existed
);
