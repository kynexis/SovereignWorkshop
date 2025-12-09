using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Storage;

namespace SovereignWorkshop.Server.Utils;

/// <summary>
/// Simple importer utility to load sacred_scroll JSON / JSONL files into the DB using EfArchiveStore.
/// Use from a small console runner or call from a test endpoint. Designed to avoid top-level statements
/// and System.CommandLine so it can live in the server project safely.
/// </summary>
public static class ArchiveImporter
{
    /// <summary>
    /// Import all .json/.jsonl files in folderPath. Each input file becomes one ArchiveVolumeDto.
    /// </summary>
    /// <param name="sqliteConnectionString">e.g. "Data Source=./workshop.db"</param>
    /// <param name="folderPath">Folder containing .json / .jsonl files</param>
    /// <param name="conversationId">Optional conversation/session id to attach to created volumes</param>
    /// <param name="logger">Optional logger (if null, a console logger will be used internally)</param>
    public static async Task ImportFolderAsync(string sqliteConnectionString, string folderPath, string? conversationId = null, ILogger? logger = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sqliteConnectionString)) throw new ArgumentNullException(nameof(sqliteConnectionString));
        if (string.IsNullOrWhiteSpace(folderPath)) throw new ArgumentNullException(nameof(folderPath));
        if (!Directory.Exists(folderPath)) throw new DirectoryNotFoundException(folderPath);

        // Build a minimal service collection so we can reuse EfArchiveStore and ApplicationDbContext.
        var services = new ServiceCollection();
        services.AddLogging(lb => lb.AddConsole());
        services.AddDbContext<ApplicationDbContext>(opts => opts.UseSqlite(sqliteConnectionString));
        services.AddScoped<IArchiveStore, EfArchiveStore>();

        using var sp = services.BuildServiceProvider();
        var factoryLogger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("ArchiveImporterFactory");
        var effectiveLogger = logger ?? factoryLogger;

        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IArchiveStore>();

        var files = Directory.GetFiles(folderPath)
            .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f)
            .ToList();

        if (!files.Any())
        {
            effectiveLogger.LogWarning("No .json or .jsonl files found in {Folder}", folderPath);
            return;
        }

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            effectiveLogger.LogInformation("Importing file: {File}", file);

            var lines = new List<string>();

            try
            {
                if (file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var l in File.ReadLines(file))
                    {
                        var t = l.Trim();
                        if (!string.IsNullOrEmpty(t)) lines.Add(t);
                    }
                }
                else // .json
                {
                    var text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
                    text = text.Trim();
                    if (text.StartsWith("["))
                    {
                        // JSON array of objects
                        var arr = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement[]>(text);
                        if (arr != null)
                        {
                            foreach (var el in arr)
                                lines.Add(el.GetRawText());
                        }
                    }
                    else
                    {
                        // Single JSON object -> treat as single line
                        if (!string.IsNullOrWhiteSpace(text)) lines.Add(text);
                    }
                }
            }
            catch (Exception exRead)
            {
                effectiveLogger.LogError(exRead, "Failed to read/parse file {File}. Skipping.", file);
                continue;
            }

            if (!lines.Any())
            {
                effectiveLogger.LogWarning("No message lines extracted from {File}. Skipping.", file);
                continue;
            }

            // Transactional import using the same DbContext as EfArchiveStore
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var vol = await store.CreateArchiveVolumeAsync(conversationId, cancellationToken).ConfigureAwait(false);

                foreach (var l in lines)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await store.AppendToVolumeAsync(vol.VolumeId, l, cancellationToken).ConfigureAwait(false);
                }

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                effectiveLogger.LogInformation("Imported {Count} lines from {File} into volume {VolumeId}", lines.Count, file, vol.VolumeId);
            }
            catch (Exception ex)
            {
                effectiveLogger.LogError(ex, "Failed to import {File}. Transaction will be rolled back.", file);
                // tx will be rolled back on dispose
            }
        }
    }
}