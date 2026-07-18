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
        ".git", "node_modules", "bin", "obj", ".vs", ".vscode", ".idea", "dist",
        "package-lock.json", "yarn.lock", "pnpm-lock.yaml",
        ".DS_Store", "Thumbs.db"
    };

    private static readonly HashSet<string> HiddenPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lock", ".suo", ".user", ".bin"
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

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".ts", ".tsx", ".js", ".jsx", ".py", ".rb", ".go", ".rs",
        ".java", ".kt", ".swift", ".vue", ".svelte", ".html", ".css",
        ".scss", ".less", ".sql", ".graphql", ".gql", ".proto", ".sh",
        ".ps1", ".bat", ".cmd", ".r", ".m", ".pl", ".php",
        ".h", ".hpp", ".cpp", ".cc", ".cxx",
    };

    /// <summary>
    /// Score a file/folder match for relevance. Higher is better.
    /// Components (all multiplied by 1000 for integer arithmetic):
    ///   - Match quality: exact=4, starts-with (case-sensitive)=3, starts-with (case-insensitive)=2, contains=1
    ///   - Extension bonus: code file = +0.5, doc = +0.2, other = 0
    ///   - Length penalty: shorter name = higher score (divided by name length + 1)
    /// </summary>
    private static double CalculateRelevanceScore(string name, string query, bool isFile)
    {
        var nameLower = name.ToLowerInvariant();
        var queryLower = query.ToLowerInvariant();

        // Match quality
        double matchScore = name.Equals(query, StringComparison.OrdinalIgnoreCase)
            ? 4.0
            : name.StartsWith(query, StringComparison.Ordinal)
                ? 3.0
                : nameLower.StartsWith(queryLower)
                    ? 2.0
                    : 1.0;

        // Extension bonus
        double extBonus = 0;
        if (isFile)
        {
            var ext = Path.GetExtension(name).ToLowerInvariant();
            extBonus = CodeExtensions.Contains(ext) ? 0.5 : 0.2;
        }

        // Length penalty (shorter is better)
        var lengthPenalty = 1.0 / (name.Length + 1);

        return (matchScore + extBonus) * (1.0 + lengthPenalty);
    }

    private const long MaxReadFileSize = 2 * 1024 * 1024; // 2 MB
    private const long MaxWriteFileSize = 5 * 1024 * 1024; // 5 MB

    public FilesController(IConfiguration configuration, ILogger<FilesController> logger, WorkspaceFileWatcherService? watcher = null)
    {
        _workspaceRoot = configuration["WorkspaceRoot"] ?? Environment.CurrentDirectory;
        _logger = logger;
        _watcher = watcher;
    }

    [HttpGet("tree")]
    public IActionResult GetTree([FromQuery] string? path = null, [FromQuery] bool excludeHidden = true, [FromQuery] bool deep = false)
    {
        try
        {
            var targetPath = ResolveAndValidatePath(path);
            if (!Directory.Exists(targetPath))
            {
                return NotFound(new { error = $"Directory not found: {targetPath}" });
            }

            if (deep)
            {
                var deepNodes = BuildDeepTree(targetPath, excludeHidden);
                return Ok(deepNodes);
            }

            var shallowNodes = new List<FileNodeDto>();

            try
            {
                foreach (var dirInfo in Directory.EnumerateDirectories(targetPath))
                {
                    var dirName = Path.GetFileName(dirInfo);
                    if (excludeHidden && IsHidden(dirName, false)) continue;

                    var relativePath = GetRelativePath(dirInfo);
                    var lastWrite = System.IO.File.GetLastWriteTimeUtc(dirInfo);

                    shallowNodes.Add(new FileNodeDto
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

                    shallowNodes.Add(new FileNodeDto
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

            shallowNodes.Sort((a, b) =>
            {
                // Folders first, then files, alphabetical within each group
                if (a.Kind != b.Kind) return a.Kind == "folder" ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            return Ok(shallowNodes);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing directory: {Path}", path);
            return StatusCode(500, new { error = "Failed to list directory" });
        }
    }

    private List<FileNodeDto> BuildDeepTree(string dirPath, bool excludeHidden)
    {
        var nodes = new List<FileNodeDto>();

        try
        {
            foreach (var dirInfo in Directory.EnumerateDirectories(dirPath))
            {
                var dirName = Path.GetFileName(dirInfo);
                if (string.IsNullOrEmpty(dirName)) continue;
                var isHidden = IsHidden(dirName, false);
                if (excludeHidden && isHidden) continue;

                var relativePath = GetRelativePath(dirInfo);
                var lastWrite = System.IO.File.GetLastWriteTimeUtc(dirInfo);

                var folderNode = new FileNodeDto
                {
                    Name = dirName,
                    Path = relativePath,
                    Kind = "folder",
                    LastModified = lastWrite,
                    IsLoaded = !isHidden
                };

                // Only deep-load non-hidden directories. Hidden dirs stay shallow (lazy-loaded on expand).
                if (!isHidden)
                {
                    folderNode.Children = BuildDeepTree(dirInfo, excludeHidden);
                }

                nodes.Add(folderNode);
            }

            foreach (var fileInfo in Directory.EnumerateFiles(dirPath))
            {
                var fileName = Path.GetFileName(fileInfo);
                if (string.IsNullOrEmpty(fileName)) continue;
                if (excludeHidden && IsHidden(fileName, true)) continue;

                var ext = Path.GetExtension(fileName).ToLowerInvariant();
                if (BinaryExtensions.Contains(ext)) continue;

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
            _logger.LogWarning(ex, "Access denied to directory: {Path}", dirPath);
        }

        nodes.Sort((a, b) =>
        {
            if (a.Kind != b.Kind) return a.Kind == "folder" ? -1 : 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        return nodes;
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

            var results = new List<(FileNodeDto Node, double Score)>();
            var queryLower = query.ToLowerInvariant();

            try
            {
                var dirsToSearch = new Stack<string>(new[] { targetPath });

                while (dirsToSearch.Count > 0)
                {
                    var dir = dirsToSearch.Pop();

                    try
                    {
                        foreach (var subDir in Directory.EnumerateDirectories(dir))
                        {
                            var subDirName = Path.GetFileName(subDir);
                            if (string.IsNullOrEmpty(subDirName)) continue;
                            if (excludeHidden && IsHidden(subDirName, false)) continue;

                            if (subDirName.ToLowerInvariant().Contains(queryLower))
                            {
                                var relativePath = GetRelativePath(subDir);
                                var lastWrite = System.IO.File.GetLastWriteTimeUtc(subDir);
                                var score = CalculateRelevanceScore(subDirName, query, false);
                                results.Add((new FileNodeDto
                                {
                                    Name = subDirName,
                                    Path = relativePath,
                                    Kind = "folder",
                                    LastModified = lastWrite
                                }, score));
                            }
                            dirsToSearch.Push(subDir);
                        }
                    }
                    catch (UnauthorizedAccessException) { }

                    try
                    {
                        foreach (var filePath in Directory.EnumerateFiles(dir))
                        {
                            var fileName = Path.GetFileName(filePath);
                            if (string.IsNullOrEmpty(fileName)) continue;
                            if (excludeHidden && IsHidden(fileName, true)) continue;

                            var ext = Path.GetExtension(filePath).ToLowerInvariant();
                            if (BinaryExtensions.Contains(ext)) continue;

                            if (fileName.ToLowerInvariant().Contains(queryLower))
                            {
                                var relativePath = GetRelativePath(filePath);
                                var fi = new FileInfo(filePath);
                                var score = CalculateRelevanceScore(fileName, query, true);
                                results.Add((new FileNodeDto
                                {
                                    Name = fileName,
                                    Path = relativePath,
                                    Kind = "file",
                                    LastModified = fi.LastWriteTimeUtc,
                                    Size = fi.Length
                                }, score));
                            }
                        }
                    }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is not UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Error during search: {Query}", query);
            }

            var sorted = results.OrderByDescending(x => x.Score)
                .ThenBy(x => x.Node.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Node)
                .ToList();

            const int maxResults = 500;
            if (sorted.Count > maxResults)
            {
                sorted = sorted.Take(maxResults).ToList();
            }

            return Ok(sorted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching files: {Query}", query);
            return StatusCode(500, new { error = "Failed to search files" });
        }
    }

    [HttpGet("search-content")]
    public IActionResult SearchContent(
        [FromQuery] string query,
        [FromQuery] bool regex = false,
        [FromQuery] bool caseSensitive = false,
        [FromQuery] bool wholeWord = false,
        [FromQuery] string? filePattern = null,
        [FromQuery] bool excludeHidden = true,
        [FromQuery] string? scopePath = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return Ok(new { results = Array.Empty<SearchContentResultDto>(), elapsedMs = 0 });
            }

            var targetPath = string.IsNullOrWhiteSpace(scopePath)
                ? _workspaceRoot
                : ResolveAndValidatePath(scopePath);

            if (!Directory.Exists(targetPath))
            {
                return NotFound(new { error = $"Directory not found: {targetPath}" });
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var results = new List<(SearchContentResultDto Result, double Score)>();

            Regex? compiledRegex = null;
            if (regex)
            {
                try
                {
                    var options = caseSensitive
                        ? RegexOptions.None
                        : RegexOptions.IgnoreCase;
                    compiledRegex = new Regex(query, options, TimeSpan.FromSeconds(2));
                }
                catch (Exception ex)
                {
                    return BadRequest(new { error = $"Invalid regex: {ex.Message}" });
                }
            }

            try
            {
                var dirsToSearch = new Stack<string>(new[] { targetPath });

                while (dirsToSearch.Count > 0)
                {
                    var dir = dirsToSearch.Pop();

                    try
                    {
                        foreach (var subDir in Directory.EnumerateDirectories(dir))
                        {
                            var subDirName = Path.GetFileName(subDir);
                            if (excludeHidden && IsHidden(subDirName, false)) continue;
                            dirsToSearch.Push(subDir);
                        }
                    }
                    catch (UnauthorizedAccessException) { }

                    try
                    {
                        foreach (var filePath in Directory.EnumerateFiles(dir))
                        {
                            var fileName = Path.GetFileName(filePath);
                            if (excludeHidden && IsHidden(fileName, true)) continue;

                            var ext = Path.GetExtension(filePath).ToLowerInvariant();
                            if (BinaryExtensions.Contains(ext)) continue;

                            if (!string.IsNullOrWhiteSpace(filePattern))
                            {
                                if (!MatchFilePattern(fileName, filePattern)) continue;
                            }

                            // Calculate file-level relevance bonus
                            var fileRelevance = CalculateContentFileRelevance(fileName, query, caseSensitive);

                            try
                            {
                                int lineNumber = 0;
                                foreach (var line in System.IO.File.ReadLines(filePath))
                                {
                                    lineNumber++;

                                    int matchIdx = -1;
                                    int matchLen = 0;

                                    if (compiledRegex != null)
                                    {
                                        var m = compiledRegex.Match(line);
                                        if (m.Success)
                                        {
                                            if (wholeWord && !IsWholeWordMatch(line, m.Index, m.Length)) continue;
                                            matchIdx = m.Index;
                                            matchLen = m.Length;
                                        }
                                    }
                                    else if (wholeWord)
                                    {
                                        var searchStr = caseSensitive ? line : line.ToLowerInvariant();
                                        var searchQuery = caseSensitive ? query : query.ToLowerInvariant();
                                        var idx = searchStr.IndexOf(searchQuery, StringComparison.Ordinal);
                                        if (idx >= 0 && IsWholeWordMatch(line, idx, query.Length))
                                        {
                                            matchIdx = idx;
                                            matchLen = query.Length;
                                        }
                                    }
                                    else
                                    {
                                        var idx = caseSensitive
                                            ? line.IndexOf(query, StringComparison.Ordinal)
                                            : line.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                                        if (idx >= 0)
                                        {
                                            matchIdx = idx;
                                            matchLen = query.Length;
                                        }
                                    }

                                    if (matchIdx >= 0)
                                    {
                                        var relativePath = GetRelativePath(filePath);
                                        var score = CalculateLineRelevance(line, matchIdx, matchLen, fileRelevance);
                                        results.Add((new SearchContentResultDto
                                        {
                                            Path = relativePath,
                                            Line = lineNumber,
                                            Text = line,
                                            MatchIndex = matchIdx,
                                            MatchLength = matchLen
                                        }, score));
                                    }
                                }
                            }
                            catch (UnauthorizedAccessException) { }
                            catch (System.IO.IOException) { }
                        }
                    }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is not UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Error during content search");
            }

            var sorted = results.OrderByDescending(x => x.Score)
                .ThenBy(x => x.Result.Path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Result.Line)
                .Select(x => x.Result)
                .ToList();

            const int maxResults = 2000;
            if (sorted.Count > maxResults)
            {
                sorted = sorted.Take(maxResults).ToList();
            }

            sw.Stop();
            return Ok(new { results = sorted, elapsedMs = sw.ElapsedMilliseconds });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching file content: {Query}", query);
            return StatusCode(500, new { error = "Failed to search file content" });
        }
    }

    private static double CalculateContentFileRelevance(string fileName, string query, bool caseSensitive)
    {
        var nameLower = fileName.ToLowerInvariant();
        var queryLower = query.ToLowerInvariant();

        if (nameLower.Equals(queryLower)) return 4.0;
        if (nameLower.StartsWith(queryLower)) return 3.0;
        if (nameLower.Contains(queryLower)) return 2.0;
        return 1.0;
    }

    private static double CalculateLineRelevance(string line, int matchIndex, int matchLength, double fileRelevance)
    {
        // Position bonus: match at start of line is more relevant
        var positionBonus = matchIndex == 0 ? 1.0 : 1.0 / (matchIndex + 1);

        // Line length bonus: shorter lines are more focused
        var lengthBonus = 1.0 / (line.Length + 1);

        return (fileRelevance + positionBonus) * (1.0 + lengthBonus);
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

    private bool MatchFilePattern(string fileName, string pattern)
    {
        var patterns = pattern.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var p in patterns)
        {
            if (p.StartsWith("*."))
            {
                var ext = p.Substring(1);
                if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if (fileName.Equals(p, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsWholeWordMatch(string line, int index, int length)
    {
        if (index > 0 && char.IsLetterOrDigit(line[index - 1])) return false;
        var end = index + length;
        if (end < line.Length && char.IsLetterOrDigit(line[end])) return false;
        return true;
    }
}
