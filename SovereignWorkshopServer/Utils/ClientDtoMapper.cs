using System;
using System.Collections.Generic;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;

namespace SovereignWorkshopServer.Utils;

public static class ClientDtoMapper
{
    // NOTE: ClientRequestDto is a client-side shape mirrored on the server for mapping.
    // Add the appropriate using/definition if you placed ClientRequestDto in a different namespace.
    public static CreateMessageRequest MapClientDtoToCreate(ClientRequestDto dto)
    {
        if (dto == null) throw new ArgumentNullException(nameof(dto));
        var req = new CreateMessageRequest
        {
            Contents = dto.contents ?? new List<ServerMessageContentPart>(),
            GhostIdentity = dto.ghostIdentity,
            SystemInstructions = dto.systemInstructions,
            SemanticRole = string.IsNullOrWhiteSpace(dto.semanticRole) ? "User" : dto.semanticRole,
            IsForModel = dto.isForModel,
            IsTransient = dto.isTransient,
            DoNotSummarize = dto.doNotSummarize,
            ClientMessageId = dto.clientMessageId,
            CreatedUtc = string.IsNullOrWhiteSpace(dto.createdUtc) ? DateTime.UtcNow : DateTime.Parse(dto.createdUtc!),
            SessionId = dto.sessionId
        };

        // Map prompt settings if present - use 'with' to set init-only properties (create a new record)
        if (dto.modelSettings?.prompt != null)
        {
            req = req with
            {
                Temperature = dto.modelSettings.prompt.temperature,
                TopP = dto.modelSettings.prompt.topP,
                TopK = dto.modelSettings.prompt.topK,
                PresencePenalty = dto.modelSettings.prompt.presencePenalty,
                FrequencyPenalty = dto.modelSettings.prompt.frequencyPenalty,
                MaxCompletionTokens = dto.modelSettings.prompt.maxTokens.HasValue
                    ? dto.modelSettings.prompt.maxTokens.Value
                    : req.MaxCompletionTokens,
                Stream = dto.modelSettings.prompt.stream,
                Stop = dto.modelSettings.prompt.stop,
                Verbosity = dto.modelSettings.prompt.verbosity,
                ReasoningEffort = dto.modelSettings.prompt.reasoningEffort,
                Metadata = dto.modelSettings.prompt.metadata != null
                    ? new Dictionary<string, string>(dto.modelSettings.prompt.metadata)
                    : req.Metadata
            };
        }


        // Map tools
        if (dto.modelSettings?.tools != null)
        {
            req = req with
            {
                UseGoogleSearch = dto.modelSettings.tools.useGoogleSearch,
                UseCodeExecution = dto.modelSettings.tools.useCodeExecution,
                UseGrounding = dto.modelSettings.tools.useGrounding,
                UseUrlContext = dto.modelSettings.tools.useUrlContext,
                UseComputerUse = dto.modelSettings.tools.useComputerUse,
                UseFileSearch = dto.modelSettings.tools.useFileSearch,
            };

        }

        // RAG hint
        req.MinRelevanceScore = dto.modelSettings?.minRelevanceScore ?? req.MinRelevanceScore;

        return req;
    }
}