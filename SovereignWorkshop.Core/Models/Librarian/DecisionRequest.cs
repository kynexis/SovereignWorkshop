namespace SovereignWorkshop.Core.Models.Librarian
{
    // Lightweight request placed on the decision queue.
    public record DecisionRequest(Guid RevelationItemId, string ContextText, string CollectionName, Guid? ChunkId = null);
}