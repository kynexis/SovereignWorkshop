using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;

namespace SovereignWorkshop.Server.Services;

public class CheckpointManager : ISessionStateTracker
{
    readonly ILogger<CheckpointManager> _logger;
    readonly ConcurrentDictionary<Guid, List<FileDelta>> _checkpoints;
    readonly ConcurrentDictionary<Guid, List<FileDelta>> _redoStack;

    public CheckpointManager(ILogger<CheckpointManager> logger)
    {
        _logger = logger;
        _checkpoints = new ConcurrentDictionary<Guid, List<FileDelta>>();
        _redoStack = new ConcurrentDictionary<Guid, List<FileDelta>>();
    }

    public async Task CacheMilestoneStateAsync(Guid blueprintId, IEnumerable<string> targetFilePaths)
    {
        var deltas = new List<FileDelta>();

        foreach (var filePath in targetFilePaths)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    var content = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
                    deltas.Add(new FileDelta
                    {
                        FilePath = filePath,
                        Operation = FileOperation.Modified,
                        OriginalContent = content
                    });
                }
                else
                {
                    // File doesn't exist yet - may be created during milestone
                    deltas.Add(new FileDelta
                    {
                        FilePath = filePath,
                        Operation = FileOperation.Unchanged,
                        OriginalContent = null
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CheckpointManager: failed to cache file {FilePath}", filePath);
            }
        }

        _checkpoints[blueprintId] = deltas;
        _logger.LogDebug("CheckpointManager: cached {Count} file states for blueprint {BlueprintId}", deltas.Count, blueprintId);
    }

    public void TrackFileLifecycle(string filePath, FileOperation operation, string? originalContent)
    {
        // Find the most recent checkpoint and update/add the file delta
        // This is called during execution to record new operations
        var activeBlueprint = GetActiveBlueprintId();
        if (activeBlueprint == null) return;

        if (!_checkpoints.TryGetValue(activeBlueprint.Value, out var deltas))
            return;

        var existing = deltas.FirstOrDefault(d => d.FilePath == filePath);
        if (existing != null)
        {
            existing.Operation = operation;
            existing.OriginalContent = operation == FileOperation.Modified ? existing.OriginalContent : originalContent;
        }
        else
        {
            deltas.Add(new FileDelta
            {
                FilePath = filePath,
                Operation = operation,
                OriginalContent = originalContent
            });
        }
    }

