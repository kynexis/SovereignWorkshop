// Language: csharp

using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshop.Core.Models.Chat;

/// <summary>
/// Server-side mirror of the client ClientRequestDto (TypeScript).
/// Used as a transient DTO to accept new client payloads before mapping to CreateMessageRequest / persistence types.
/// </summary>
public sealed record ClientRequestDto
{
    public List<ServerMessageContentPart>? contents { get; init; } = new();
    public string? ghostIdentity { get; init; }
    public string semanticRole { get; init; } = string.Empty;
    public string? systemInstructions { get; init; }
    public List<string>? attachmentBookmarks { get; init; }
    public bool isTransient { get; init; }
    public bool isForModel { get; init; }
    public bool doNotSummarize { get; init; }
    public string createdUtc { get; init; } = string.Empty;
    public string sessionId { get; init; } = string.Empty;
    public string? clientMessageId { get; init; }

    // Model settings block (mirrors ClientModelSettings)
    public ClientModelSettings? modelSettings { get; init; }
}

public sealed record ClientPromptSettings
{
    public string? responseFormat { get; init; }
    public float? temperature { get; init; }
    public float? topP { get; init; }
    public int? topK { get; init; }
    public float? presencePenalty { get; init; }
    public float? frequencyPenalty { get; init; }
    public int? numPredict { get; init; }
    public int? maxTokens { get; init; }
    public int? seed { get; init; }
    public bool? stream { get; init; }
    public string[]? stop { get; init; }
    public string? verbosity { get; init; }
    public string? reasoningEffort { get; init; } // Keep for openAI fallback
    public string? grammar { get; init; }
    public Dictionary<string,string>? metadata { get; init; }
    // provider-agnostic flag to request a "thinking" mode. Adapters may map this
    public bool? thinking { get; init; }
    public bool? enableThinking { get; init; }
    public int? reasoningBudgetTokens { get; init; }
}

public sealed record ClientToolSettings
{
    public bool? useGoogleSearch { get; init; }
    public bool? useCodeExecution { get; init; }
    public bool? useGrounding { get; init; }
    public bool? useUrlContext { get; init; }
    public bool? useComputerUse { get; init; }
    public bool? useFileSearch { get; init; }
    public string[]? enabledCategories { get; init; }
}

public sealed record ClientProviderOverrides
{
    public ClientOpenAIOverrides? openAI { get; init; }
    public ClientGeminiOverrides? gemini { get; init; }
}

public sealed record ClientOpenAIOverrides
{
    public int? maxCompletionTokens { get; init; }
    // add other OpenAI-specific override fields if you expose them from the client
}

public sealed record ClientGeminiOverrides
{
    public bool? useFunctionCalling { get; init; }
    // add other Gemini-specific override fields if needed
}

public sealed record ClientModelSettings
{
    public ClientPromptSettings? prompt { get; init; }
    public ClientToolSettings? tools { get; init; }
    public ClientProviderOverrides? provider { get; init; }
    public double? minRelevanceScore { get; init; }
    public ClientContextSynthesisSettings? contextSynthesis { get; init; }
}

public sealed record ClientContextSynthesisSettings
{
    public float? temperature { get; init; }
    public int? maxOutputTokens { get; init; }
    public int? injectedContextTokenBudget { get; init; }
    public string? style { get; init; }
}