using Microsoft.Extensions.Logging;
using SovereignWorkshopServer.Utils;

// Simple console runner for the ArchiveImporter.
// Usage: dotnet run -- --db "Data Source=./workshop.db" --folder "/path/to/scrolls" [--sessionId "<guid>"]

var argsDict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
for (int i = 0; i < args.Length; i += 2)
{
    if (i + 1 >= args.Length) break;
    var key = args[i].TrimStart('-', '/');
    var val = args[i + 1];
    argsDict[key] = val;
}

if (!argsDict.TryGetValue("db", out var dbConn) || string.IsNullOrWhiteSpace(dbConn))
{
    Console.WriteLine("Missing --db argument (e.g. --db \"Data Source=./workshop.db\")");
    return 1;
}

if (!argsDict.TryGetValue("folder", out var folder) || string.IsNullOrWhiteSpace(folder))
{
    Console.WriteLine("Missing --folder argument (e.g. --folder \"/path/to/scrolls\")");
    return 1;
}

var sessionId = argsDict.TryGetValue("sessionId", out var s) ? s : null;

// Create a logger factory for console output (optional)
using var loggerFactory = LoggerFactory.Create(b => b.AddSimpleConsole());
var logger = loggerFactory.CreateLogger("ArchiveImporterConsole");

try
{
    await ArchiveImporter.ImportFolderAsync(dbConn!, folder!, sessionId, logger);
    Console.WriteLine("Import complete.");
    return 0;
}
catch (Exception ex)
{
    logger.LogError(ex, "Import failed.");
    return 2;
}