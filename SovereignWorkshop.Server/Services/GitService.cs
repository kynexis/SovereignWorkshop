using LibGit2Sharp;
using SovereignWorkshop.Server.Models.Git;

namespace SovereignWorkshop.Server.Services;

public class GitService : IDisposable
{
    private readonly Repository _repo;
    private readonly string _workspaceRoot;
    private readonly ILogger<GitService> _logger;

    public GitService(IConfiguration configuration, ILogger<GitService> logger)
    {
        _workspaceRoot = configuration["WorkspaceRoot"] ?? Environment.CurrentDirectory;
        _logger = logger;

        if (!Directory.Exists(Path.Combine(_workspaceRoot, ".git")))
        {
            throw new InvalidOperationException($"Not a git repository: {_workspaceRoot}");
        }

        _repo = new Repository(_workspaceRoot);
    }

    public List<GitFileStatus> GetStatus()
    {
        var status = _repo.RetrieveStatus();
        var result = new List<GitFileStatus>();

        foreach (var entry in status)
        {
            var fileStatus = entry.State;

            if (fileStatus.HasFlag(FileStatus.Ignored) || fileStatus == FileStatus.Unaltered || fileStatus == FileStatus.Nonexistent)
                continue;

            var path = entry.FilePath.Replace('\\', '/');
            var statusStr = MapStatus(fileStatus);
            result.Add(new GitFileStatus(path, statusStr));
        }

        result.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    public GitCommitResponse Commit(List<string> paths, string message)
    {
        // Skip resetting the index if we are currently performing a merge, rebase, etc.
        // Resetting the index during these operations would abort them or discard staged files.
        if (_repo.Info.CurrentOperation == CurrentOperation.None)
        {
            _repo.Reset(ResetMode.Mixed);
        }

        foreach (var path in paths)
        {
            var normalizedPath = path.Replace('\\', '/');
            Commands.Stage(_repo, normalizedPath);
        }

        var sig = _repo.Config.BuildSignature(now: DateTimeOffset.UtcNow);
        var commit = _repo.Commit($"message: {message}", sig, sig);

        var shortSha = commit.Sha[..7];
        return new GitCommitResponse(commit.Sha, shortSha);
    }

    public List<GitCommitEntry> GetLog(int count = 50)
    {
        var result = new List<GitCommitEntry>();

        foreach (var commit in _repo.Commits.Take(count))
        {
            result.Add(new GitCommitEntry(
                commit.Sha,
                commit.Sha[..7],
                commit.Message.Trim(),
                commit.Author.Name,
                commit.Author.Email,
                commit.Committer.When
            ));
        }

        return result;
    }

    public GitDiffResponse? GetDiff(string path)
    {
        var normalizedPath = path.Replace('\\', '/');

        // Find the status entry for this specific path
        var allStatus = _repo.RetrieveStatus();
        var entry = allStatus.FirstOrDefault(e => e.FilePath.Replace('\\', '/') == normalizedPath);

        if (entry == null)
        {
            _logger.LogWarning("GetDiff('{Path}'): no status entry found", normalizedPath);
            return null;
        }

        var fileStatus = entry.State;
        _logger.LogDebug("GetDiff('{Path}'): FileStatus={Status}", normalizedPath, fileStatus);

        if (fileStatus == FileStatus.Nonexistent || fileStatus == FileStatus.Unaltered)
            return null;

        var statusStr = MapStatus(fileStatus);
        string? original = null;
        string? modified = null;

        // Get original from HEAD
        if (!fileStatus.HasFlag(FileStatus.NewInWorkdir) && !fileStatus.HasFlag(FileStatus.NewInIndex))
        {
            var blobTreeEntry = _repo.Head?.Tip?[normalizedPath];

            if (blobTreeEntry != null && blobTreeEntry.Target is LibGit2Sharp.Blob blob)
            {
                using var stream = blob.GetContentStream();
                using var reader = new StreamReader(stream);
                original = reader.ReadToEnd();
            }
        }

        // Get modified from working directory
        if (!fileStatus.HasFlag(FileStatus.DeletedFromWorkdir) && !fileStatus.HasFlag(FileStatus.DeletedFromIndex))
        {
            var fullPath = Path.Combine(_workspaceRoot, normalizedPath);
            if (File.Exists(fullPath))
            {
                modified = File.ReadAllText(fullPath);
            }
        }

        return new GitDiffResponse(normalizedPath, statusStr, original, modified);
    }

    private static string MapStatus(FileStatus status)
    {
        if (status.HasFlag(FileStatus.NewInWorkdir) || status.HasFlag(FileStatus.NewInIndex))
            return "added";
        if (status.HasFlag(FileStatus.ModifiedInWorkdir) || status.HasFlag(FileStatus.ModifiedInIndex))
            return "modified";
        if (status.HasFlag(FileStatus.DeletedFromWorkdir) || status.HasFlag(FileStatus.DeletedFromIndex))
            return "deleted";
        if (status.HasFlag(FileStatus.RenamedInIndex) || status.HasFlag(FileStatus.RenamedInWorkdir))
            return "renamed";
        if (status.HasFlag(FileStatus.TypeChangeInIndex) || status.HasFlag(FileStatus.TypeChangeInWorkdir))
            return "typechanged";
        if (status.HasFlag(FileStatus.Conflicted))
            return "conflicted";
        if (!status.HasFlag(FileStatus.Unaltered) && !status.HasFlag(FileStatus.Nonexistent))
            return "untracked";
        return status.ToString().ToLowerInvariant();
    }

    public List<GitBranchEntry> GetBranches()
    {
        var currentBranch = _repo.Head.FriendlyName;
        var result = new List<GitBranchEntry>();

        foreach (var branch in _repo.Branches.Where(b => b.CanonicalName.StartsWith("refs/heads/")))
        {
            if (branch.Tip == null)
                continue;

            var lastCommit = branch.Tip;
            result.Add(new GitBranchEntry(
                branch.FriendlyName,
                branch.FriendlyName == currentBranch,
                branch.TrackedBranch?.FriendlyName,
                lastCommit.Sha[..7],
                lastCommit.Message.Trim().Split('\n')[0],
                lastCommit.Committer.When
            ));
        }

        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    public bool CreateBranch(string name, string? startPoint = null)
    {
        if (_repo.Branches.Any(b => b.FriendlyName.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Branch '{name}' already exists");
        }

        var canonicalName = $"refs/heads/{name}";
        string sha;

        if (startPoint != null)
        {
            var refEntry = _repo.Refs.FirstOrDefault(r => r.CanonicalName.Equals(startPoint, StringComparison.OrdinalIgnoreCase));
            if (refEntry != null && refEntry.TargetIdentifier != null)
            {
                sha = refEntry.TargetIdentifier;
            }
            else
            {
                sha = _repo.Head.Tip!.Sha;
            }
        }
        else
        {
            sha = _repo.Head.Tip!.Sha;
        }

        _repo.Refs.Add(canonicalName, sha, $"branch: Created from {sha.Substring(0, 7)}");
        return true;
    }

    public void CheckoutBranch(string branchName)
    {
        Commands.Checkout(_repo, branchName);
    }

    public bool DeleteBranch(string branchName, bool force = false)
    {
        if (branchName.Equals(_repo.Head.FriendlyName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot delete the currently checked out branch '{branchName}'");
        }

        var branch = _repo.Branches.FirstOrDefault(b => b.FriendlyName.Equals(branchName, StringComparison.OrdinalIgnoreCase));
        if (branch == null)
        {
            throw new InvalidOperationException($"Branch '{branchName}' does not exist");
        }

        _repo.Branches.Remove(branchName);
        return true;
    }

    public GitMergeResponse Merge(string sourceBranch)
    {
        var branch = _repo.Branches.FirstOrDefault(b => b.FriendlyName.Equals(sourceBranch, StringComparison.OrdinalIgnoreCase));
        if (branch == null || branch.Tip == null)
        {
            throw new InvalidOperationException($"Branch '{sourceBranch}' does not exist");
        }

        if (branch.FriendlyName.Equals(_repo.Head.FriendlyName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot merge a branch into itself");
        }

        var sig = new Signature(
            _repo.Config.Get<string>("user.name")?.Value ?? "Unknown",
            _repo.Config.Get<string>("user.email")?.Value ?? "unknown@example.com",
            DateTimeOffset.UtcNow
        );
        var mergeOptions = new MergeOptions();

        try
        {
            var result = _repo.Merge(branch, sig, mergeOptions);

            if (result.Status.HasFlag(MergeStatus.Conflicts))
            {
                return new GitMergeResponse(false, true, "Merge has conflicts that need to be resolved");
            }

            if (result.Status.HasFlag(MergeStatus.FastForward))
            {
                return new GitMergeResponse(true, false, "Fast-forward merge completed");
            }

            if (result.Status.HasFlag(MergeStatus.UpToDate))
            {
                return new GitMergeResponse(true, false, "Already up to date");
            }

            return new GitMergeResponse(true, false, "Merge commit created successfully");
        }
        catch (CheckoutConflictException ex)
        {
            _logger.LogError(ex, "Merge blocked by dirty working directory with '{Branch}'", sourceBranch);
            throw new InvalidOperationException("Cannot merge: working directory has uncommitted changes that would be overwritten");
        }
    }

    public void MergeAbort()
    {
        if (_repo.Head.Tip != null)
        {
            _repo.Reset(ResetMode.Hard, _repo.Head.Tip);
        }
        _logger.LogInformation("Merge aborted, reset to '{Branch}'", _repo.Head.FriendlyName);
    }

    public GitRebaseResponse RebaseStart(string ontoBranch)
    {
        var onto = _repo.Branches.FirstOrDefault(b => b.FriendlyName.Equals(ontoBranch, StringComparison.OrdinalIgnoreCase));
        if (onto == null)
        {
            throw new InvalidOperationException($"Branch '{ontoBranch}' does not exist");
        }

        var currentBranch = _repo.Branches.FirstOrDefault(b => b.FriendlyName.Equals(_repo.Head.FriendlyName, StringComparison.OrdinalIgnoreCase));
        if (currentBranch == null)
        {
            throw new InvalidOperationException("Could not find current branch");
        }

        if (_repo.Head.FriendlyName.Equals(ontoBranch, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot rebase onto itself");
        }

        var identity = new Identity(
            _repo.Config.Get<string>("user.name")?.Value ?? "Unknown",
            _repo.Config.Get<string>("user.email")?.Value ?? "unknown@example.com"
        );

        try
        {
            var result = _repo.Rebase.Start(currentBranch, onto, null, identity, new RebaseOptions());

            if (result.Status.HasFlag(RebaseStatus.Conflicts))
            {
                return new GitRebaseResponse(false, true, "Rebase has conflicts that need to be resolved");
            }

            return new GitRebaseResponse(true, false, "Rebase completed successfully");
        }
        catch (CheckoutConflictException ex)
        {
            _logger.LogError(ex, "Rebase blocked by dirty working directory with '{Branch}'", ontoBranch);
            throw new InvalidOperationException("Cannot rebase: working directory has uncommitted changes that would be overwritten");
        }
    }

    public GitRebaseResponse RebaseContinue()
    {
        var identity = new Identity(
            _repo.Config.Get<string>("user.name")?.Value ?? "Unknown",
            _repo.Config.Get<string>("user.email")?.Value ?? "unknown@example.com"
        );

        try
        {
            var result = _repo.Rebase.Continue(identity, new RebaseOptions());

            if (result.Status.HasFlag(RebaseStatus.Conflicts))
            {
                return new GitRebaseResponse(false, true, "Rebase has more conflicts that need to be resolved");
            }

            return new GitRebaseResponse(true, false, "Rebase completed successfully");
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Rebase continue failed");
            throw new InvalidOperationException("Nothing to continue. Rebase may already be complete or aborted.");
        }
    }

    public void RebaseAbort()
    {
        _repo.Rebase.Abort();
        _logger.LogInformation("Rebase aborted");
    }

    public List<GitConflictEntry> GetConflicts()
    {
        var result = new List<GitConflictEntry>();

        foreach (var conflict in _repo.Index.Conflicts)
        {
            var path = (conflict.Ours?.Path ?? conflict.Theirs?.Path ?? "").Replace('\\', '/');

            string? ours = null;
            string? theirs = null;
            string? @base = null;

            if (conflict.Ours?.Id != null)
            {
                ours = ReadBlob(conflict.Ours.Id.Sha);
            }

            if (conflict.Theirs?.Id != null)
            {
                theirs = ReadBlob(conflict.Theirs.Id.Sha);
            }

            if (conflict.Ancestor?.Id != null)
            {
                @base = ReadBlob(conflict.Ancestor.Id.Sha);
            }

            result.Add(new GitConflictEntry(path, ours, theirs, @base));
        }

        return result;
    }

    public void ResolveConflict(string path, string resolution)
    {
        var normalizedPath = path.Replace('\\', '/');
        var conflict = _repo.Index.Conflicts.FirstOrDefault(c =>
            (c.Ours?.Path ?? c.Theirs?.Path ?? "").Replace('\\', '/') == normalizedPath);

        if (conflict == null)
        {
            throw new InvalidOperationException($"No conflict found for '{path}'");
        }

        IndexEntry target = resolution switch
        {
            "ours" => conflict.Ours ?? throw new InvalidOperationException("No 'ours' content for this conflict"),
            "theirs" => conflict.Theirs ?? throw new InvalidOperationException("No 'theirs' content for this conflict"),
            _ => throw new InvalidOperationException($"Invalid resolution '{resolution}'")
        };

        var fullPath = Path.Combine(_workspaceRoot, normalizedPath);

        if (target.Id != null)
        {
            var content = ReadBlob(target.Id.Sha);
            if (content != null)
            {
                File.WriteAllText(fullPath, content);
            }
        }

        _repo.Index.Add(normalizedPath);
        _repo.Index.Write();
    }

    public GitRepoState GetRepoState()
    {
        var hasConflicts = !_repo.Index.IsFullyMerged;
        var currentBranch = _repo.Head.FriendlyName;

        var isRebasing = Directory.Exists(Path.Combine(_workspaceRoot, ".git", "rebase-merge"))
            || Directory.Exists(Path.Combine(_workspaceRoot, ".git", "rebase-apply"));

        var isMerging = File.Exists(Path.Combine(_workspaceRoot, ".git", "MERGE_HEAD"))
            && !isRebasing;

        return new GitRepoState(isMerging, isRebasing, hasConflicts, currentBranch);
    }

    private string? ReadBlob(string sha)
    {
        try
        {
            var blob = _repo.Lookup<LibGit2Sharp.Blob>(sha);
            using var stream = blob.GetContentStream();
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _repo?.Dispose();
    }
}
