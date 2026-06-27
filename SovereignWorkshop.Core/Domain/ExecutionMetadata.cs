using System.Text.Json;

namespace SovereignWorkshop.Core.Domain;

/// <summary>
/// Runtime-only execution state. Never fed to any LLM prompt.
/// Persisted to execution_metadata.json alongside TODO.md.
/// </summary>
public class ExecutionMetadata
{
    public Guid BlueprintId { get; set; }
    public string MasterObjective { get; set; } = string.Empty;
    public string TargetProject { get; set; } = string.Empty;
    public bool IsGrounded { get; set; } = false;

    // Safety counters
    public int EditEntropyCounter { get; set; } = 0;
    public string? LastCompilerErrorMessage { get; set; }
    public int SameErrorRecursionCount { get; set; } = 0;
    public bool RequiresHumanIntervention { get; set; } = false;

    // File tracking
    public string? LastModifiedFilePath { get; set; }
    public HashSet<string> DirtyFiles { get; set; } = new();

    // Current execution pointer
    public int? ActiveMilestoneOrder { get; set; }
    public int? ActiveStepOrder { get; set; }

    // Blockers
    public List<ActiveBlocker> IdentifiedBlockers { get; set; } = new();

    public string? GetActiveStepKey()
    {
        if (ActiveMilestoneOrder.HasValue && ActiveStepOrder.HasValue)
            return $"{ActiveMilestoneOrder.Value}.{ActiveStepOrder.Value}";
        return null;
    }

    public static async Task<ExecutionMetadata?> LoadAsync(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var json = await File.ReadAllTextAsync(path).ConfigureAwait(false);
            return JsonSerializer.Deserialize<ExecutionMetadata>(json);
        }
        catch
        {
            return null;
        }
    }

    public async Task SaveAsync(string path)
    {
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(path, json).ConfigureAwait(false);
    }
}
