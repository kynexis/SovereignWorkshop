namespace SovereignWorkshop.Core.Models.LLM;

public sealed record PromptSettings
{
    public float? Temperature { get; init; }
    public float? TopP { get; init; }
    public int? TopK { get; init; }
    public float? PresencePenalty { get; init; }
    public float? FrequencyPenalty { get; init; }
    public int? NumPredict { get; init; }
    public int? MaxTokens { get; init; }
    public int? Seed { get; init; }
    public bool? Stream { get; init; }
    public string[]? Stop { get; init; }
    public string? Verbosity { get; init; }
    public string? ReasoningEffort { get; init; }
    public string? Grammar { get; init; }
    public Dictionary<string,string>? Metadata { get; init; }
    // Optional, provider-agnostic flag to request a "thinking" mode. Adapters may map this
    // to provider-specific flags (for example, toggling "no_think" on qwen models).
    public bool? Thinking { get; init; }
    
    // New: provider-agnostic flags that some adapters (llama-server) support:
    // Request that the server not cache prompt-derived state for this call (snake-case: cache_prompt).
    public bool? CachePrompt { get; init; }

    // New: slot id for adapters that support parallel slots (snake-case: slot_id).
    public int? SlotId { get; init; }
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
    public ContextSynthesisSettings? ContextSynthesis { get; init; }
}

public sealed record ContextSynthesisSettings
{
    public double? MinRelevanceScore { get; init; } // RAG hint (keeps here for request-level RAG)
    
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
