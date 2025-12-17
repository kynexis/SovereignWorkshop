using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Core.Models.Weaver;

public record SynthRequest
{
    // Optional list of retrieved canonical chunks. If empty/null, the server (System B) should call the Librarian Retrieve using CollectionNames.
    public List<string>? RetrievedChunks { get; init; }

    public List<string>? AttachmentDescriptions { get; init; }

    public string? UserQuery { get; init; }

    public string? SessionId { get; init; }

    // prioritized collection names (session/{id} should be first)
    public List<string>? CollectionNames { get; init; }

    // Optional tuning settings for synthesis
    public ModelSettings? ModelSettings { get; init; }
}