    public async Task RevertToCachedStateAsync(Guid blueprintId)
    {
        if (!_checkpoints.TryGetValue(blueprintId, out var deltas))
        {
            _logger.LogWarning("CheckpointManager: no checkpoint found for blueprint {BlueprintId}", blueprintId);
            return;
        }

        _logger.LogInformation("CheckpointManager: reverting {Count} file states for blueprint {BlueprintId}", deltas.Count, blueprintId);

        // Capture current file state for potential redo
        var redoDeltas = new List<FileDelta>();
        foreach (var delta in deltas)
        {
            try
            {
                if (File.Exists(delta.FilePath))
                {
                    var currentContent = await File.ReadAllTextAsync(delta.FilePath).ConfigureAwait(false);
                    redoDeltas.Add(new FileDelta
                    {
                        FilePath = delta.FilePath,
                        Operation = delta.Operation,
                        OriginalContent = currentContent
                    });
                }
                else
                {
                    redoDeltas.Add(new FileDelta
                    {
                        FilePath = delta.FilePath,
                        Operation = delta.Operation,
                        OriginalContent = null
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CheckpointManager: failed to capture redo state for {FilePath}", delta.FilePath);
            }
        }
        _redoStack[blueprintId] = redoDeltas;

        foreach (var delta in deltas)
        {
            try
            {
                switch (delta.Operation)
                {
                    case FileOperation.Added:
                        // File was newly created during milestone - delete it
                        if (File.Exists(delta.FilePath))
                        {
                            await Task.Run(() => File.Delete(delta.FilePath)).ConfigureAwait(false);
                            _logger.LogDebug("CheckpointManager: deleted added file {FilePath}", delta.FilePath);
                        }
                        break;

                    case FileOperation.Deleted:
                        // File was deleted during milestone - recreate it
                        if (!string.IsNullOrEmpty(delta.OriginalContent))
                        {
                            var dir = Path.GetDirectoryName(delta.FilePath);
                            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                            {
                                Directory.CreateDirectory(dir);
                            }
                            await File.WriteAllTextAsync(delta.FilePath, delta.OriginalContent).ConfigureAwait(false);
                            _logger.LogDebug("CheckpointManager: restored deleted file {FilePath}", delta.FilePath);
                        }
                        break;

                    case FileOperation.Modified:
                        // File was modified - restore original content
                        if (!string.IsNullOrEmpty(delta.OriginalContent))
                        {
                            await File.WriteAllTextAsync(delta.FilePath, delta.OriginalContent).ConfigureAwait(false);
                            _logger.LogDebug("CheckpointManager: reverted modified file {FilePath}", delta.FilePath);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "CheckpointManager: failed to revert file {FilePath}", delta.FilePath);
            }
        }
    }

    public Task CommitMilestoneAsync(Guid blueprintId)
    {
        _checkpoints.TryRemove(blueprintId, out _);
        _redoStack.TryRemove(blueprintId, out _);
        _logger.LogDebug("CheckpointManager: committed milestone for blueprint {BlueprintId}", blueprintId);
        return Task.CompletedTask;
    }

    public async Task RedoLastDeltaAsync(Guid blueprintId)
    {
        if (!_redoStack.TryGetValue(blueprintId, out var redoDeltas))
        {
            _logger.LogWarning("CheckpointManager: no redo state found for blueprint {BlueprintId}", blueprintId);
            return;
        }

        _logger.LogInformation("CheckpointManager: redoing {Count} file states for blueprint {BlueprintId}", redoDeltas.Count, blueprintId);

        foreach (var delta in redoDeltas)
        {
            try
            {
                if (string.IsNullOrEmpty(delta.OriginalContent))
                {
                    continue;
                }

                switch (delta.Operation)
                {
                    case FileOperation.Added:
                        // File was created during the rolled-back milestone — recreate it
                        {
                            var dir = Path.GetDirectoryName(delta.FilePath);
                            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                            {
                                Directory.CreateDirectory(dir);
                            }
                            await File.WriteAllTextAsync(delta.FilePath, delta.OriginalContent).ConfigureAwait(false);
                            _logger.LogDebug("CheckpointManager: redid added file {FilePath}", delta.FilePath);
                        }
                        break;

                    case FileOperation.Deleted:
                        // File was deleted during the rolled-back milestone — delete it again
                        if (File.Exists(delta.FilePath))
                        {
                            await Task.Run(() => File.Delete(delta.FilePath)).ConfigureAwait(false);
                            _logger.LogDebug("CheckpointManager: redid deleted file {FilePath}", delta.FilePath);
                        }
                        break;

                    case FileOperation.Modified:
                        // File was modified — re-apply the modified content
                        await File.WriteAllTextAsync(delta.FilePath, delta.OriginalContent).ConfigureAwait(false);
                        _logger.LogDebug("CheckpointManager: redid modified file {FilePath}", delta.FilePath);
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "CheckpointManager: failed to redo file {FilePath}", delta.FilePath);
            }
        }

        _redoStack.TryRemove(blueprintId, out _);
    }

    /// <summary>
    /// Gets the current active blueprint ID from disk.
    /// </summary>
    Guid? GetActiveBlueprintId()
    {
        try
        {
            var statePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
            if (File.Exists(statePath))
            {
                var json = File.ReadAllText(statePath);
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("BlueprintId", out var bpId))
                {
                    if (bpId.ValueKind == System.Text.Json.JsonValueKind.String && Guid.TryParse(bpId.GetString(), out var guid))
                    {
                        return guid;
                    }

                    if (bpId.ValueKind == System.Text.Json.JsonValueKind.Number && bpId.TryGetInt32(out var intVal))
                    {
                        // Some serializers write Guid as integer bytes - unlikely but handle gracefully
                    }
                }
            }
        }
        catch
        {
            // Ignore - best effort
        }
        return null;
    }
}
