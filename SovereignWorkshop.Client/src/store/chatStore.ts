import { create } from 'zustand'
import { UiMessage, MessageDto } from '../types/chat'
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
    codexContent: string | null
    // New: maps to hold streaming analysis text (keyed by clientMessageId)
    analysisByClientId: Record<string, string>
}

const initialState: ChatState = {
    messages: [],
    currentSessionId: null,
    isSessionSaved: false,
    sessionName: '',
    lastSavedMessageCount: 0,
    isSending: false,
    lastActivityTime: 0,
    codexContent: null,
    analysisByClientId: {}
}

export type ChatActions = {
    setMessages: (messages: UiMessage[]) => void
    addUiMessage: (message: UiMessage) => void
    addDtoMessage: (dto: MessageDto) => void
    setCurrentSessionId: (sessionId: string | null) => void
    setIsSessionSaved: (isSaved: boolean) => void
    setSessionName: (name: string) => void
    updateSessionSystemInstructions: (sessionId: string, systemInstructions: string | null) => Promise<boolean>
    setLastSavedMessageCount: (count: number) => void
    setIsSending: (sending: boolean) => void
    setLastActivityTime: (time: number) => void
    setCodexContent: (content: string | null) => void
    resetSession: () => void
    updateMessage: (messageId: string, newText: string) => void
    updateMessagePartial: (clientMessageId: string | null, delta: string) => void
    appendAnalysisPartial: (clientMessageId: string | null, delta: string) => void
    clearAnalysis: (clientMessageId: string | null) => void
    updateMessageByClientMessageId: (clientMessageId: string, newId: string, newText: string, rawDto: MessageDto) => void
    removeMessage: (messageId: string) => void
    createAndSaveSessionFromCurrent: (name: string) => Promise<string | null>
}

export type ChatStore = ChatState & ChatActions

// Helper: parse timestamp into numeric ms safely
function parseTime(s?: string): number {
    const v = Date.parse(s ?? '');
    return Number.isFinite(v) ? v : 0;
}

// Helper: binary search to find insertion index for ascending createdAt numeric
function findInsertIndex(sorted: { createdAtNum: number }[], targetNum: number): number {
    let lo = 0, hi = sorted.length; // insert position in [0..len]
    while (lo < hi) {
        const mid = (lo + hi) >>> 1;
        if (sorted[mid].createdAtNum <= targetNum) {
            lo = mid + 1;
        } else {
            hi = mid;
        }
    }
    return lo;
}

