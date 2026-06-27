namespace SovereignWorkshop.Core.Domain;

public class StateMilestone
{
    public int Order { get; set; }
    public string Description { get; set; } = string.Empty;
    public MilestoneStatus Status { get; set; } = MilestoneStatus.Pending;
    public string ExecutionNotes { get; set; } = string.Empty;

    public List<TechnicalStep> Steps { get; set; } = new();
}

public class TechnicalStep
{
    public int StepOrder { get; set; }
    public string Description { get; set; } = string.Empty;
    public StepStatus Status { get; set; } = StepStatus.Pending;
    public List<string> TargetFilePaths { get; set; } = new();

    public string VerificationConstraint { get; set; } = string.Empty;
}

public class ActiveBlocker
{
    public string Code { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

public enum MilestoneStatus
{
    Pending,
    Active,
    Completed,
    Failed,
    Blocked
}

public enum StepStatus
{
    Pending,
    Active,
    Completed,
    Failed,
    Blocked
}
