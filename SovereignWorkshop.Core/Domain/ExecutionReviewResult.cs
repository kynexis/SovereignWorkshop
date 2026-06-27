namespace SovereignWorkshop.Core.Domain;

/// <summary>
/// Result of the Observer's post-execution holistic review.
/// Two levels: Advisory (approved with notes) and StrictReject (blocking issues, allows 1 retry).
/// </summary>
public record ExecutionReviewResult(
    bool Approved,
    string Feedback,
    List<string> SuggestedFixes,
    Dictionary<int, string> MilestoneNotes,
    bool StrictReject
);
