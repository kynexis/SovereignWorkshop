using System.IO;
using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Services;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/v1/files")]
public class FilesController : ControllerBase
{
    private readonly string _workspaceRoot;
    private readonly ILogger<FilesController> _logger;
    private readonly WorkspaceFileWatcherService? _watcher;

    private static readonly HashSet<string> HiddenNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".vs", ".vscode",
        "package-lock.json", "yarn.lock", "pnpm-lock.yaml",
        ".DS_Store", "Thumbs.db"
    };

    private static readonly HashSet<string> HiddenPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lock", ".suo", ".user"
    };

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".svg",
        ".dll", ".exe", ".so", ".dylib", ".pdb",
        ".zip", ".tar", ".gz", ".7z", ".rar", ".bz2", ".xz",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx",
        ".mp3", ".mp4", ".wav", ".avi", ".mov", ".wmv", ".flac", ".ogg",
        ".ttf", ".woff", ".woff2", ".eot",
        ".pfx", ".p12", ".cer", ".key", ".pem", ".crt",
        ".db", ".sqlite", ".sqlite3",
        ".ico", ".cur", ".ani",
        ".cache", ".tmp", ".temp", ".swp", ".swo"
    };

    private const long MaxReadFileSize = 2 * 1024 * 1024; // 2 MB
    private const long MaxWriteFileSize = 5 * 1024 * 1024; // 5 MB

    public FilesController(IConfiguration configuration, ILogger<FilesController> logger, WorkspaceFileWatcherService? watcher = null)
    {
        _workspaceRoot = configuration["WorkspaceRoot"] ?? Environment.CurrentDirectory;
        _logger = logger;
        _watcher = watcher;
    }

    [HttpGet("tree")]
    public IActionResult GetTree([FromQuery] string? path = null, [FromQuery] bool excludeHidden = true)
    {
        try
        {
            var targetPath = ResolveAndValidatePath(path);
            if (!Directory.Exists(targetPath))
            {
                return NotFound(new { error = $"Directory not found: {targetPath}" });
            }

            var nodes = new List<FileNodeDto>();

            try
            {
                foreach (var dirInfo in Directory.EnumerateDirectories(targetPath))
                {
                    var dirName = Path.GetFileName(dirInfo);
                    if (excludeHidden && IsHidden(dirName, false)) continue;

                    var relativePath = GetRelativePath(dirInfo);
                    var lastWrite = System.IO.File.GetLastWriteTimeUtc(dirInfo);

                    nodes.Add(new FileNodeDto
                    {
                        Name = dirName,
                        Path = relativePath,
                        Kind = "folder",
                        LastModified = lastWrite
                    });
                }

                foreach (var fileInfo in Directory.EnumerateFiles(targetPath))
                {
                    var fileName = Path.GetFileName(fileInfo);
                    if (excludeHidden && IsHidden(fileName, true)) continue;

                    var relativePath = GetRelativePath(fileInfo);
                    var fi = new FileInfo(fileInfo);

                    nodes.Add(new FileNodeDto
                    {
                        Name = fileName,
                        Path = relativePath,
                        Kind = "file",
                        LastModified = fi.LastWriteTimeUtc,
                        Size = fi.Length
                    });
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied to directory: {Path}", targetPath);
            }

            nodes.Sort((a, b) =>
            {
                // Folders first, then files, alphabetical within each group
                if (a.Kind != b.Kind) return a.Kind == "folder" ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            return Ok(nodes);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing directory: {Path}", path);
            return StatusCode(500, new { error = "Failed to list directory" });
        }
    }

    [HttpGet("content")]
    public IActionResult GetContent([FromQuery] string path)
    {
        try
        {
            var fullPath = ResolveAndValidatePath(path);
            if (!System.IO.File.Exists(fullPath))
            {
                return NotFound(new { error = $"File not found: {fullPath}" });
            }

            var ext = Path.GetExtension(fullPath).ToLowerInvariant();

            if (BinaryExtensions.Contains(ext))
            {
                return StatusCode(415, new { error = $"Binary files are not supported: {ext}" });
            }

            var fileInfo = new FileInfo(fullPath);
            if (fileInfo.Length > MaxReadFileSize)
            {
                return BadRequest(new { error = $"File too large ({fileInfo.Length} bytes). Maximum is {MaxReadFileSize} bytes." });
            }

            var content = System.IO.File.ReadAllText(fullPath);

            return Ok(new FileContentResponse
            {
                Content = content,
                Encoding = "utf-8",
                LastModified = fileInfo.LastWriteTimeUtc
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied to file: {Path}", path);
            return StatusCode(403, new { error = "Access denied" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading file: {Path}", path);
            return StatusCode(500, new { error = "Failed to read file" });
        }
    }

    [HttpPut("content")]
    public async Task<IActionResult> PutContent([FromBody] FileContentRequest request)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.Path))
            {
                return BadRequest(new { error = "File path is required" });
            }

            var fullPath = ResolveAndValidatePath(request.Path);
            var ext = Path.GetExtension(fullPath).ToLowerInvariant();

            if (BinaryExtensions.Contains(ext))
            {
                return StatusCode(415, new { error = $"Binary files are not supported: {ext}" });
            }

            var content = request.Content ?? string.Empty;
            if (content.Length > MaxWriteFileSize)
            {
                return BadRequest(new { error = $"File too large ({content.Length} bytes). Maximum is {MaxWriteFileSize} bytes." });
            }

            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            _watcher?.SuppressPath(fullPath, TimeSpan.FromSeconds(2));
            await System.IO.File.WriteAllTextAsync(fullPath, content, System.Text.Encoding.UTF8);

            var fileInfo = new FileInfo(fullPath);
            return Ok(new FileContentResponse
            {
                Content = content,
                Encoding = "utf-8",
                LastModified = fileInfo.LastWriteTimeUtc
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied to file: {Path}", request?.Path);
            return StatusCode(403, new { error = "Access denied" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error writing file: {Path}", request?.Path);
            return StatusCode(500, new { error = "Failed to write file" });
        }
    }

    [HttpPost]
    public IActionResult Create([FromBody] CreateFileRequest request)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.Path))
            {
                return BadRequest(new { error = "Path is required" });
            }

            var kind = request.Kind?.ToLowerInvariant();
            if (kind != "file" && kind != "folder")
            {
                return BadRequest(new { error = "Kind must be 'file' or 'folder'" });
            }

            var fullPath = ResolveAndValidatePath(request.Path);
            var name = Path.GetFileName(fullPath);
            if (string.IsNullOrWhiteSpace(name))
            {
                return BadRequest(new { error = "Invalid file/folder name" });
            }

            if (kind == "folder")
            {
                if (Directory.Exists(fullPath))
                {
                    return Conflict(new { error = $"Folder already exists: {name}" });
                }
                Directory.CreateDirectory(fullPath);

                var relativePath = GetRelativePath(fullPath);
                return Ok(new FileNodeDto
                {
                    Name = name,
                    Path = relativePath,
                    Kind = "folder",
                    LastModified = System.IO.File.GetLastWriteTimeUtc(fullPath),
                });
            }

            if (System.IO.File.Exists(fullPath))
            {
                return Conflict(new { error = $"File already exists: {name}" });
            }

            var ext = Path.GetExtension(fullPath).ToLowerInvariant();
            if (BinaryExtensions.Contains(ext))
            {
                return StatusCode(415, new { error = $"Binary files are not supported: {ext}" });
            }

            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            _watcher?.SuppressPath(fullPath, TimeSpan.FromSeconds(2));
            System.IO.File.WriteAllText(fullPath, string.Empty, System.Text.Encoding.UTF8);

            var fileInfo = new FileInfo(fullPath);
            var fileRelativePath = GetRelativePath(fullPath);
            return Ok(new FileNodeDto
            {
                Name = name,
                Path = fileRelativePath,
                Kind = "file",
                LastModified = fileInfo.LastWriteTimeUtc,
                Size = fileInfo.Length,
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied creating: {Path}", request?.Path);
            return StatusCode(403, new { error = "Access denied" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating file/folder: {Path}", request?.Path);
            return StatusCode(500, new { error = "Failed to create" });
        }
    }

    [HttpDelete]
    public IActionResult Delete([FromQuery] string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return BadRequest(new { error = "Path is required" });
            }

            var fullPath = ResolveAndValidatePath(path);

            if (System.IO.File.Exists(fullPath))
            {
                _watcher?.SuppressPath(fullPath, TimeSpan.FromSeconds(2));
                System.IO.File.Delete(fullPath);
                return Ok(new { success = true });
            }

            if (Directory.Exists(fullPath))
            {
                var dir = new DirectoryInfo(fullPath);
                foreach (var subDir in dir.EnumerateDirectories("*", SearchOption.AllDirectories))
                {
                    subDir.Attributes &= ~FileAttributes.ReadOnly;
                }
                foreach (var file in dir.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    _watcher?.SuppressPath(file.FullName, TimeSpan.FromSeconds(2));
                    file.Attributes &= ~FileAttributes.ReadOnly;
                }
                Directory.Delete(fullPath, true);
                return Ok(new { success = true });
            }

            return NotFound(new { error = $"Path not found: {path}" });
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied deleting: {Path}", path);
            return StatusCode(403, new { error = "Access denied" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting: {Path}", path);
            return StatusCode(500, new { error = "Failed to delete" });
        }
    }

    [HttpPost("rename")]
    public IActionResult Rename([FromBody] RenameFileRequest request)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.OldPath) || string.IsNullOrWhiteSpace(request.NewPath))
            {
                return BadRequest(new { error = "OldPath and NewPath are required" });
            }

            var oldFullPath = ResolveAndValidatePath(request.OldPath);
            var newFullPath = ResolveAndValidatePath(request.NewPath);

            if (!System.IO.File.Exists(oldFullPath) && !Directory.Exists(oldFullPath))
            {
                return NotFound(new { error = $"Path not found: {request.OldPath}" });
            }

            if (System.IO.File.Exists(newFullPath) || Directory.Exists(newFullPath))
            {
                return Conflict(new { error = $"Path already exists: {request.NewPath}" });
            }

            var newDirectory = Path.GetDirectoryName(newFullPath);
            if (!string.IsNullOrEmpty(newDirectory) && !Directory.Exists(newDirectory))
            {
                Directory.CreateDirectory(newDirectory);
            }

            _watcher?.SuppressPath(oldFullPath, TimeSpan.FromSeconds(2));
            _watcher?.SuppressPath(newFullPath, TimeSpan.FromSeconds(2));

            if (System.IO.File.Exists(oldFullPath))
            {
                System.IO.File.Move(oldFullPath, newFullPath);
            }
            else
            {
                System.IO.Directory.Move(oldFullPath, newFullPath);
            }

            return Ok(new { success = true });
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied renaming: {OldPath} -> {NewPath}", request?.OldPath, request?.NewPath);
            return StatusCode(403, new { error = "Access denied" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error renaming: {OldPath} -> {NewPath}", request?.OldPath, request?.NewPath);
            return StatusCode(500, new { error = "Failed to rename" });
        }
    }

    [HttpGet("search")]
    public IActionResult Search([FromQuery] string query, [FromQuery] bool excludeHidden = true)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return Ok(Array.Empty<FileNodeDto>());
            }

            var targetPath = _workspaceRoot;
            if (!Directory.Exists(targetPath))
            {
                return NotFound(new { error = $"Directory not found: {targetPath}" });
            }

            var results = new List<FileNodeDto>();
            const int maxResults = 500;
            var queryLower = query.ToLowerInvariant();

            try
            {
                foreach (var dirInfo in Directory.EnumerateDirectories(targetPath, "*", SearchOption.AllDirectories))
                {
                    if (results.Count >= maxResults) break;

                    var dirName = Path.GetFileName(dirInfo);
                    if (string.IsNullOrEmpty(dirName)) continue;
                    if (excludeHidden && IsHidden(dirName, false)) continue;

                    if (dirName.ToLowerInvariant().Contains(queryLower))
                    {
                        var relativePath = GetRelativePath(dirInfo);
                        var lastWrite = System.IO.File.GetLastWriteTimeUtc(dirInfo);
                        results.Add(new FileNodeDto
                        {
                            Name = dirName,
                            Path = relativePath,
                            Kind = "folder",
                            LastModified = lastWrite
                        });
                    }
                }

                foreach (var fileInfo in Directory.EnumerateFiles(targetPath, "*", SearchOption.AllDirectories))
                {
                    if (results.Count >= maxResults) break;

                    var fileName = Path.GetFileName(fileInfo);
                    if (string.IsNullOrEmpty(fileName)) continue;
                    if (excludeHidden && IsHidden(fileName, true)) continue;

                    var ext = Path.GetExtension(fileInfo).ToLowerInvariant();
                    if (BinaryExtensions.Contains(ext)) continue;

                    if (fileName.ToLowerInvariant().Contains(queryLower))
                    {
                        var relativePath = GetRelativePath(fileInfo);
                        var fi = new FileInfo(fileInfo);
                        results.Add(new FileNodeDto
                        {
                            Name = fileName,
                            Path = relativePath,
                            Kind = "file",
                            LastModified = fi.LastWriteTimeUtc,
                            Size = fi.Length
                        });
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied during search: {Query}", query);
            }

            results.Sort((a, b) =>
            {
                if (a.Kind != b.Kind) return a.Kind == "folder" ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            return Ok(results);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching files: {Query}", query);
            return StatusCode(500, new { error = "Failed to search files" });
        }
    }

    [HttpGet("workspace")]
    public IActionResult GetWorkspaceRoot()
    {
        return Ok(new { workspaceRoot = _workspaceRoot });
    }

    private string ResolveAndValidatePath(string? requestedPath)
    {
        var targetPath = string.IsNullOrWhiteSpace(requestedPath)
            ? _workspaceRoot
            : Path.Combine(_workspaceRoot, requestedPath.TrimStart('/', '\\'));

        targetPath = Path.GetFullPath(targetPath);

        if (!targetPath.StartsWith(_workspaceRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Path traversal detected");
        }

        return targetPath;
    }

    private string GetRelativePath(string fullPath)
    {
        var relative = Path.GetRelativePath(_workspaceRoot, fullPath);
        return relative.Replace('\\', '/');
    }

    private bool IsHidden(string name, bool isFile)
    {
        if (HiddenNames.Contains(name)) return true;

        var ext = Path.GetExtension(name);
        foreach (var prefix in HiddenPrefixes)
        {
            if (ext.Equals(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }
}
