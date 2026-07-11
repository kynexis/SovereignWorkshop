using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Runtime.InteropServices;

namespace SovereignWorkshop.Server.Services.LSP;

public sealed class LspWebSocketBridge : IAsyncDisposable
{
    private readonly ILogger<LspWebSocketBridge> _logger;
    private readonly string _executablePath;
    private readonly string[] _args;
    private readonly string _workspaceRoot;
    private readonly WebSocket _webSocket;
    private readonly CancellationTokenSource _shutdownCts;
    private readonly SemaphoreSlim _stdinLock;

    private Process? _process;
    private Stream? _stdinStream;
    private Stream? _stdoutStream;
    private StreamReader? _stderrReader;
    private Task? _wsToProcessTask;
    private Task? _processToWsTask;
    private Task? _stderrTask;
    private bool _isDisposed;

    public LspWebSocketBridge(
        ILogger<LspWebSocketBridge> logger,
        WebSocket webSocket,
        string executablePath,
        string[] args,
        string workspaceRoot)
    {
        _logger = logger;
        _webSocket = webSocket;
        _executablePath = executablePath;
        _args = args;
        _workspaceRoot = workspaceRoot;
        _stdinLock = new SemaphoreSlim(1, 1);
        _shutdownCts = new CancellationTokenSource();
    }

    public Task CompletionTask =>
        Task.WhenAll(_wsToProcessTask ?? Task.CompletedTask, _processToWsTask ?? Task.CompletedTask);

