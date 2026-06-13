namespace SovereignWorkshop.Core.Domain;

public class ActiveBlueprintState
{
    public Guid BlueprintId { get; set; }
    public string MasterObjective { get; set; } = string.Empty;
    public string TargetProject { get; set; } = string.Empty;
    public List<string> FileScopes { get; set; } = new();

    public bool IsGrounded { get; set; } = false;
    public List<string> PreFlightFrictionNotes { get; set; } = new();
    public List<string> ObserverSuggestedAdjustments { get; set; } = new();

    public List<StateMilestone> Milestones { get; set; } = new();
    public List<ActiveBlocker> IdentifiedBlockers { get; set; } = new();
    public string CurrentStepNotes { get; set; } = string.Empty;

    public int EditEntropyCounter { get; set; } = 0;
    public string? LastModifiedFilePath { get; set; }
    public string? LastCompilerErrorMessage { get; set; }
    public int SameErrorRecursionCount { get; set; } = 0;

    public bool RequiresHumanIntervention { get; set; } = false;

    // Read-dirty flag: files with uncompiled/unverified changes.
    // AST tools should fall back to grep-based parsing for these files.
    public HashSet<string> DirtyFiles { get; set; } = new();
}
