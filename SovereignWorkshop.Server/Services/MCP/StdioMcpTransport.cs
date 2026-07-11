using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using SovereignWorkshop.Core.Models.MCP;

namespace SovereignWorkshop.Server.Services.MCP;

/// <summary>
/// Manages a child MCP process communicating over stdin/stdout using JSON-RPC 2.0.
/// All logging goes to the host's ILogger; the child's stderr is forwarded as debug logs.
/// </summary>
public sealed class StdioMcpTransport : IAsyncDisposable
{
    private readonly ILogger<StdioMcpTransport> _logger;
    private readonly string _executablePath;
    private readonly string[] _args;
    private readonly string _name;
    private readonly string? _workspaceRoot;
    private readonly int _requestTimeoutMs;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonDocument>> _pendingRequests;
    private readonly SemaphoreSlim _stdinLock;

    private static readonly JsonSerializerOptions UnescapedOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private readonly SemaphoreSlim _initLock;
    private readonly CancellationTokenSource _shutdownCts;

    private Process? _process;
    private StreamWriter? _stdinWriter;
    private StreamReader? _stdoutReader;
    private StreamReader? _stderrReader;
    private Task? _stdoutTask;
    private Task? _stderrTask;
    private long _nextRequestId;
    private bool _isDisposed;

    public bool IsInitialized { get; private set; }

    public StdioMcpTransport(
        ILogger<StdioMcpTransport> logger,
        string name,
        string executablePath,
        string[] args,
        string? workspaceRoot = null,
        int requestTimeoutMs = 30000)
    {
        _logger = logger;
        _name = name;
        _executablePath = executablePath;
        _args = args;
        _workspaceRoot = workspaceRoot;
        _requestTimeoutMs = requestTimeoutMs;
        _pendingRequests = new ConcurrentDictionary<long, TaskCompletionSource<JsonDocument>>();
        _stdinLock = new SemaphoreSlim(1, 1);
        _initLock = new SemaphoreSlim(1, 1);
        _shutdownCts = new CancellationTokenSource();
        _nextRequestId = 1;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (IsInitialized) return;

        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsInitialized) return;

            await StartProcessAsync(ct).ConfigureAwait(false);

        var initPayload = new
        {
            jsonrpc = "2.0",
            id = NextRequestId(),
            method = "initialize",
            @params = new
            {
                protocolVersion = "2025-11-25",
                capabilities = new { },
                clientInfo = new { name = "SovereignClient", version = "1.0.0" }
            }
        };

        long initId = initPayload.id;
        string json = JsonSerializer.Serialize(initPayload);

