namespace SovereignWorkshop.Server.Data.Entities;

public class SessionCollectionLink
{
    public Guid SessionId { get; set; }
    public SessionEntity Session { get; set; }

    public Guid CollectionId { get; set; }
    // Note: This is a logical link. The actual collection is in the Librarian service.
    // We store a Guid that corresponds to the Librarian's collection ID.

    public bool IsWarm { get; set; }
}
