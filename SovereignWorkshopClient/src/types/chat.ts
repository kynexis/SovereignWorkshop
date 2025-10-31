export interface ServerMessageContentPart {
    text?: string
    dataUri?: string | null
    mediaType?: string | null
    attachmentId?: string | null
}

export interface ServerMessage {
    id: string
    semanticRole: string
    contents: ServerMessageContentPart[]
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
    // Generic Message Properties
    contents: ServerMessageContentPart[]
    ghostIdentity?: string | null
    semanticRole?: string
    attachmentBookmarks?: string[] | null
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
    messages: ServerMessage[];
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
    role: 'user' | 'assistant' | 'system' | 'tool' | 'developer'
    text: string
    createdAt: string
    doNotSummarize?: boolean
    isTransient?: boolean
    raw?: ServerMessage
}

export interface SessionSummary {
    id: string;
    name: string;
    createdUtc: string;
    codexCollectionName?: string;
}
