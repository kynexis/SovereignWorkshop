namespace SovereignWorkshop.Server.Models.Git;

public record GitFileStatus(string Path, string Status);

public record GitStatusResponse(List<GitFileStatus> Files);

public record GitCommitRequest(string Message, List<string> Paths);

public record GitCommitResponse(string Sha, string ShortSha);

public record GitCommitEntry(string Sha, string ShortSha, string Message, string AuthorName, string AuthorEmail, DateTimeOffset When);

public record GitLogResponse(List<GitCommitEntry> Commits);

public record GitDiffResponse(string Path, string Status, string? Original, string? Modified);

public record GitBranchEntry(string Name, bool IsCurrent, string? Upstream, string LastCommitShortSha, string LastCommitMessage, DateTimeOffset LastCommitDate, int AheadBy);

public record GitBranchesResponse(List<GitBranchEntry> Branches, string CurrentBranch);

public record GitCreateBranchRequest(string Name, string? StartPoint = null);

public record GitCheckoutRequest(string BranchName);

public record GitMergeRequest(string SourceBranch);

public record GitMergeResponse(bool Success, bool HasConflicts, string Message);

public record GitRebaseRequest(string OntoBranch);

public record GitRebaseResponse(bool Success, bool HasConflicts, string Message);

public record GitConflictEntry(string Path, string? Ours, string? Theirs, string? Base);

public record GitConflictResponse(List<GitConflictEntry> Conflicts);

public record GitConflictResolveRequest(string Path, string Resolution);

public record GitRepoState(bool IsMerging, bool IsRebasing, bool HasConflicts, string CurrentBranch);

public record GenerateCommitMessageRequest(List<string> Paths);

public record GenerateCommitMessageResponse(string Message);

public record GitRemoteInfo(string Name, string Url);

public record GitRemotesResponse(List<GitRemoteInfo> Remotes);

public record GitPushResponse(bool Success, string Message, string? Error);

public record GitPullResponse(bool Success, string Message, string? Error, int UpdatesReceived);
