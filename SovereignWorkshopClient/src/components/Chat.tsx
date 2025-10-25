import React, { useEffect, useRef } from 'react'
import { useChatStore } from '../store/chatStore'
import { ChatWindow } from './ChatWindow'
import { MessageInput } from './MessageInput'
import { ChatHeader } from './ChatHeader'
import { buildCreateMessageRequest, sendChat } from '../services/api'
import { startHub, stopHub } from '../services/hub'
import * as api from '../services/api'
import type { GhostChatMessageDto, UiMessage, ClientAttachment } from '../types/chat'
import { mapDtoToUi } from '../types/mappers'

function newId() {
    return (typeof crypto !== 'undefined' && typeof (crypto as any).randomUUID === 'function')
        ? (crypto as any).randomUUID()
        : Math.random().toString(36).slice(2)
}

const MESSAGE_COUNT_AUTO_SAVE_THRESHOLD = 10;

export default function Chat() {
    const { messages, isSessionSaved, isSending, currentSessionId } = useChatStore(state => ({
        messages: state.messages,
        isSessionSaved: state.isSessionSaved,
        isSending: state.isSending,
        currentSessionId: state.currentSessionId,
    }))

    const sendingCounterRef = useRef(0)
    const hubInitialized = useRef(false)

    const handleSaveSession = async () => {
        await useChatStore.getState().saveSessionDelta()
    }

    const handleBeforeUnload = () => {
        const { isSessionSaved, currentSessionId, messages, lastSavedMessageCount } = useChatStore.getState();
        if (isSessionSaved && currentSessionId && messages.length > lastSavedMessageCount) {
            const newMessages = messages.slice(lastSavedMessageCount);
            if (newMessages.length > 0) {
                const messagesToSave: GhostChatMessageDto[] = newMessages.map(m => ({
                    id: m.id,
                    semanticRole: m.role === 'user' ? 'User' : m.role === 'assistant' ? 'Assistant' : m.role === 'tool' ? 'Tool' : 'System',
                    contents: [{ text: m.text }],
                    createdUtc: m.createdAt,
                    isForModel: m.role === 'user' || m.role === 'assistant' || m.role === 'tool',
                    isTransient: m.role === 'system' || m.role === 'developer' || m.role === 'tool',
                    doNotSummarize: m.role === 'system' || m.role === 'developer' || m.role === 'tool',
                }))
                try {
                    const url = `${import.meta.env.VITE_API_BASE_URL || ''}/api/Sessions/${currentSessionId}/messages`;
                    const payload = new Blob([JSON.stringify(messagesToSave)], { type: 'application/json' });
                    navigator.sendBeacon(url, payload);
                } catch (sendErr) {
                    console.warn('sendBeacon failed', sendErr);
                }
            }
        }
    };

    useEffect(() => {
        if (hubInitialized.current) {
            return;
        }
        hubInitialized.current = true;

        const initHub = async () => {
            try {
                const onMessageAdded = async (dto: GhostChatMessageDto, sessionId: string) => {
                    const store = useChatStore.getState();
                    if (sessionId === store.currentSessionId) {
                        if (!store.messages.some(m => m.id === dto.id)) {
                            store.addDtoMessage(dto)
                        }
                        store.setLastActivityTime(Date.now())
                        if (!store.isSessionSaved) {
                            await handleSaveSession();
                        } else if (store.messages.length - store.lastSavedMessageCount >= MESSAGE_COUNT_AUTO_SAVE_THRESHOLD) {
                            await handleSaveSession();
                        }
                    } else if (store.currentSessionId === null) {
                        // This is the first message of a new session, adopt the session ID
                        store.setCurrentSessionId(sessionId);
                        store.setIsSessionSaved(true);
                        if (!store.messages.some(m => m.id === dto.id)) {
                            store.addDtoMessage(dto)
                        }
                    }
                }
                const onMessageReceived = (user: string, message: string) => {
                    const store = useChatStore.getState();
                    const m: UiMessage = { id: newId(), role: 'developer', text: `${user}: ${message}`, createdAt: new Date().toISOString(), doNotSummarize: true, isTransient: true }
                    store.addUiMessage(m)
                    store.setLastActivityTime(Date.now())
                }
                const onMessageUpdated = (dto: GhostChatMessageDto, sessionId: string) => {
                    const store = useChatStore.getState();
                    if (sessionId === store.currentSessionId) {
                        store.updateMessage(dto.id, dto.contents[0]?.text ?? '')
                        store.setLastActivityTime(Date.now())
                    }
                }
                const onMessageDeleted = (messageId: string, sessionId: string) => {
                    const store = useChatStore.getState();
                    if (sessionId === store.currentSessionId) {
                        store.removeMessage(messageId)
                        store.setLastActivityTime(Date.now())
                    }
                }

                await startHub(onMessageAdded, onMessageReceived, onMessageUpdated, onMessageDeleted)

                const lastSessionId = localStorage.getItem('currentChatSessionId')
                if (lastSessionId) {
                    try {
                        const session = await api.getSession(lastSessionId)
                        if (session) {
                            const store = useChatStore.getState();
                            store.setCurrentSessionId(session.id)
                            store.setMessages(session.messages.map(mapDtoToUi))
                            store.setIsSessionSaved(true)
                            store.setSessionName(session.name || `Session ${session.id.substring(0, 8)}`)
                            try { localStorage.setItem('currentChatSessionId', session.id) } catch { /* ignore */ }
                            store.setLastSavedMessageCount(session.messages.length);
                        } else {
                            localStorage.removeItem('currentChatSessionId')
                        }
                    }
                    catch (e) {
                        console.error('Failed to load last session', e)
                        localStorage.removeItem('currentChatSessionId')
                    }
                }
            } catch (e) {
                console.error('Failed to start hub or manage session', e)
            }
        }

        void initHub()
        window.addEventListener('beforeunload', handleBeforeUnload)
        return () => {
            window.removeEventListener('beforeunload', handleBeforeUnload)
            stopHub()
        }
    }, [])

    async function handleSend(text: string, attachments: ClientAttachment[]) {
        const { setIsSending, currentSessionId } = useChatStore.getState();
        const clientMessageId = newId()
        sendingCounterRef.current += 1
        if (sendingCounterRef.current === 1) setIsSending(true)
        try {
            const req = await buildCreateMessageRequest(text, attachments, currentSessionId || undefined, clientMessageId);
            const res = await sendChat(req);

            // If server returned a sessionId, adopt it and mark session saved.
            if (res && res.sessionId && res.sessionId !== useChatStore.getState().currentSessionId) {
                const store = useChatStore.getState()
                store.setCurrentSessionId(res.sessionId)
                try { localStorage.setItem('currentChatSessionId', res.sessionId) } catch { /* ignore */ }
                store.setIsSessionSaved(true)
                store.setSessionName(res.sessionName || `Session ${res.sessionId.substring(0, 8)}`)
                store.setLastSavedMessageCount(store.messages.length)
            }

        } catch (e: any) {
            console.error(e);
            let errorMessage = 'Upload or send failed.';
            if (e.response?.data?.error) {
                errorMessage = `Error: ${e.response.data.error}`;
            } else if (e.message) {
                errorMessage = `Error: ${e.message}`;
            }
            useChatStore.getState().addUiMessage({ id: newId(), role: 'system', text: errorMessage, createdAt: new Date().toISOString(), doNotSummarize: true, isTransient: true });
        } finally {
            try {
                sendingCounterRef.current = Math.max(0, sendingCounterRef.current - 1);
                if (sendingCounterRef.current === 0) setIsSending(false);
            } catch {
                setIsSending(false);
            }
        }
    }

    return (
        <div className="flex flex-col h-screen">
            <ChatHeader />
            <ChatWindow messages={messages} />
            <MessageInput onSend={handleSend} disabled={isSending} />
        </div>
    )
}
