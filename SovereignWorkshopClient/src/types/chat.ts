export interface ChatMessageContentPartDto {
    text?: string
    dataUri?: string | null
    mediaType?: string | null
    attachmentId?: string | null
}

export interface GhostChatMessageDto {
    id: string
    semanticRole: string
    contents: ChatMessageContentPartDto[]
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
    contents: ChatMessageContentPartDto[]
    ghostIdentity?: string | null
    semanticRole?: string
    attachmentBookmarks?: string[] | null
    isTransient?: boolean
    isForModel?: boolean
    doNotSummarize?: boolean
    createdUtc?: string
    sessionId?: string
    clientMessageId?: string
    temperature?: number
    topP?: number
    topK?: number
    presencePenalty?: number
    frequencyPenalty?: number
    minRelevanceScore: number
    useGoogleSearch?: boolean
    useCodeExecution?: boolean
    useGrounding?: boolean
    selectedModel?: string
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

export interface SessionRequestDto {
    name?: string;
}

export interface SessionResponseDto {
    id: string;
    name: string;
    createdUtc: string;
    updatedUtc?: string;
    messages: GhostChatMessageDto[];
    genesisBlockContent?: string;
    genesisBlockFileName?: string;
    currentGhostIdentity?: string;
    temperature?: number;
    topP?: number;
    selectedModel?: string;
    attachments?: AttachmentMetadata[];
    codexCollectionName?: string;
}

export interface UiMessage {
    id: string
    role: 'user' | 'assistant' | 'system' | 'tool' | 'developer'
    text: string
    createdAt: string
    doNotSummarize?: boolean
    isTransient?: boolean
    raw?: GhostChatMessageDto
}

export interface SessionSummary {
    id: string;
    name: string;
    createdUtc: string;
    codexCollectionName?: string;
}
