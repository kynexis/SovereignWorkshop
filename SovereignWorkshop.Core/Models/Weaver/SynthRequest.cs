using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Core.Models.Weaver;

public record SynthRequest
{
    // Optional list of retrieved canonical chunks. If empty/null, the server (System B) should call the Librarian Retrieve using CollectionNames.
    public List<string>? RetrievedChunks { get; init; }

    public List<string>? AttachmentDescriptions { get; init; }

    public string? UserQuery { get; init; }

    public string? SessionId { get; init; }

    // prioritized collection names (session_{id} should be first)
    public List<string>? CollectionNames { get; init; }

    // RecentMessages: short list of the most recent chat lines (user/assistant) from System A to help with local dedupe/filtering.
    // These will be passed into the synthesizer as the currentConversation parameter.
    public List<string>? RecentMessages { get; init; }

    // Optional tuning settings for synthesis
    public ModelSettings? ModelSettings { get; init; }
}
