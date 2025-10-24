import { create } from 'zustand'
import type { UiMessage, GhostChatMessageDto } from '../types/chat'
import { mapDtoToUi } from '../types/mappers'
import * as api from '../services/api'

interface ChatState {
    messages: UiMessage[]
    isConnecting: boolean
    isSending: boolean
    currentSessionId: string | null
    isSessionSaved: boolean
    sessionName: string
    lastActivityTime: number | null
    lastSavedMessageCount: number // Track messages saved to backend

    // sync / helpers
    addUiMessage: (m: UiMessage) => void
    addDtoMessage: (dto: GhostChatMessageDto) => void
    setMessages: (messages: UiMessage[]) => void

    // simple setters already present
    setIsSending: (v: boolean) => void
    setIsConnecting: (v: boolean) => void
    setCurrentSessionId: (id: string | null) => void
    setIsSessionSaved: (isSaved: boolean) => void
    setSessionName: (name: string) => void
    setLastActivityTime: (time: number | null) => void
    setLastSavedMessageCount: (count: number) => void

    // session actions to centralize logic
    resetSession: () => void
    createAndSaveSessionFromCurrent: (name?: string) => Promise<string | null>
    saveSessionDelta: () => Promise<void>
    loadSessionById: (sessionId: string) => Promise<void>
    deleteSessionById: (sessionId: string) => Promise<void>
}

function newClientSessionId() {
    return `client-${Math.random().toString(36).slice(2)}`
}