        await _stdinLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stdinWriter!.WriteLineAsync(json.AsMemory(0, json.Length), ct).ConfigureAwait(false);
            await _stdinWriter.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _stdinLock.Release();
        }

        using var initTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(_requestTimeoutMs));
        using var linkedCt = CancellationTokenSource.CreateLinkedTokenSource(ct, initTimeout.Token);

        JsonDocument initResponse;
        try
        {
            initResponse = await GetResponseAsync(initId, linkedCt.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (initTimeout.IsCancellationRequested)
        {
            throw new TimeoutException($"MCP stdio server '{_name}' did not respond to initialize within {_requestTimeoutMs}ms.");
        }

        _ = initResponse.RootElement.GetProperty("result");

        var notifPayload = new { jsonrpc = "2.0", method = "notifications/initialized" };
        string notifJson = JsonSerializer.Serialize(notifPayload);

        await _stdinLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stdinWriter!.WriteLineAsync(notifJson.AsMemory(0, notifJson.Length), ct).ConfigureAwait(false);
            await _stdinWriter.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _stdinLock.Release();
        }

        IsInitialized = true;
        _logger.LogInformation("Stdio MCP server '{Name}' initialized successfully.", _name);
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<List<ToolInfo>> GetToolsAsync(CancellationToken ct = default)
    {
        if (!IsInitialized) throw new InvalidOperationException($"Stdio transport '{_name}' is not initialized.");

        long reqId = NextRequestId();
        var payload = new { jsonrpc = "2.0", id = reqId, method = "tools/list" };
        string json = JsonSerializer.Serialize(payload);

        await _stdinLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stdinWriter!.WriteLineAsync(json.AsMemory(0, json.Length), ct).ConfigureAwait(false);
            await _stdinWriter.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _stdinLock.Release();
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(_requestTimeoutMs));
        using var linkedCt = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        JsonDocument response;
        try
        {
            response = await GetResponseAsync(reqId, linkedCt.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException($"MCP stdio server '{_name}' did not respond to tools/list within {_requestTimeoutMs}ms.");
        }

        var result = response.RootElement.GetProperty("result");
        var toolsArray = result.GetProperty("tools");
        var tools = new List<ToolInfo>();

        foreach (var element in toolsArray.EnumerateArray())
        {
            var name = element.GetProperty("name").GetString() ?? "";
            var description = element.GetProperty("description").GetString() ?? "";

            InputSchema? inputSchema = null;
            if (element.TryGetProperty("inputSchema", out var schemaElem))
            {
                inputSchema = ParseInputSchema(schemaElem);
            }

            var category = element.TryGetProperty("category", out var catElem) ? catElem.GetString() ?? "general" : "general";
            tools.Add(new ToolInfo(name, description, inputSchema, category, _name));
        }

        return tools;
    }

    public async Task<string> CallToolAsync(string toolName, string argsJson, CancellationToken ct = default)
    {
        if (!IsInitialized) throw new InvalidOperationException($"Stdio transport '{_name}' is not initialized.");

        JsonElement argumentsObj;
        try
        {
            argumentsObj = JsonSerializer.Deserialize<JsonElement>(argsJson);
            if (argumentsObj.ValueKind != JsonValueKind.Object)
            {
                argumentsObj = JsonDocument.Parse("{}").RootElement;
            }
        }
        catch
        {
            argumentsObj = JsonDocument.Parse("{}").RootElement;
        }

        long reqId = NextRequestId();
        var payload = new
        {
            jsonrpc = "2.0",
            id = reqId,
            method = "tools/call",
            @params = new
            {
                name = toolName,
                arguments = argumentsObj
            }
        };

        string json = JsonSerializer.Serialize(payload);

        await _stdinLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stdinWriter!.WriteLineAsync(json.AsMemory(0, json.Length), ct).ConfigureAwait(false);
            await _stdinWriter.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _stdinLock.Release();
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(_requestTimeoutMs));
        using var linkedCt = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        JsonDocument response;
        try
        {
            response = await GetResponseAsync(reqId, linkedCt.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException($"MCP stdio server '{_name}' tool '{toolName}' did not respond within {_requestTimeoutMs}ms.");
        }

        if (response.RootElement.TryGetProperty("error", out var errorElem))
        {
            var msg = errorElem.TryGetProperty("message", out var m) ? m.GetString() : "Unknown error";
            _logger.LogWarning("Stdio MCP tool error from {Name}: {Error}", _name, msg);
            return JsonSerializer.Serialize(new { ok = false, error = msg }, UnescapedOptions);
        }

        var result = response.RootElement.GetProperty("result");

        if (result.TryGetProperty("content", out var contentArray))
        {
            var sb = new StringBuilder();
            foreach (var block in contentArray.EnumerateArray())
            {
                if (block.TryGetProperty("text", out var textProp))
                {
                    sb.AppendLine(textProp.GetString());
                }
            }
            return sb.ToString();
        }

        return result.GetRawText();
    }

    async Task StartProcessAsync(CancellationToken ct)
    {
        var resolvedArgs = ResolveArgs(_args, _workspaceRoot);
        _logger.LogInformation("Spawning stdio MCP server '{Name}': {Executable} {Args}", 
            _name, _executablePath, string.Join(" ", resolvedArgs));

        var startInfo = new ProcessStartInfo
        {
            FileName = _executablePath,
            Arguments = string.Join(" ", resolvedArgs),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.CurrentDirectory
        };

        _process = new Process { StartInfo = startInfo };
        _process.EnableRaisingEvents = true; // Allows .NET to raise Exited event

        _process.Exited += (s, e) =>
        {
            _logger.LogWarning("Stdio MCP server '{Name}' process exited with code {ExitCode}.", _name, _process?.ExitCode);
            FailAllPending(new InvalidOperationException($"MCP server '{_name}' process exited."));
        };

        _process.Start();

        _stdinWriter = new StreamWriter(_process.StandardInput.BaseStream, Encoding.UTF8, leaveOpen: true)
        {
            NewLine = "\n"
        };
        _stdoutReader = new StreamReader(_process.StandardOutput.BaseStream, Encoding.UTF8, leaveOpen: true);
        _stderrReader = new StreamReader(_process.StandardError.BaseStream, Encoding.UTF8, leaveOpen: true);

        _stderrTask = Task.Run(() => ReadStderrLoopAsync(_shutdownCts.Token));
        _stdoutTask = Task.Run(() => ReadStdoutLoopAsync(_shutdownCts.Token));
        await Task.CompletedTask;
    }

    async Task ReadStderrLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _stderrReader != null)
            {
                var line = await _stderrReader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line == null) break;
                _logger.LogDebug("[{Name}] {Line}", _name, line);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Stderr reader for '{Name}' encountered an error.", _name);
        }
    }

    async Task ReadStdoutLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _stdoutReader != null)
            {
                var line = await _stdoutReader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line == null) break; // Stream ended

                line = line.Trim();
                if (string.IsNullOrEmpty(line)) continue;

                try
                {
                    await ProcessJsonRpcMessage(line).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing stdout message from '{Name}': {Line}", _name, line);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Stdout reader for '{Name}' encountered an error.", _name);
        }
        finally
        {
            FailAllPending(new InvalidOperationException($"Stdout stream closed for '{_name}'."));
        }
    }

    async Task ProcessJsonRpcMessage(string jsonLine)
    {
        jsonLine = jsonLine.Trim();
    
        // Strip the UTF-8 BOM if present
        if (jsonLine.StartsWith('\uFEFF'))
        {
            jsonLine = jsonLine.Substring(1);
        }
        
        using var doc = JsonDocument.Parse(jsonLine);
        var root = doc.RootElement;

        if (!root.TryGetProperty("jsonrpc", out var rpcVer) || rpcVer.GetString() != "2.0")
        {
            _logger.LogWarning("Invalid jsonrpc version in message from '{Name}'.", _name);
            return;
        }

        if (!root.TryGetProperty("id", out var idElem))
        {
            return;
        }

        long requestId = idElem.ValueKind switch
        {
            JsonValueKind.Number => idElem.GetInt64(),
            JsonValueKind.String => long.TryParse(idElem.GetString(), out var parsed) ? parsed : throw new InvalidOperationException("Cannot parse request ID"),
            _ => throw new InvalidOperationException("Unsupported request ID type")
        };

        if (_pendingRequests.TryRemove(requestId, out var tcs))
        {
            tcs.TrySetResult(JsonDocument.Parse(jsonLine));
        }
        else
        {
            _logger.LogWarning("Received response for unknown request ID {Id} from '{Name}'.", requestId, _name);
        }
        await Task.CompletedTask;
    }

    async Task<JsonDocument> GetResponseAsync(long requestId, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<JsonDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingRequests[requestId] = tcs;

        try
        {
            return await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            _pendingRequests.TryRemove(requestId, out _);
            throw;
        }
    }

    void FailAllPending(Exception ex)
    {
        foreach (var kvp in _pendingRequests)
        {
            kvp.Value.TrySetException(ex);
        }
        _pendingRequests.Clear();
    }

    long NextRequestId()
    {
        return Interlocked.Increment(ref _nextRequestId);
    }

    string[] ResolveArgs(string[] rawArgs, string? workspaceRoot = null)
    {
        var resolved = new List<string>();
        foreach (var arg in rawArgs)
        {
            string expanded = Environment.ExpandEnvironmentVariables(arg);
            string wsRoot = workspaceRoot ?? Environment.GetEnvironmentVariable("WORKSPACE_ROOT") ?? Environment.CurrentDirectory;
            expanded = expanded.Replace("{WorkspaceRoot}", wsRoot);
        
            if (!Path.IsPathRooted(expanded) && resolved.Count == 0)
            {
                string localPath = Path.Combine(AppContext.BaseDirectory, expanded);
                if (File.Exists(localPath))
                {
                    expanded = localPath;
                }
                else
                {
                    // Fallback to checking from Environment.CurrentDirectory
                    expanded = Path.GetFullPath(expanded);
                }
            }
            resolved.Add(expanded);
        }
        return resolved.ToArray();
    }

    InputSchema ParseInputSchema(JsonElement schemaElem)
    {
        var type = schemaElem.TryGetProperty("type", out var typeElem) ? typeElem.GetString() : "object";
        var properties = new Dictionary<string, PropertyDetails>();
        var required = new List<string>();

        if (schemaElem.TryGetProperty("properties", out var propsElem) && propsElem.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in propsElem.EnumerateObject())
            {
                var propType = prop.Value.TryGetProperty("type", out var pt) ? pt.GetString() : "string";
                var propDesc = prop.Value.TryGetProperty("description", out var pd) ? pd.GetString() : null;
                properties[prop.Name] = new PropertyDetails(propType, propDesc);
            }
        }

        if (schemaElem.TryGetProperty("required", out var reqElem) && reqElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in reqElem.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    required.Add(item.GetString()!);
                }
            }
        }

        return new InputSchema(type, properties, required);
    }

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _logger.LogInformation("Disposing stdio transport for '{Name}'.", _name);

        _shutdownCts.Cancel();

        // 1. Close/kill the process first to signal EOF to reader tasks
        if (_process != null && !_process.HasExited)
        {
            try
            {
                _process.StandardInput.Close();
            }
            catch { }

            if (!_process.WaitForExit(1000))
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                }
                catch { }
            }
        }

        // 2. Dispose writers safely
        try
        {
            if (_stdinWriter != null)
            {
                await _stdinWriter.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                await _stdinWriter.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch { }

        // 3. Now wait for the reader tasks to safely exit
        var tasks = new List<Task?> { _stdoutTask, _stderrTask };
        await Task.WhenAll(tasks.Where(t => t != null).Cast<Task>()).ConfigureAwait(false);

        _process?.Dispose();
        _stdinWriter?.Dispose();
        _stdoutReader?.Dispose();
        _stderrReader?.Dispose();
        _stdinLock.Dispose();
        _initLock.Dispose();
        _shutdownCts.Dispose();

        FailAllPending(new ObjectDisposedException(nameof(StdioMcpTransport)));
    }
}
