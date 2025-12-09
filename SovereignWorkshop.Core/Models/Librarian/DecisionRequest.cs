namespace SovereignWorkshop.Core.Models.Librarian
{
    // Lightweight request placed on the decision queue.
    // Optional ArchivalDecisionId can be provided so the Decision worker can update the same DB row
    // that Layer1 created when it escalated the item.
    public record DecisionRequest(
        Guid RevelationItemId,
        string ContextText,
        string CollectionName,
        Guid? ChunkId = null,
        Guid? ArchivalDecisionId = null);
}