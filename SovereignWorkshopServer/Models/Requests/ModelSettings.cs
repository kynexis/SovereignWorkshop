// Language: csharp
namespace SovereignWorkshopServer.Models.Requests;

public sealed record PromptSettings
{
    public float? Temperature { get; init; }
    public float? TopP { get; init; }
    public int? TopK { get; init; }
    public float? PresencePenalty { get; init; }
    public float? FrequencyPenalty { get; init; }
    public int? MaxTokens { get; init; }
    public bool? Stream { get; init; }
    public string[]? Stop { get; init; }
    public string? Verbosity { get; init; }
    public string? ReasoningEffort { get; init; }
    public Dictionary<string,string>? Metadata { get; init; }
}

public sealed record ToolSettings
{
    public bool? UseGoogleSearch { get; init; }
    public bool? UseCodeExecution { get; init; }
    public bool? UseGrounding { get; init; }
    public bool? UseUrlContext { get; init; }
    public bool? UseComputerUse { get; init; }
    public bool? UseFileSearch { get; init; }
    // Add other generic tooling flags here
}

public sealed record OpenAIOverrides
{
    // Only add fields that are truly OpenAI-specific / different than generic PromptSettings
    public int? MaxCompletionTokens { get; init; }
    public Dictionary<string,int>? LogitBias { get; init; } // example provider-specific field
    // Add other OpenAI-only fields here
}

public sealed record GeminiOverrides
{
    // Add any Gemini-specific fields you need to support as explicit overrides
    public bool? UseFunctionCalling { get; init; }
}

public sealed record ProviderOverrides
{
    public OpenAIOverrides? OpenAI { get; init; }
    public GeminiOverrides? Gemini { get; init; }
    // Add additional provider override blocks as needed (Kobold, Anthropic, etc.)
}

public sealed record ModelSettings
{
    public PromptSettings? Prompt { get; init; }
    public ToolSettings? Tools { get; init; }
    public ProviderOverrides? Provider { get; init; }
    public double? MinRelevanceScore { get; init; } // RAG hint (keeps here for request-level RAG)
    
    // Optional settings that control how retrieved context chunks are synthesized/condensed
    // before being injected into the user's prompt. Kept separate from PromptSettings to preserve
    // the conceptual separation between "synthesis" and "final response generation".
    public ContextSynthesisSettings? ContextSynthesis { get; init; }
}

public sealed record ContextSynthesisSettings
{
    // Desired temperature for the synthesis/composition stage. Low values (~0.0-0.3) favour determinism.
    public float? Temperature { get; init; }

    // Max tokens allowed for the synthesis LLM response. This governs how long the condensed context can be.
    // Defaults should be fairly small (e.g., 1500) to keep injected context bounded.
    public int? MaxOutputTokens { get; init; }

    // If your environment supports token budgeting for injected context (i.e. how many tokens of
    // synthesized context you want to insert into the final prompt), set it here. Server should enforce limits.
    public int? InjectedContextTokenBudget { get; init; }

    // If true, prefer Kernel-based synthesis path; otherwise prefer ILLMClient fallback.
    // This lets the client indicate a preference; server still enforces availability.
    public bool? PreferKernel { get; init; }

    // Optional flag to request aggressive summarization/condensing (e.g., "concise" vs "verbose").
    // Interpret as you like (server-side).
    public string? Style { get; init; }
}
