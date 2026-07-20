using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace SovereignMCPServer.Models;

// --- MAIN ---
public record ToolInfo(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("input_schema")] object? InputSchema,
    [property: JsonPropertyName("category")] string Category = "general",
    [property: JsonPropertyName("source_server")] string SourceServer = ""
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
    [property: JsonPropertyName("path")] [property: Required] string Path,
    [property: JsonPropertyName("offset")] [property: Required] int Offset = 1,
    [property: JsonPropertyName("limit")] long? Limit = null
);

// edit_file tool
public record EditFileArgs(
    [property: JsonPropertyName("path")] [property: Required] string Path,
    [property: JsonPropertyName("oldString")] [property: Required] string OldString,
    [property: JsonPropertyName("newString")] [property: Required] string NewString,
    [property: JsonPropertyName("replaceAll")] bool? ReplaceAll = false
);

// list_directory tool
public record ListDirectoryArgs(
    [property: JsonPropertyName("path")] [property: Required] string Path,
    [property: JsonPropertyName("offset")] [property: Required] int Offset = 0,
    [property: JsonPropertyName("limit")] int? Limit = null
);

// grep tool
public record GrepArgs(
    [property: JsonPropertyName("pattern")] [property: Required] string Pattern,
    [property: JsonPropertyName("path")] string Path = "",
    [property: JsonPropertyName("include")] string? Include = null,
    [property: JsonPropertyName("limit")] long? Limit = null
);

// glob tool
public record GlobArgs(
    [property: JsonPropertyName("pattern")] [property: Required] string Pattern,
    [property: JsonPropertyName("path")] string Path = "",
    [property: JsonPropertyName("limit")] long? Limit = null
);

// --- RESULT DTOs ---

public record FileContentResult(
    [property: JsonPropertyName("content")] string Content,
    [property: JsonPropertyName("total_lines")] int TotalLines
);

public record EditFileResult(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("startLine")] int StartLine,
    [property: JsonPropertyName("endLine")] int EndLine,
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
    [property: JsonPropertyName("path")] [property: Required] string Path,
    [property: JsonPropertyName("content")] [property: Required] string Content
);

// Write file results
public record WriteFileResult(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("existed")] bool Existed
);

// run_build tool
public record RunBuildArgs(
    [property: JsonPropertyName("project_path")] string? ProjectPath = null,
    [property: JsonPropertyName("no_restore")] bool? NoRestore = true
);

// run_build results
public record CompilerErrorResult(
    [property: JsonPropertyName("file_path")] string FilePath,
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("column")] int Column,
    [property: JsonPropertyName("error_code")] string ErrorCode,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("severity")] string Severity
);

public record BuildResultDto(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("errors")] CompilerErrorResult[] Errors,
    [property: JsonPropertyName("warnings")] CompilerErrorResult[] Warnings,
    [property: JsonPropertyName("duration_ms")] int DurationMs
);

// git_diff tool
public record GitDiffArgs(
    [property: JsonPropertyName("files")] string[]? Files = null
);

public record GitDiffResultDto(
    [property: JsonPropertyName("diff")] string Diff,
    [property: JsonPropertyName("files")] int Files,
    [property: JsonPropertyName("untracked_files")] int UntrackedFiles,
    [property: JsonPropertyName("duration_ms")] int DurationMs
);

// --- Task tools ---

public record ListTasksArgs(
    [property: JsonPropertyName("project")] string? Project = null,
    [property: JsonPropertyName("status")] string? Status = null,
    [property: JsonPropertyName("include_abandoned")] bool? IncludeAbandoned = false
);

public record GetTaskArgs(
    [property: JsonPropertyName("id")] [property: Required] string Id
);

public record CreateTaskArgs(
    [property: JsonPropertyName("title")] [property: Required] string Title,
    [property: JsonPropertyName("project")] string? Project = null,
    [property: JsonPropertyName("description")] string? Description = null,
    [property: JsonPropertyName("status")] string? Status = null,
    [property: JsonPropertyName("priority")] string? Priority = null,
    [property: JsonPropertyName("labels")] string[]? Labels = null,
    [property: JsonPropertyName("assignee")] string? Assignee = null
);

public record UpdateTaskArgs(
    [property: JsonPropertyName("id")] [property: Required] string Id,
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("description")] string? Description = null,
    [property: JsonPropertyName("status")] string? Status = null,
    [property: JsonPropertyName("priority")] string? Priority = null,
    [property: JsonPropertyName("labels")] string[]? Labels = null,
    [property: JsonPropertyName("assignee")] string? Assignee = null,
    [property: JsonPropertyName("project")] string? Project = null
);

public record TaskResult(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("projectName")] string? Project,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("priority")] string Priority,
    [property: JsonPropertyName("labels")] string[]? Labels,
    [property: JsonPropertyName("assignee")] string? Assignee,
    [property: JsonPropertyName("order")] int Order,
    [property: JsonPropertyName("createdUtc")] string CreatedUtc,
    [property: JsonPropertyName("updatedUtc")] string? UpdatedUtc
);
