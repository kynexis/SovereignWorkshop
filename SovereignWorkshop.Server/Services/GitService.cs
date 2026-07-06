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
        _repo.Reset(ResetMode.Mixed);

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

    public void Dispose()
    {
        _repo?.Dispose();
    }
}
