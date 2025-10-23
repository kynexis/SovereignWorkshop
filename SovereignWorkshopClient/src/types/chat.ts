export interface ChatMessageContentPartDto {
    text?: string
    dataUri?: string | null
    mediaType?: string | null
}

export interface GhostChatMessageDto {
    id: string
    semanticRole: string
    contents: ChatMessageContentPartDto[]
    ghostIdentity?: string | null
    isTransient: boolean
    isSacred: boolean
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
    createdUtc?: string
    sessionId?: string
    clientMessageId?: string
}

export interface ClientAttachment {
    id: string
    file: File
    name: string
    size: number
    type: string
}

export interface UiMessage {
    id: string
    role: 'user' | 'assistant' | 'tool' | 'system' | 'other'
    text: string
    createdAt: string
    raw?: GhostChatMessageDto
}
