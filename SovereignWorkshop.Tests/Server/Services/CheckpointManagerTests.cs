using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.Agentic;
using SovereignWorkshop.Tests.Fakes;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Services;

public class CheckpointManagerTests
{
    readonly Guid testBlueprintId;
    readonly ListLogger<CheckpointManager> _logger;

    public CheckpointManagerTests()
    {
        testBlueprintId = Guid.NewGuid();
        _logger = new ListLogger<CheckpointManager>();
    }

    CheckpointManager CreateManager() => new CheckpointManager(_logger);

    [Fact]
    public async Task CacheMilestoneStateAsync_ExistingFile_CachesAsModified()
    {
        using var tmpDir = new TempDirectory();
        var filePath = Path.Combine(tmpDir.DirPath, "Foo.cs");
        await File.WriteAllTextAsync(filePath, "original content");

        var manager = CreateManager();
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });

        // Attempt revert - should restore original content
        await File.WriteAllTextAsync(filePath, "modified content");
        await manager.RevertToCachedStateAsync(testBlueprintId);

        var restored = await File.ReadAllTextAsync(filePath);
        Assert.Equal("original content", restored);
    }

    [Fact]
    public async Task CacheMilestoneStateAsync_NonExistingFile_CachesAsUnchanged()
    {
        using var tmpDir = new TempDirectory();
        var filePath = Path.Combine(tmpDir.DirPath, "NewFile.cs");

        var manager = CreateManager();
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });

        // File doesn't exist, so no revert action should be taken
        await manager.RevertToCachedStateAsync(testBlueprintId);

        // File should still not exist
        Assert.False(File.Exists(filePath));
    }

    [Fact]
    public async Task RevertToCachedStateAsync_AddedFile_DeletesIt()
    {
        using var tmpDir = new TempDirectory();
        var filePath = Path.Combine(tmpDir.DirPath, "Created.cs");

        // Simulate: file was created during milestone (operation = Added)
        var manager = new CheckpointManager(_logger);
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });

        // Now simulate the file being created (it didn't exist at cache time)
        await File.WriteAllTextAsync(filePath, "newly created content");

        // Manually patch the operation to "Added" to simulate a file created during milestone
        // We need to use TrackFileLifecycle for this, but it requires the active blueprint state file.
        // Instead, let's directly test the revert logic by constructing the checkpoint manually.
        // Since we can't easily inject, we'll test via the public API:
        // Cache when file doesn't exist -> operation is Unchanged -> no revert action.
        // For Added, we need TrackFileLifecycle to set it.

        // Actually, let's test the scenario differently:
        // 1. Cache state (file doesn't exist)
        // 2. Create the file
        // 3. Track it as Added
        // 4. Revert -> should delete

        // But TrackFileLifecycle uses GetActiveBlueprintId which reads from disk.
        // Let's set up the active_blueprint_state.json file.
        var statePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
        var stateJson = $"{{\"BlueprintId\":\"{testBlueprintId}\"}}";
        await File.WriteAllTextAsync(statePath, stateJson);

        try
        {
            await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });
            await File.WriteAllTextAsync(filePath, "newly created content");
            manager.TrackFileLifecycle(filePath, FileOperation.Added, null);
            await manager.RevertToCachedStateAsync(testBlueprintId);

            Assert.False(File.Exists(filePath));
        }
        finally
        {
            if (File.Exists(statePath))
            {
                File.Delete(statePath);
            }
        }
    }

    [Fact]
    public async Task RevertToCachedStateAsync_DeletedFile_RestoresIt()
    {
        using var tmpDir = new TempDirectory();
        var filePath = Path.Combine(tmpDir.DirPath, "Existing.cs");
        var originalContent = "original content to restore";
        await File.WriteAllTextAsync(filePath, originalContent);

        var statePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
        var stateJson = $"{{\"BlueprintId\":\"{testBlueprintId}\"}}";
        await File.WriteAllTextAsync(statePath, stateJson);

        var manager = CreateManager();
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });

        // Simulate the file being deleted during milestone
        File.Delete(filePath);
        manager.TrackFileLifecycle(filePath, FileOperation.Deleted, originalContent);

        await manager.RevertToCachedStateAsync(testBlueprintId);

        Assert.True(File.Exists(filePath));
        var restored = await File.ReadAllTextAsync(filePath);
        Assert.Equal(originalContent, restored);
    }

    [Fact]
    public async Task RevertToCachedStateAsync_ModifiedFile_RestoresOriginal()
    {
        using var tmpDir = new TempDirectory();
        var filePath = Path.Combine(tmpDir.DirPath, "Modified.cs");
        var originalContent = "original content";
        await File.WriteAllTextAsync(filePath, originalContent);

        var manager = CreateManager();
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });

        // Modify the file
        await File.WriteAllTextAsync(filePath, "modified content");

        await manager.RevertToCachedStateAsync(testBlueprintId);

        var restored = await File.ReadAllTextAsync(filePath);
        Assert.Equal("original content", restored);
    }

    [Fact]
    public async Task RevertToCachedStateAsync_NoCheckpoint_LogsWarning()
    {
        var manager = CreateManager();
        var nonExistentId = Guid.NewGuid();

        await manager.RevertToCachedStateAsync(nonExistentId);

        Assert.Contains(_logger.LogEntries, e => e.Contains("no checkpoint found"));
    }

    [Fact]
    public async Task CommitMilestoneAsync_RemovesCheckpoint()
    {
        using var tmpDir = new TempDirectory();
        var filePath = Path.Combine(tmpDir.DirPath, "Foo.cs");
        await File.WriteAllTextAsync(filePath, "content");

        var manager = CreateManager();
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });

        // Before commit, revert should work
        await File.WriteAllTextAsync(filePath, "modified");
        await manager.RevertToCachedStateAsync(testBlueprintId);
        Assert.Equal("content", await File.ReadAllTextAsync(filePath));

        // Re-modify and commit
        await File.WriteAllTextAsync(filePath, "modified again");
        await manager.CommitMilestoneAsync(testBlueprintId);

        // After commit, revert should do nothing (no checkpoint)
        await manager.RevertToCachedStateAsync(testBlueprintId);
        Assert.Equal("modified again", await File.ReadAllTextAsync(filePath));
    }

    [Fact]
    public async Task CacheMilestoneStateAsync_MultipleFiles_CachesAll()
    {
        using var tmpDir = new TempDirectory();
        var file1 = Path.Combine(tmpDir.DirPath, "A.cs");
        var file2 = Path.Combine(tmpDir.DirPath, "B.cs");
        await File.WriteAllTextAsync(file1, "content A");
        await File.WriteAllTextAsync(file2, "content B");

        var manager = CreateManager();
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { file1, file2 });

        await File.WriteAllTextAsync(file1, "modified A");
        await File.WriteAllTextAsync(file2, "modified B");
        await manager.RevertToCachedStateAsync(testBlueprintId);

        Assert.Equal("content A", await File.ReadAllTextAsync(file1));
        Assert.Equal("content B", await File.ReadAllTextAsync(file2));
    }

    [Fact]
    public async Task CacheMilestoneStateAsync_NonexistentFile_NoException()
    {
        var manager = CreateManager();
        // Nonexistent file should not throw — treated as "may be created during milestone"
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { "/nonexistent/path/file.cs" });

        // Should have logged the cache debug message
        Assert.Contains(_logger.LogEntries, e => e.Contains("cached 1 file states"));
    }

    [Fact]
    public async Task TrackFileLifecycle_AddsNewFileDelta()
    {
        using var tmpDir = new TempDirectory();
        var filePath = Path.Combine(tmpDir.DirPath, "New.cs");
        await File.WriteAllTextAsync(filePath, "content");

        var statePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
        var stateJson = $"{{\"BlueprintId\":\"{testBlueprintId}\"}}";
        await File.WriteAllTextAsync(statePath, stateJson);

        var manager = CreateManager();
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });
        manager.TrackFileLifecycle(filePath, FileOperation.Modified, "tracked content");

        // Revert should still use the cached original, not the tracked content
        await File.WriteAllTextAsync(filePath, "tampered");
        await manager.RevertToCachedStateAsync(testBlueprintId);

        Assert.Equal("content", await File.ReadAllTextAsync(filePath));

        if (File.Exists(statePath))
        {
            File.Delete(statePath);
        }
    }

    [Fact]
    public async Task RedoLastDeltaAsync_NoRedoState_LogsWarning()
    {
        var manager = CreateManager();
        await manager.RedoLastDeltaAsync(Guid.NewGuid());
        Assert.Contains(_logger.LogEntries, e => e.Contains("no redo state found"));
    }

    [Fact]
    public async Task RedoLastDeltaAsync_ModifiedFile_ReappliesChanges()
    {
        using var tmpDir = new TempDirectory();
        var filePath = Path.Combine(tmpDir.DirPath, "Foo.cs");
        var originalContent = "original content";
        await File.WriteAllTextAsync(filePath, originalContent);

        var statePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
        var stateJson = $"{{\"BlueprintId\":\"{testBlueprintId}\"}}";
        await File.WriteAllTextAsync(statePath, stateJson);

        var manager = CreateManager();
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });

        // Modify the file
        await File.WriteAllTextAsync(filePath, "modified content");

        // Revert — should restore original and capture modified state for redo
        await manager.RevertToCachedStateAsync(testBlueprintId);
        Assert.Equal("original content", await File.ReadAllTextAsync(filePath));

        // Redo — should re-apply the modified content
        await manager.RedoLastDeltaAsync(testBlueprintId);
        Assert.Equal("modified content", await File.ReadAllTextAsync(filePath));

        if (File.Exists(statePath))
        {
            File.Delete(statePath);
        }
    }

    [Fact]
    public async Task RedoLastDeltaAsync_AddedFile_RecreatesIt()
    {
        using var tmpDir = new TempDirectory();
        var filePath = Path.Combine(tmpDir.DirPath, "New.cs");

        var statePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
        var stateJson = $"{{\"BlueprintId\":\"{testBlueprintId}\"}}";
        await File.WriteAllTextAsync(statePath, stateJson);

        var manager = CreateManager();
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });

        // Create the file (simulating Added during milestone)
        await File.WriteAllTextAsync(filePath, "newly created content");
        manager.TrackFileLifecycle(filePath, FileOperation.Added, null);

        // Revert — should delete the file
        await manager.RevertToCachedStateAsync(testBlueprintId);
        Assert.False(File.Exists(filePath));

        // Redo — should recreate the file
        await manager.RedoLastDeltaAsync(testBlueprintId);
        Assert.True(File.Exists(filePath));
        Assert.Equal("newly created content", await File.ReadAllTextAsync(filePath));

        if (File.Exists(statePath))
        {
            File.Delete(statePath);
        }
    }

    [Fact]
    public async Task RedoLastDeltaAsync_ClearedAfterRedo()
    {
        using var tmpDir = new TempDirectory();
        var filePath = Path.Combine(tmpDir.DirPath, "Foo.cs");
        await File.WriteAllTextAsync(filePath, "original");

        var manager = CreateManager();
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });

        await File.WriteAllTextAsync(filePath, "modified");
        await manager.RevertToCachedStateAsync(testBlueprintId);
        await manager.RedoLastDeltaAsync(testBlueprintId);

        // Second redo should be a no-op (no redo state)
        await File.WriteAllTextAsync(filePath, "tampered");
        await manager.RedoLastDeltaAsync(testBlueprintId);
        Assert.Equal("tampered", await File.ReadAllTextAsync(filePath));
    }

    [Fact]
    public async Task CommitMilestoneAsync_AlsoClearsRedoStack()
    {
        using var tmpDir = new TempDirectory();
        var filePath = Path.Combine(tmpDir.DirPath, "Foo.cs");
        await File.WriteAllTextAsync(filePath, "original");

        var manager = CreateManager();
        await manager.CacheMilestoneStateAsync(testBlueprintId, new[] { filePath });

        await File.WriteAllTextAsync(filePath, "modified");
        await manager.RevertToCachedStateAsync(testBlueprintId);
        await manager.CommitMilestoneAsync(testBlueprintId);

        // Redo should be a no-op after commit
        await manager.RedoLastDeltaAsync(testBlueprintId);
        // File was reverted, commit doesn't change files, so it stays reverted
        Assert.Equal("original", await File.ReadAllTextAsync(filePath));
    }

    /// <summary>
    /// Helper to create and clean up a temporary directory.
    /// </summary>
    class TempDirectory : IDisposable
    {
        public string DirPath { get; }
        public TempDirectory()
        {
            DirPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirPath);
        }

        public void Dispose()
        {
            try { Directory.Delete(DirPath, true); } catch { }
        }
    }
}
