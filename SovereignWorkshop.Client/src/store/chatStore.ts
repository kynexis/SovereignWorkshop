import { create } from 'zustand'
import { UiMessage, MessageDto, SessionCollectionLinkDto } from '../types/chat'
import { mapDtoToUi } from '../types/mappers'
import * as api from '../services/api'

export type ObserverQuestion = {
    sessionId: string
    question: string
}

export type ChatState = {
    messages: UiMessage[]
    currentSessionId: string | null
    isSessionSaved: boolean
    sessionName: string
    lastSavedMessageCount: number
    isSending: boolean
    lastActivityTime: number
    collectionContent: string | null
    linkedCollections: SessionCollectionLinkDto[]
    pendingQuestion: ObserverQuestion | null
    showHelpModal: boolean
}

const initialState: ChatState = {
    messages: [],
    currentSessionId: null,
    isSessionSaved: false,
    sessionName: '',
    lastSavedMessageCount: 0,
    isSending: false,
    lastActivityTime: 0,
    collectionContent: null,
    linkedCollections: [],
    pendingQuestion: null,
    showHelpModal: false,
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
    setCollectionContent: (content: string | null) => void
    setLinkedCollections: (links: SessionCollectionLinkDto[]) => void
    fetchLinkedCollections: (sessionId: string) => Promise<void>
    resetSession: () => void
    removeMessage: (messageId: string) => void
    replaceMessageWithDto: (messageId: string, dto: MessageDto) => void
    updateOptimisticMessage: (dto: MessageDto) => void
    removeMessagePair: (userId: string) => { removedUser: UiMessage | null; removedAssistant: UiMessage | null }
    createAndSaveSessionFromCurrent: (name: string) => Promise<string | null>
    initializeStreamLocal: (sessionId: string) => void
    receiveTokenLocal: (token: string, sessionId: string) => void
    receiveThinkingTokenLocal: (token: string, sessionId: string) => void
    updateStreamStatus: (status: string) => void
    setPendingQuestion: (q: ObserverQuestion | null) => void
    clearPendingQuestion: () => void
    setShowHelpModal: (show: boolean) => void
    refreshSession: (sessionId: string) => Promise<void>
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
        // Skip if message already exists (prevents SignalR + stream double-delivery)
        if (state.messages.some(m => m.id === dto.id)) {
            return state;
        }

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
            const mapped = mapDtoToUi(dto);
            const merged = [...state.messages, mapped];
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
    setCollectionContent: (content) => set({ collectionContent: content }),
    setLinkedCollections: (links) => set({ linkedCollections: links }),
    fetchLinkedCollections: async (sessionId) => {
        try {
            const links = await api.getLinkedCollections(sessionId);
            set({ linkedCollections: links });
        } catch (err) {
            console.error('Failed to fetch linked collections', err);
        }
    },
    resetSession: () => set(initialState),
    removeMessage: (messageId) =>
        set((state) => {
            const filtered = state.messages.filter((m) => m.id !== messageId)
            filtered.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt))
            return { messages: filtered }
        }),

    replaceMessageWithDto: (messageId, dto) =>
        set((state) => {
            const mapped = mapDtoToUi(dto);
            const oldMsg = state.messages.find(m => m.id === messageId);

            // Carry over existing thinking content if it was present locally
            if (oldMsg?.thinkingContent && !mapped.thinkingContent) {
                mapped.thinkingContent = oldMsg.thinkingContent;
            }

            const updated = state.messages.map((m) => (m.id === messageId ? mapped : m));
            updated.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt));
            return { messages: updated };
        }),

    updateOptimisticMessage: (dto) =>
        set((state) => {
            const mapped = mapDtoToUi(dto);
            const oldMsg = state.messages.find(m => m.id === dto.clientMessageId);

            // Carry over thinking content during optimistic resolution
            if (oldMsg?.thinkingContent && !mapped.thinkingContent) {
                mapped.thinkingContent = oldMsg.thinkingContent;
            }

            const updated = state.messages.map((m) =>
                m.id === dto.clientMessageId ? mapped : m
            );
            updated.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt));
            return { messages: updated };
        }),

    removeMessagePair: (userId) => {
        const state = get();
        const userIdx = state.messages.findIndex((m) => m.id === userId);
        if (userIdx === -1) return { removedUser: null, removedAssistant: null };

        // Find the next assistant message after the user message
        let assistantIdx = -1;
        for (let i = userIdx + 1; i < state.messages.length; i++) {
            if (state.messages[i].role === 'assistant') {
                assistantIdx = i;
                break;
            }
        }

        const removedUser = state.messages[userIdx];
        const removedAssistant = assistantIdx !== -1 ? state.messages[assistantIdx] : null;

        let filtered = state.messages.filter((_, i) => i !== userIdx);
        if (assistantIdx !== -1) {
            const adjustedIdx = assistantIdx > userIdx ? assistantIdx - 1 : assistantIdx;
            filtered = filtered.filter((_, i) => i !== adjustedIdx);
        }
        filtered.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt));
        set({ messages: filtered });

        return { removedUser, removedAssistant };
    },

    initializeStreamLocal: (sessionId: string) =>
        set((state) => {
            // Check if there's already a transient placeholder
            if (state.messages.some(m => m.isTransient && m.id.startsWith('stream-active-'))) {
                return state;
            }

            const streamPlaceholder: UiMessage = {
                id: `stream-active-${Date.now()}`,
                role: 'assistant',
                text: '',
                createdAt: new Date().toISOString(),
                isTransient: true,
                doNotSummarize: true
            };

            // Explicitly return a new array to trigger React reactivity
            return {
                messages: [...state.messages, streamPlaceholder]
            };
        }),

    receiveTokenLocal: (token: string, sessionId: string) =>
        set((state) => {
            const streamMsgIdx = state.messages.findIndex(m => m.isTransient && m.id.startsWith('stream-active-'));
            if (streamMsgIdx === -1) return state; // Return original state if no update

            const updatedMessages = [...state.messages];
            const targetMsg = updatedMessages[streamMsgIdx];

            updatedMessages[streamMsgIdx] = {
                ...targetMsg,
                text: (targetMsg.text ?? '') + token
            };

            return { messages: updatedMessages };
        }),

    receiveThinkingTokenLocal: (token: string, sessionId: string) =>
        set((state) => {
            const streamMsgIdx = state.messages.findIndex(m => m.isTransient && m.id.startsWith('stream-active-'));
            if (streamMsgIdx === -1) return state;

            const updatedMessages = [...state.messages];
            const targetMsg = updatedMessages[streamMsgIdx];

            updatedMessages[streamMsgIdx] = {
                ...targetMsg,
                thinkingContent: ((targetMsg as any).thinkingContent ?? '') + token
            };

            return { messages: updatedMessages };
        }),

    updateStreamStatus: (status: string) =>
        set((state) => {
            const streamMsgIdx = state.messages.findIndex(m => m.isTransient && m.id.startsWith('stream-active-'));
            if (streamMsgIdx === -1) return state;

            const updatedMessages = [...state.messages];
            const targetMsg = updatedMessages[streamMsgIdx];

            updatedMessages[streamMsgIdx] = {
                ...targetMsg,
                text: status
            };

            return { messages: updatedMessages };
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
    setPendingQuestion: (q) => set({ pendingQuestion: q }),
    clearPendingQuestion: () => set({ pendingQuestion: null }),
    setShowHelpModal: (show) => set({ showHelpModal: show }),
    refreshSession: async (sessionId) => {
        try {
            const session = await api.getSession(sessionId);
            const uiMessages = (session.messages ?? []).map(mapDtoToUi);
            set({ messages: uiMessages });
        } catch (err) {
            console.error('Failed to refresh session', err);
        }
    },
}))