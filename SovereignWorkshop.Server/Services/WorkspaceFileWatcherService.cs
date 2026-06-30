using System.IO;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using SovereignWorkshop.Server.Hubs;

namespace SovereignWorkshop.Server.Services;

public class WorkspaceFileWatcherService : IHostedService, IAsyncDisposable
{
    private readonly IConfiguration _configuration;
    private readonly IHubContext<EditorHub> _editorHub;
    private readonly ILogger<WorkspaceFileWatcherService> _logger;
    private readonly IServiceProvider _serviceProvider;

    private FileSystemWatcher? _fileSystemWatcher;
    private readonly ConcurrentDictionary<string, System.Threading.Timer> _debounceTimers = new();
    private readonly TimeSpan _debounceInterval = TimeSpan.FromMilliseconds(500);

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".sln", ".slnx",
        ".json", ".ts", ".tsx", ".js", ".jsx",
        ".css", ".scss", ".less", ".html",
        ".md", ".txt", ".rst",
        ".yaml", ".yml", ".xml",
        ".env", ".config", ".props", ".targets",
        ".sh", ".ps1", ".bat", ".cmd",
        ".editorconfig", ".gitignore", ".gitattributes", ".gitmodules",
        ".dockerignore", ".prettierrc", ".eslintrc", ".babelrc",
        ".toml", ".ini", ".cfg",
        ".graphql", ".gql",
        ".proto",
        ".sql",
        ".vue", ".svelte",
        ".py", ".rb", ".go", ".rs", ".java", ".kt", ".swift"
    };

    private static readonly string[] ExcludedDirectories =
    {
        "bin", "obj", ".git", "node_modules", ".vs", ".vscode",
        ".svelte-kit", ".next", ".nuxt", "dist", "build", "out",
        ".turbo", ".vite", ".parcel-cache"
    };

    public WorkspaceFileWatcherService(
        IConfiguration configuration,
        IHubContext<EditorHub> editorHub,
        ILogger<WorkspaceFileWatcherService> logger,
        IServiceProvider serviceProvider)
    {
        _configuration = configuration;
        _editorHub = editorHub;
        _logger = logger;
        _serviceProvider = serviceProvider;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var workspaceRoot = _configuration["WorkspaceRoot"] ?? Environment.CurrentDirectory;

        if (!Directory.Exists(workspaceRoot))
        {
            _logger.LogWarning("Workspace root does not exist: {Path}. File watcher will not start.", workspaceRoot);
            return Task.CompletedTask;
        }

        _fileSystemWatcher = new FileSystemWatcher(workspaceRoot)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName
        };

        _fileSystemWatcher.Changed += (sender, e) =>
        {
            _logger.LogInformation("[Watcher RAW] Changed: {Path}", e.FullPath);
            OnFileChanged(sender, e);
        };
        _fileSystemWatcher.Created += (sender, e) =>
        {
            _logger.LogInformation("[Watcher RAW] Created: {Path}", e.FullPath);
            OnFileChanged(sender, e);
        };
        _fileSystemWatcher.Deleted += (sender, e) =>
        {
            _logger.LogInformation("[Watcher RAW] Deleted: {Path}", e.FullPath);
            OnFileDeleted(sender, e);
        };
        _fileSystemWatcher.Renamed += (sender, e) =>
        {
            _logger.LogInformation("[Watcher RAW] Renamed: {OldPath} -> {NewPath}", e.OldFullPath, e.FullPath);
            OnFileRenamed(sender, e);
        };
        _fileSystemWatcher.Error += OnWatcherError;

        _fileSystemWatcher.EnableRaisingEvents = true;
        _logger.LogInformation("Workspace file watcher started for: {Path}", workspaceRoot);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (_fileSystemWatcher != null)
        {
            _fileSystemWatcher.EnableRaisingEvents = false;
            _fileSystemWatcher.Dispose();
        }

        foreach (var timer in _debounceTimers.Values)
        {
            timer.Dispose();
        }
        _debounceTimers.Clear();

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _fileSystemWatcher = null;
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        if (!ShouldProcess(e.FullPath, e.ChangeType))
        {
            _logger.LogDebug("[Watcher FILTERED] {Path} (type: {ChangeType})", e.FullPath, e.ChangeType);
            return;
        }

        var relativePath = GetRelativePath(e.FullPath);
        _logger.LogInformation("[Watcher] File changed (debouncing): {Path}", relativePath);
        DebounceAction(relativePath, () =>
        {
            _logger.LogInformation("[Watcher] Broadcasting FileChanged: {Path}", relativePath);
            _ = _editorHub.Clients.All.SendAsync("FileChanged", relativePath);
        });
    }

    private void OnFileDeleted(object sender, FileSystemEventArgs e)
    {
        if (!ShouldProcess(e.FullPath, e.ChangeType)) return;

        var relativePath = GetRelativePath(e.FullPath);
        DebounceAction(relativePath, () =>
        {
            _ = _editorHub.Clients.All.SendAsync("FileDeleted", relativePath);
        });
    }

    private void OnFileRenamed(object sender, RenamedEventArgs e)
    {
        if (!ShouldProcess(e.OldFullPath, WatcherChangeTypes.Renamed)) return;

        var oldRelative = GetRelativePath(e.OldFullPath);
        var newRelative = GetRelativePath(e.FullPath);
        DebounceAction(newRelative, () =>
        {
            _ = _editorHub.Clients.All.SendAsync("FileRenamed", oldRelative, newRelative);
        });
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        _logger.LogWarning(e.GetException(), "File watcher error");
    }

    private bool ShouldProcess(string fullPath, WatcherChangeTypes changeType)
    {
        if (changeType == WatcherChangeTypes.Created && IsTemporaryFile(fullPath))
        {
            _logger.LogDebug("  filtered: temp file Created");
            return false;
        }

        foreach (var excludedDir in ExcludedDirectories)
        {
            if (fullPath.Contains($"/{excludedDir}/", StringComparison.OrdinalIgnoreCase) ||
                fullPath.Contains($"\\{excludedDir}\\", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogDebug("  filtered: excluded directory {Dir}", excludedDir);
                return false;
            }
        }

        var ext = Path.GetExtension(fullPath);
        var allowed = AllowedExtensions.Contains(ext);
        if (!allowed)
        {
            _logger.LogDebug("  filtered: extension {Ext} not allowed", ext);
        }
        return allowed;
    }

    private bool IsTemporaryFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith('~') || name.EndsWith(".tmp") || name.EndsWith(".temp") ||
               name.EndsWith(".swp") || name.EndsWith(".swo");
    }

    private void DebounceAction(string path, Action action)
    {
        _debounceTimers.AddOrUpdate(
            path,
            _ => new System.Threading.Timer(
                state =>
                {
                    var act = (Action)state!;
                    act();
                    _debounceTimers.TryRemove(path, out System.Threading.Timer? _);
                },
                action, _debounceInterval, Timeout.InfiniteTimeSpan),
            (_, existingTimer) =>
            {
                existingTimer.Change(_debounceInterval, Timeout.InfiniteTimeSpan);
                return existingTimer;
            });
    }

    private string GetRelativePath(string fullPath)
    {
        var workspaceRoot = _configuration["WorkspaceRoot"] ?? Environment.CurrentDirectory;
        var relative = Path.GetRelativePath(workspaceRoot, fullPath);
        return relative.Replace('\\', '/');
    }
}