export const useChatStore = create<ChatStore>((set, get) => ({
    ...initialState,
    analysisByClientId: {},

    // Update session-level system instructions on the server, and update local session DTO if needed.
    updateSessionSystemInstructions: async (sessionId: string, systemInstructions: string | null) => {
        try {
            await api.updateSessionSystemInstructions(sessionId, systemInstructions);
            // Optionally persist locally (you may want to expose the session object in the store;
            // here we keep things minimal and only log).
            console.debug('Session systemInstructions updated', sessionId, systemInstructions);
            return true;
        } catch (err) {
            console.error('Failed to update session system instructions', err);
            return false;
        }
    },
    setMessages: (messages) => {
        // convert messages to include numeric createdAt for faster comparisons
        const normalized = messages.map(m => ({ ...m, createdAtNum: parseTime(m.createdAt) }));
        normalized.sort((a, b) => a.createdAtNum - b.createdAtNum);
        // strip the helper field before storing (or keep, if you prefer)
        set({ messages: normalized.map(m => {
                const copy = { ...m } as any;
                delete copy.createdAtNum;
                return copy as UiMessage;
            })})
    },
    // optimized in-order insert for single UI message (no full resort)
    addUiMessage: (message) => set((state) => {
        try {
            const msgWithNum = { ...message, createdAtNum: parseTime(message.createdAt) } as any;
            const working = state.messages.slice() as any[];

            // If working is empty, push
            if (working.length === 0) {
                delete msgWithNum.createdAtNum;
                return { messages: [message] };
            }

            // Build an array of numeric timestamps for binary search; avoid reparsing by caching if you store createdAtNum
            const index = findInsertIndex(
                working.map((m: any) => ({ createdAtNum: parseTime(m.createdAt) })),
                msgWithNum.createdAtNum
            );

            // Insert at index
            working.splice(index, 0, message);
            return { messages: working };
        } catch (err) {
            // Fallback: append and resort
            const merged = [...state.messages, message];
            merged.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt));
            return { messages: merged };
        }
    }),
    // addDtoMessage should map dto -> UiMessage then insert in-order
    addDtoMessage: (dto) => set((state) => {
        try {
            const mapped = mapDtoToUi(dto);
            const mappedNum = parseTime(mapped.createdAt);
            const working = state.messages.slice() as any[];

            if (working.length === 0) {
                return { messages: [mapped] };
            }

            const index = findInsertIndex(
                working.map((m: any) => ({ createdAtNum: parseTime(m.createdAt) })),
                mappedNum
            );

            working.splice(index, 0, mapped);
            return { messages: working };
        } catch (err) {
            // Fallback to safe method
            const merged = [...state.messages, mapDtoToUi(dto)];
            merged.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt));
            return { messages: merged };
        }
    }),
    setCurrentSessionId: (sessionId) => set({ currentSessionId: sessionId }),
    setIsSessionSaved: (isSaved) => set({ isSessionSaved: isSaved }),
    setSessionName: (name) => set({ sessionName: name }),
    setLastSavedMessageCount: (count) => set({ lastSavedMessageCount: count }),
    setIsSending: (sending) => set({ isSending: sending }),
    setLastActivityTime: (time) => set({ lastActivityTime: time }),
    setCodexContent: (content) => set({ codexContent: content }),
    resetSession: () => set(initialState),
    updateMessage: (messageId, newText) =>
        set((state) => {
            const updated = state.messages.map((m) => (m.id === messageId ? { ...m, text: newText } : m))
            updated.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt))
            return { messages: updated }
        }),

    // Append analysis partials into dedicated map (does not alter main message text)
    appendAnalysisPartial: (clientMessageId: string | null, delta: string) =>
        set((state) => {
            if (!clientMessageId) return { analysisByClientId: state.analysisByClientId }
            const copy = { ...(state.analysisByClientId || {}) }
            copy[clientMessageId] = (copy[clientMessageId] ?? '') + (delta ?? '')
            return { analysisByClientId: copy }
        }),

    // Clear analysis buffer when stream completes or message finalized
    clearAnalysis: (clientMessageId: string | null) =>
        set((state) => {
            if (!clientMessageId) return { analysisByClientId: state.analysisByClientId }
            const copy = { ...(state.analysisByClientId || {}) }
            delete copy[clientMessageId]
            return { analysisByClientId: copy }
        }),

    // Append partial streaming text to the message identified by clientMessageId.
    // If the message does not exist yet, this is a no-op (the placeholder should be created by server broadcast).
    updateMessagePartial: (clientMessageId: string | null, delta: string) =>
        set((state) => {
            if (!clientMessageId) return { messages: state.messages }

            // Find the best target message to update:
            // 1) assistant placeholder with matching clientMessageId
            // 2) message whose id equals clientMessageId (fallback)
            // 3) any message with raw.clientMessageId matching (last resort)
            const idx = state.messages.findIndex(m =>
                m.role === 'assistant' && m.raw?.clientMessageId === clientMessageId
            );

            let updated: UiMessage[];
            if (idx !== -1) {
                // update that assistant message
                updated = state.messages.map((m, i) =>
                    i === idx ? { ...m, text: (m.text ?? '') + (delta ?? '') } : m
                );
            } else {
                // fallback: find by id === clientMessageId
                const idxById = state.messages.findIndex(m => m.id === clientMessageId);
                if (idxById !== -1) {
                    updated = state.messages.map((m, i) =>
                        i === idxById ? { ...m, text: (m.text ?? '') + (delta ?? '') } : m
                    );
                } else {
                    // last resort: any message with raw.clientMessageId
                    updated = state.messages.map((m) =>
                        (m.raw?.clientMessageId === clientMessageId)
                            ? { ...m, text: (m.text ?? '') + (delta ?? '') }
                            : m
                    );
                }
            }

            updated.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt))
            return { messages: updated }
        }),

    updateMessageByClientMessageId: (clientMessageId, newId, newText, rawDto) =>
        set((state) => {
            const updated = state.messages.map((m) =>
                (m.raw?.clientMessageId === clientMessageId)
                    ? { ...m, id: newId, text: newText, raw: rawDto }
                    : m
            )
            updated.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt))
            return { messages: updated }
        }),
    
    removeMessage: (messageId) =>
        set((state) => {
            const filtered = state.messages.filter((m) => m.id !== messageId)
            filtered.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt))
            return { messages: filtered }
        }),

    createAndSaveSessionFromCurrent: async (name: string) => {
    const store = get()
    try {
        const created = await api.createSession(name)
        set({ currentSessionId: created.id, isSessionSaved: true, sessionName: created.name })
        const dtoMessages: MessageDto[] = store.messages.map((m) => ({
            id: m.id,
            semanticRole: m.role === 'user' ? 'User' : m.role === 'assistant' ? 'Assistant' : 'User',
            contents: [{ text: m.text }],
            createdUtc: m.createdAt,
            isForModel: m.role === 'user' || m.role === 'assistant' || m.role === 'system' || m.role === 'tool',
            isTransient: m.role === 'system' || m.role === 'developer' || m.role === 'error' || m.role === 'diagnostics',
            doNotSummarize: m.role === 'system' || m.role === 'developer' || m.role === 'error' || m.role === 'tool' || m.role === 'notification' || m.role === 'diagnostics',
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
}))