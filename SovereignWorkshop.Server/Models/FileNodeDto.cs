namespace SovereignWorkshop.Server.Models;

public class FileNodeDto
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty; // "file" or "folder"
    public DateTimeOffset? LastModified { get; set; }
    public long? Size { get; set; }
    public List<FileNodeDto>? Children { get; set; }
    public bool IsLoaded { get; set; }
}

public class FileContentResponse
{
    public string Content { get; set; } = string.Empty;
    public string Encoding { get; set; } = "utf-8";
    public DateTimeOffset? LastModified { get; set; }
}

public class FileContentRequest
{
    public string Path { get; set; } = string.Empty;
    public string? Content { get; set; }
}

public class CreateFileRequest
{
    public string Path { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
}

public class RenameFileRequest
{
    public string OldPath { get; set; } = string.Empty;
    public string NewPath { get; set; } = string.Empty;
}

public class SearchContentResultDto
{
    public string Path { get; set; } = string.Empty;
    public int Line { get; set; }
    public string Text { get; set; } = string.Empty;
    public int MatchIndex { get; set; }
    public int MatchLength { get; set; }
}
