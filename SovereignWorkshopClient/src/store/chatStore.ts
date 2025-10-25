import { create } from 'zustand'
import { UiMessage, GhostChatMessageDto } from '../types/chat'
import { mapDtoToUi } from '../types/mappers'
import * as api from '../services/api'

export type ChatState = {
    messages: UiMessage[]
    currentSessionId: string | null
    isSessionSaved: boolean
    sessionName: string
    lastSavedMessageCount: number
    isSending: boolean
    lastActivityTime: number
}

export type ChatActions = {
    setMessages: (messages: UiMessage[]) => void
    addUiMessage: (message: UiMessage) => void
    addDtoMessage: (dto: GhostChatMessageDto) => void
    setCurrentSessionId: (sessionId: string | null) => void
    setIsSessionSaved: (isSaved: boolean) => void
    setSessionName: (name: string) => void
    setLastSavedMessageCount: (count: number) => void
    setIsSending: (sending: boolean) => void
    setLastActivityTime: (time: number) => void
    resetSession: () => void
    updateMessage: (messageId: string, newText: string) => void
    removeMessage: (messageId: string) => void
    createAndSaveSessionFromCurrent: (name: string) => Promise<string | null>
    saveSessionDelta: () => Promise<void>
}

export type ChatStore = ChatState & ChatActions

const initialState: ChatState = {
    messages: [],
    currentSessionId: null,
    isSessionSaved: false,
    sessionName: '',
    lastSavedMessageCount: 0,
    isSending: false,
    lastActivityTime: 0,
}

export const useChatStore = create<ChatStore>((set, get) => ({
    ...initialState,
    setMessages: (messages) => set({ messages }),
    addUiMessage: (message) => set((state) => ({ messages: [...state.messages, message] })),
    addDtoMessage: (dto) => set((state) => ({ messages: [...state.messages, mapDtoToUi(dto)] })),
    setCurrentSessionId: (sessionId) => set({ currentSessionId: sessionId }),
    setIsSessionSaved: (isSaved) => set({ isSessionSaved: isSaved }),
    setSessionName: (name) => set({ sessionName: name }),
    setLastSavedMessageCount: (count) => set({ lastSavedMessageCount: count }),
    setIsSending: (sending) => set({ isSending: sending }),
    setLastActivityTime: (time) => set({ lastActivityTime: time }),
    resetSession: () => set(initialState),
    updateMessage: (messageId, newText) =>
        set((state) => ({
            messages: state.messages.map((m) => (m.id === messageId ? { ...m, text: newText } : m)),
        })),
    removeMessage: (messageId) =>
        set((state) => ({
            messages: state.messages.filter((m) => m.id !== messageId),
        })),

    createAndSaveSessionFromCurrent: async (name: string) => {
        const store = get()
        try {
            const created = await api.createSession(name)
            set({ currentSessionId: created.id, isSessionSaved: true, sessionName: created.name })
            try { localStorage.setItem('currentChatSessionId', created.id) } catch { /* ignore */ }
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
                set({ lastSavedMessageCount: store.messages.length })
            }
            return created.id
        } catch (e) {
            console.error('createAndSaveSessionFromCurrent failed', e)
            return null
        }
    },

    saveSessionDelta: async () => {
        const cur = get()
        if (cur.messages.length === cur.lastSavedMessageCount && cur.isSessionSaved) return
        try {
            if (!cur.isSessionSaved || !cur.currentSessionId) {
                const created = await api.createSession(cur.sessionName)
                set({ currentSessionId: created.id, isSessionSaved: true, sessionName: created.name })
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
                    set({ lastSavedMessageCount: cur.messages.length })
                }
            } else {
                const delta = cur.messages.slice(cur.lastSavedMessageCount)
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
                    set({ lastSavedMessageCount: cur.messages.length })
                }
            }
        } catch (e) {
            console.error('saveSessionDelta failed', e)
        }
    },
}))