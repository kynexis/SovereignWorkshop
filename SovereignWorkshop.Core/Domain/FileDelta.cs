namespace SovereignWorkshop.Core.Domain;

public enum FileOperation
{
    Unchanged,
    Modified,
    Added,
    Deleted
}

public class FileDelta
{
    public string FilePath { get; set; } = string.Empty;
    public FileOperation Operation { get; set; } = FileOperation.Unchanged;
    public string? OriginalContent { get; set; }
}

public interface ISessionStateTracker
{
    Task CacheMilestoneStateAsync(Guid blueprintId, IEnumerable<string> targetFilePaths);

    void TrackFileLifecycle(string filePath, FileOperation operation, string? originalContent);

    Task RevertToCachedStateAsync(Guid blueprintId);

    Task RedoLastDeltaAsync(Guid blueprintId);

    Task CommitMilestoneAsync(Guid blueprintId);
}
