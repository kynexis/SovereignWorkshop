namespace SovereignWorkshop.Server.Data.Entities;

public class SessionCollectionLink
{
    public Guid SessionId { get; set; }
    public SessionEntity Session { get; set; } = null!;

    public Guid CollectionId { get; set; }
    // ChromaDB collection name — used for queries and cleanup.
    public string CollectionName { get; set; } = string.Empty;
    public bool IsWarm { get; set; }
}
