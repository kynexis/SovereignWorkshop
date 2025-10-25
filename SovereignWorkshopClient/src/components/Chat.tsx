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
    const {
        isSessionSaved,
        isSending,
        currentSessionId,
        addDtoMessage,
        setLastActivityTime,
        updateMessage,
        removeMessage,
        setCurrentSessionId,
        setMessages,
        setIsSessionSaved,
        setSessionName,
        setLastSavedMessageCount,
        addUiMessage,
        resetSession
    } = useChatStore(state => ({
        isSessionSaved: state.isSessionSaved,
        isSending: state.isSending,
        currentSessionId: state.currentSessionId,
        addDtoMessage: state.addDtoMessage,
        setLastActivityTime: state.setLastActivityTime,
        updateMessage: state.updateMessage,
        removeMessage: state.removeMessage,
        setCurrentSessionId: state.setCurrentSessionId,
        setMessages: state.setMessages,
        setIsSessionSaved: state.setIsSessionSaved,
        setSessionName: state.setSessionName,
        setLastSavedMessageCount: state.setLastSavedMessageCount,
        addUiMessage: state.addUiMessage,
        resetSession: state.resetSession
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
                    const { currentSessionId, isSessionSaved, messages, lastSavedMessageCount } = useChatStore.getState();
                    if (sessionId === currentSessionId) {
                        if (!useChatStore.getState().messages.some(m => m.id === dto.id)) {
                            addDtoMessage(dto)
                        }
                        setLastActivityTime(Date.now())
                        if (!isSessionSaved) {
                            await handleSaveSession();
                        } else if (messages.length - lastSavedMessageCount >= MESSAGE_COUNT_AUTO_SAVE_THRESHOLD) {
                            await handleSaveSession();
                        }
                    }
                }
                const onMessageReceived = (user: string, message: string) => {
                    const m: UiMessage = { id: newId(), role: 'developer', text: `${user}: ${message}`, createdAt: new Date().toISOString(), doNotSummarize: true, isTransient: true }
                    addUiMessage(m)
                    setLastActivityTime(Date.now())
                }
                const onMessageUpdated = (dto: GhostChatMessageDto, sessionId: string) => {
                    if (sessionId === currentSessionId) {
                        updateMessage(dto.id, dto.contents[0]?.text ?? '')
                        setLastActivityTime(Date.now())
                    }
                }
                const onMessageDeleted = (messageId: string, sessionId: string) => {
                    if (sessionId === currentSessionId) {
                        removeMessage(messageId)
                        setLastActivityTime(Date.now())
                    }
                }

                await startHub(onMessageAdded, onMessageReceived, onMessageUpdated, onMessageDeleted)

                const lastSessionId = localStorage.getItem('currentChatSessionId')
                if (lastSessionId) {
                    try {
                        const session = await api.getSession(lastSessionId)
                        if (session) {
                            setCurrentSessionId(session.id)
                            setMessages(session.messages.map(mapDtoToUi))
                            setIsSessionSaved(true)
                            setSessionName(session.name || `Session ${session.id.substring(0, 8)}`)
                            setLastSavedMessageCount(session.messages.length);
                        } else {
                            localStorage.removeItem('currentChatSessionId')
                        }
                    } catch (e) {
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
            await sendChat(req);
        } catch (e: any) {
            console.error(e);
            let errorMessage = 'Upload or send failed.';
            if (e.response?.data?.error) {
                errorMessage = `Error: ${e.response.data.error}`;
            } else if (e.message) {
                errorMessage = `Error: ${e.message}`;
            }
            addUiMessage({ id: newId(), role: 'system', text: errorMessage, createdAt: new Date().toISOString(), doNotSummarize: true, isTransient: true });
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
            <ChatWindow />
            <MessageInput onSend={handleSend} disabled={isSending} />
        </div>
    )
}
