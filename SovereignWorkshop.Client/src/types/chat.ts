export interface MessageContentPartDto {
    text?: string
    thinkingText?: string | null
    dataUri?: string | null
    mediaType?: string | null
    attachmentId?: string | null
}

export interface MessageDto {
    id: string
    semanticRole: string
    contents: MessageContentPartDto[]
    ghostIdentity?: string | null
    isTransient: boolean
    doNotSummarize: boolean
    isForModel: boolean
    attachmentBookmarks?: string[] | null
    clientMessageId?: string | null
    createdUtc: string
    updatedUtc?: string | null
}

export interface ClientPromptSettings {
    temperature?: number;
    topP?: number;
    topK?: number;
    presencePenalty?: number;
    frequencyPenalty?: number;
    maxTokens?: number;
    num_predict?: number;
    seed?: number;
    stream?: boolean;
    stop?: string[];
    verbosity?: string;
    reasoningEffort?: string;
    grammar?: string;
    metadata?: Record<string,string>;
    thinking?: boolean;
    // For Qwen/llama-server dynamic reasoning configurations
    enableThinking?: boolean;
    reasoningBudgetTokens?: number;
}

export interface ClientToolSettings {
    enabledCategories?: string[];
}

export interface ClientModelSettings {
    prompt?: ClientPromptSettings;
    tools?: ClientToolSettings;
    disableToolPersistence?: boolean;
    contextSynthesis?: ClientContextSynthesisSettings;
}

export interface ClientContextSynthesisSettings {
    minRelevanceScore?: number;
    temperature?: number;
    maxOutputTokens?: number;
    injectedContextTokenBudget?: number;
    style?: string;
    autoCompact?: boolean;
}

export interface ClientRequestDto {
    contents: MessageContentPartDto[];
    ghostIdentity?: string | null;
    semanticRole?: string;
    systemInstructions?: string;
    agentRole?: string;
    attachmentBookmarks?: string[] | null;
    isTransient?: boolean;
    isForModel?: boolean;
    doNotSummarize?: boolean;
    createdUtc?: string;
    sessionId?: string;
    clientMessageId?: string;
    modelSettings?: ClientModelSettings | null;
}

export interface ClientAttachment {
    id: string
    file: File
    name: string
    size: number
    type: string
}

export interface AttachmentMetadata {
    id: string;
    fileName: string;
    contentType: string;
    relativePath: string;
    size: number;
    sessionId?: string;
}

export interface SessionRequest {
    name?: string;
    currentGhostIdentity?: string;
    systemInstructions?: string | null;
    customInstructions?: string | null;
}

export interface SessionCollectionLinkDto {
    collectionId: string;
    collectionName: string;
    isWarm: boolean;
}

export interface SessionResponse {
    id: string;
    name: string;
    createdUtc: string;
    updatedUtc?: string;
    messages: MessageDto[];
    genesisBlockContent?: string;
    genesisBlockFileName?: string;
    collectionName?: string;
    collectionLinks?: SessionCollectionLinkDto[];
    currentGhostIdentity?: string;
    agentRole?: string;
    temperature?: number;
    topP?: number;
    systemInstructions?: string | null;
    customInstructions?: string | null;
    attachments?: AttachmentMetadata[];
}

export interface UiMessage {
    id: string
    role: 'user' | 'assistant' | 'system' | 'tool' | 'developer' | 'error' | 'notification' | 'diagnostics'
    text: string
    createdAt: string
    doNotSummarize?: boolean
    isTransient?: boolean
    raw?: MessageDto
    ghostIdentity?: string | null
    displayName?: string
    thinkingContent?: string
}

export interface SessionSummary {
    id: string;
    name: string;
    createdUtc: string;
    collectionName?: string;
    collectionLinks?: SessionCollectionLinkDto[];
}

// lightweight ack returned by ChatHub.SendChat
export interface ChatHubAck {
    sessionId: string;
    sessionName?: string | null;
    clientMessageId?: string | null;
}