    public async Task StartAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Spawning LSP server process: {Executable} {Args}",
            _executablePath, string.Join(" ", _args));

        var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        var startInfo = new ProcessStartInfo
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _workspaceRoot
        };

        // If we are on Windows and executing a Node CLI command (no extension), wrap it in cmd.exe
        if (isWindows && !Path.HasExtension(_executablePath))
        {
            startInfo.FileName = "cmd.exe";
            startInfo.Arguments = $"/c {_executablePath} {string.Join(" ", _args)}";
        }
        else
        {
            startInfo.FileName = _executablePath;
            startInfo.Arguments = string.Join(" ", _args);
        }

        _process = new Process { StartInfo = startInfo };
        _process.EnableRaisingEvents = true;

        _process.Exited += (s, e) =>
        {
            _logger.LogWarning("LSP process '{Executable}' exited unexpectedly with code {ExitCode}.", _executablePath,
                _process?.ExitCode);
            _shutdownCts.Cancel();
        };

        _process.Start();

        // Work directly with raw streams rather than TextReaders/Writers to handle exact byte counts
        _stdinStream = _process.StandardInput.BaseStream;
        _stdoutStream = _process.StandardOutput.BaseStream;
        _stderrReader = new StreamReader(_process.StandardError.BaseStream, Encoding.UTF8, leaveOpen: true);

        // Start standard IO loops matching your StdioMcpTransport pattern
        _stderrTask = Task.Run(() => ReadStderrLoopAsync(_shutdownCts.Token));
        _wsToProcessTask = Task.Run(() => ReadWebSocketLoopAsync(_shutdownCts.Token));
        _processToWsTask = Task.Run(() => ReadStdoutLoopAsync(_shutdownCts.Token));
        await Task.CompletedTask;
    }

    /// <summary>
    /// Reads raw JSON frames from the WebSocket, assembling fragmented messages, 
    /// wraps them with LSP headers, and writes them to csharp-ls.
    /// </summary>
    private async Task ReadWebSocketLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[16384];
        try
        {
            while (!ct.IsCancellationRequested && _webSocket.State == WebSocketState.Open)
            {
                using var ms = new System.IO.MemoryStream();
                WebSocketReceiveResult result;

                do
                {
                    result = await _webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) break;

                    if (result.Count > 0)
                    {
                        ms.Write(buffer, 0, result.Count);
                    }
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close || ms.Length == 0)
                {
                    break;
                }

                var payloadBytes = ms.ToArray();
                _logger.LogDebug("[LSP-Bridge] Received {Length} bytes from WebSocket for {Executable}",
                    payloadBytes.Length, _executablePath);

                var headerBytes = Encoding.UTF8.GetBytes($"Content-Length: {payloadBytes.Length}\r\n\r\n");

                await _stdinLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (_stdinStream != null)
                    {
                        await _stdinStream.WriteAsync(headerBytes, 0, headerBytes.Length, ct).ConfigureAwait(false);
                        await _stdinStream.WriteAsync(payloadBytes, 0, payloadBytes.Length, ct).ConfigureAwait(false);
                        await _stdinStream.FlushAsync(ct).ConfigureAwait(false);
                        _logger.LogDebug("[LSP-Bridge] Wrote headers + {Length} bytes to stdin for {Executable}",
                            payloadBytes.Length, _executablePath);
                    }
                }
                finally
                {
                    _stdinLock.Release();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in LSP WebSocket-to-Process loop for {Executable}.", _executablePath);
        }
    }

    /// <summary>
    /// Reads header-delimited chunks from the LSP stdout stream, extracts raw JSON, 
    /// and sends it back to the browser.
    /// </summary>
    private async Task ReadStdoutLoopAsync(CancellationToken ct)
    {
        try
        {
            using var bufferedStream = new BufferedStream(_stdoutStream!);

            // Allocate a single 1-byte buffer ONCE to prevent GC thrashing during line reads
            var singleByteBuffer = new byte[1];

            while (!ct.IsCancellationRequested && _webSocket.State == WebSocketState.Open)
            {
                int contentLength = 0;
                string? line;

                // Read headers asynchronously until we hit an empty line (\r\n)
                while (!string.IsNullOrEmpty(line =
                           await ReadLineAsync(bufferedStream, singleByteBuffer, ct).ConfigureAwait(false)))
                {
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = line.Split(':');
                        if (parts.Length > 1 && int.TryParse(parts[1].Trim(), out var len))
                        {
                            contentLength = len;
                        }
                    }
                }

                if (contentLength <= 0) continue;

                // Read exactly 'contentLength' bytes containing the raw JSON payload
                var payloadBuffer = new byte[contentLength];
                int totalBytesRead = 0;

                while (totalBytesRead < contentLength)
                {
                    int bytesRead = await bufferedStream.ReadAsync(
                        payloadBuffer,
                        totalBytesRead,
                        contentLength - totalBytesRead,
                        ct
                    ).ConfigureAwait(false);

                    if (bytesRead == 0)
                    {
                        throw new EndOfStreamException("LSP stdout stream ended abruptly while reading payload.");
                    }

                    totalBytesRead += bytesRead;
                }

                // Send the raw JSON payload straight to the WebSocket
                await _webSocket.SendAsync(
                    new ArraySegment<byte>(payloadBuffer),
                    WebSocketMessageType.Text,
                    true,
                    ct
                ).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in LSP Process-to-WebSocket loop.");
        }
    }

    /// <summary>
    /// Helper to read a line terminated by \n or \r\n from a Stream completely asynchronously,
    /// utilizing a reusable single-byte buffer to avoid memory allocations.
    /// </summary>
    private static async Task<string?> ReadLineAsync(Stream stream, byte[] singleByteBuffer, CancellationToken ct)
    {
        var sb = new StringBuilder();
        int nextByte;

        while (true)
        {
            // Fully asynchronous read. BufferedStream ensures this is fast and non-blocking.
            int bytesRead = await stream.ReadAsync(singleByteBuffer, 0, 1, ct).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                nextByte = -1; // EOF
                break;
            }

            nextByte = singleByteBuffer[0];
            char c = (char)nextByte;

            if (c == '\n')
            {
                break;
            }

            if (c != '\r') // Strip carriage returns
            {
                sb.Append(c);
            }
        }

        if (nextByte == -1 && sb.Length == 0)
        {
            return null; // EOF
        }

        return sb.ToString();
    }

    private async Task ReadStderrLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _stderrReader != null)
            {
                var line = await _stderrReader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line == null) break;
                _logger.LogDebug("[LSP-Stderr] {Line}", line);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "LSP Stderr loop experienced an error.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _logger.LogInformation("Disposing LSP process bridge.");
        _shutdownCts.Cancel();

        if (_process != null && !_process.HasExited)
        {
            try
            {
                _process.StandardInput.Close();
            }
            catch
            {
            }

            if (!_process.WaitForExit(1000))
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                }
                catch
                {
                }
            }
        }

        var tasks = new List<Task?> { _wsToProcessTask, _processToWsTask, _stderrTask };
        await Task.WhenAll(tasks.Where(t => t != null).Cast<Task>()).ConfigureAwait(false);

        _process?.Dispose();
        _stderrReader?.Dispose();
        _stdinLock.Dispose();
        _shutdownCts.Dispose();
    }
}