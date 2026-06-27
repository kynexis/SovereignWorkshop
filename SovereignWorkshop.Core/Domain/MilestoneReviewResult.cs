namespace SovereignWorkshop.Core.Domain;

/// <summary>
/// Result of the Observer's post-milestone code review.
/// Used by the Review Gate to decide whether to proceed or send back for fixes.
/// </summary>
public record MilestoneReviewResult(
    bool Approved,
    string Feedback,
    List<string> SuggestedFixes);
