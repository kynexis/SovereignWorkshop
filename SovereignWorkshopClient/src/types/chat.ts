export interface MessageContentPartDto {
    text?: string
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

export interface CreateMessageRequest {
    contents: MessageContentPartDto[];
    ghostIdentity?: string | null;
    semanticRole?: string;
    systemInstructions?: string;
    attachmentBookmarks?: string[] | null;
    isTransient?: boolean
    isForModel?: boolean
    doNotSummarize?: boolean
    createdUtc?: string
    sessionId?: string
    clientMessageId?: string
    
    // Generic Model Settings
    temperature?: number
    topP?: number
    topK?: number
    presencePenalty?: number
    frequencyPenalty?: number
    
    // RAG Settings
    minRelevanceScore: number
    
    // Gemini Tool Settings
    useGoogleSearch?: boolean
    useCodeExecution?: boolean
    useGrounding?: boolean
    useUrlContext?: boolean
    useComputerUse?: boolean
    useFileSearch?: boolean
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
}

export interface SessionResponse {
    id: string;
    name: string;
    createdUtc: string;
    updatedUtc?: string;
    messages: MessageDto[];
    genesisBlockContent?: string;
    genesisBlockFileName?: string;
    codexCollectionName?: string;
    currentGhostIdentity?: string;
    temperature?: number;
    topP?: number;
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
}

export interface SessionSummary {
    id: string;
    name: string;
    createdUtc: string;
    codexCollectionName?: string;
}
