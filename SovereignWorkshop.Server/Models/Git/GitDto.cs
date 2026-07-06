namespace SovereignWorkshop.Server.Models.Git;

public record GitFileStatus(string Path, string Status);

public record GitStatusResponse(List<GitFileStatus> Files);

public record GitCommitRequest(string Message, List<string> Paths);

public record GitCommitResponse(string Sha, string ShortSha);

public record GitCommitEntry(string Sha, string ShortSha, string Message, string AuthorName, string AuthorEmail, DateTimeOffset When);

public record GitLogResponse(List<GitCommitEntry> Commits);

public record GitDiffResponse(string Path, string Status, string? Original, string? Modified);