export const useChatStore = create<ChatState>((set, get) => ({
    messages: [],
    isConnecting: false,
    isSending: false,
    currentSessionId: null,
    isSessionSaved: false,
    sessionName: 'New session',
    lastActivityTime: null,
    lastSavedMessageCount: 0,

    addUiMessage: (m) => set((s) => ({ messages: [...s.messages, m] })),
    addDtoMessage: (dto) => set((s) => ({ messages: [...s.messages, mapDtoToUi(dto)] })),
    setMessages: (newMessages) => set(() => ({ messages: newMessages })),

    setIsSending: (v) => set(() => ({ isSending: v })),
    setIsConnecting: (v) => set(() => ({ isConnecting: v })),
    setCurrentSessionId: (id) => set(() => ({ currentSessionId: id })),
    setIsSessionSaved: (isSaved) => set(() => ({ isSessionSaved: isSaved })),
    setSessionName: (name) => set(() => ({ sessionName: name })),
    setLastActivityTime: (time) => set(() => ({ lastActivityTime: time })),
    setLastSavedMessageCount: (count) => set(() => ({ lastSavedMessageCount: count })),

    // reset ephemeral session locally (no server calls)
    resetSession: () =>
        set(() => ({
            messages: [],
            currentSessionId: newClientSessionId(),
            isSessionSaved: false,
            sessionName: 'New session',
            lastActivityTime: Date.now(),
            lastSavedMessageCount: 0,
        })),

    // Create a new session on server and append all current messages.
    createAndSaveSessionFromCurrent: async (name?: string) => {
        const store = get()
        try {
            const created = await api.createSession(name ?? store.sessionName)
            // adopt new session id and mark saved
            set(() => ({ currentSessionId: created.id, isSessionSaved: true, sessionName: created.name }))
            try { localStorage.setItem('currentChatSessionId', created.id) } catch { /* ignore */ }

            // append all current messages
            const dtoMessages: GhostChatMessageDto[] = store.messages.map((m) => ({
                id: m.id,
                semanticRole: m.role === 'user' ? 'User' : m.role === 'assistant' ? 'Assistant' : m.role === 'tool' ? 'Tool' : 'System',
                contents: [{ text: m.text }],
                createdUtc: m.createdAt,
                isForModel: m.role === 'user' || m.role === 'assistant' || m.role === 'tool',
                isTransient: m.role === 'system' || m.role === 'developer' || m.role === 'tool',
                doNotSummarize: m.role === 'system' || m.role === 'developer' || m.role === 'tool',
            }))
            if (dtoMessages.length > 0) {
                await api.appendMessagesToSession(created.id, dtoMessages)
                set(() => ({ lastSavedMessageCount: store.messages.length }))
            }
            return created.id
        } catch (e) {
            console.error('createAndSaveSessionFromCurrent failed', e)
            return null
        }
    },

    // Save only the delta (unsaved messages). If session not yet saved, create it first.
    saveSessionDelta: async () => {
        // Read the latest store snapshot
        const cur = get()
        if (!cur) return
        // Compute the delta of unsaved messages
        const delta = cur.messages.slice(cur.lastSavedMessageCount)
        // If there are no new messages and the session is already saved, nothing to do
        if (delta.length === 0 && cur.isSessionSaved) return
        try {
            if (!cur.isSessionSaved || !cur.currentSessionId) {
                // create a new session and append all messages
                const created = await api.createSession(cur.sessionName)
                set(() => ({ currentSessionId: created.id, isSessionSaved: true, sessionName: created.name }))
                try { localStorage.setItem('currentChatSessionId', created.id) } catch { /* ignore */ }
                const allDtos: GhostChatMessageDto[] = cur.messages.map((m) => ({
                    id: m.id,
                    semanticRole: m.role === 'user' ? 'User' : m.role === 'assistant' ? 'Assistant' : m.role === 'tool' ? 'Tool' : 'System',
                    contents: [{ text: m.text }],
                    createdUtc: m.createdAt,
                    isForModel: m.role === 'user' || m.role === 'assistant' || m.role === 'tool',
                    isTransient: m.role === 'system' || m.role === 'developer' || m.role === 'tool',
                    doNotSummarize: m.role === 'system' || m.role === 'developer' || m.role === 'tool',
                }))
                if (allDtos.length > 0) {
                    await api.appendMessagesToSession(created.id, allDtos)
                    set(() => ({ lastSavedMessageCount: cur.messages.length }))
                }
            } else {
                // append only new messages
                const newDtos: GhostChatMessageDto[] = delta.map((m) => ({
                    id: m.id,
                    semanticRole: m.role === 'user' ? 'User' : m.role === 'assistant' ? 'Assistant' : m.role === 'tool' ? 'Tool' : 'System',
                    contents: [{ text: m.text }],
                    createdUtc: m.createdAt,
                    isForModel: m.role === 'user' || m.role === 'assistant' || m.role === 'tool',
                    isTransient: m.role === 'system' || m.role === 'developer' || m.role === 'tool',
                    doNotSummarize: m.role === 'system' || m.role === 'developer' || m.role === 'tool',
                }))
                if (newDtos.length > 0 && cur.currentSessionId) {
                    await api.appendMessagesToSession(cur.currentSessionId, newDtos)
                    set(() => ({ lastSavedMessageCount: cur.messages.length }))
                }
            }
            set(() => ({ lastActivityTime: Date.now() }))
        } catch (e) {
            console.error('saveSessionDelta failed', e)
            // do not throw; caller may show UI notification
        }
    },

    // Load session by id and hydrate local store
    loadSessionById: async (sessionId: string) => {
        try {
            const dto = await api.getSession(sessionId)
            if (!dto) throw new Error('session not found')
            set(() => ({
                currentSessionId: dto.id,
                messages: dto.messages.map(mapDtoToUi),
                isSessionSaved: true,
                sessionName: dto.name || `Session ${dto.id.substring(0, 8)}`,
                lastSavedMessageCount: dto.messages.length,
            }))
            try { localStorage.setItem('currentChatSessionId', dto.id) } catch { /* ignore */ }
        } catch (e) {
            console.error('loadSessionById failed', e)
            throw e
        }
    },

    // Delete a session by id; if it was the current one, reset local session
    deleteSessionById: async (sessionId: string) => {
        try {
            await api.deleteSession(sessionId)
            const current = get().currentSessionId
            if (current === sessionId) {
                // Reset to new ephemeral session
                set(() => ({
                    messages: [],
                    currentSessionId: newClientSessionId(),
                    isSessionSaved: false,
                    sessionName: 'New session',
                    lastSavedMessageCount: 0,
                }))
                try { localStorage.removeItem('currentChatSessionId') } catch { /* ignore */ }
            }
        } catch (e) {
            console.error('deleteSessionById failed', e)
            throw e
        }
    },
}))