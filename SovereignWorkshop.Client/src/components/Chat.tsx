import React, { useEffect, useRef } from 'react'
import { useChatStore } from '../store/chatStore'
import { ChatHeader } from './ChatHeader'
import { ChatWindow } from './ChatWindow'
import { MessageInput } from './MessageInput'
import { startHub, stopHub } from '../services/hub'
import { sendChat, buildCreateMessageRequest } from '../services/api'
import { useSettingsStore } from '../store/settingsStore'
import type {MessageDto, UiMessage, ClientAttachment, ChatHubAck} from '../types/chat'
import { mapDtoToUi } from '../types/mappers'

function newId() {
    return (typeof crypto !== 'undefined' && typeof (crypto as any).randomUUID === 'function')
        ? (crypto as any).randomUUID()
        : Math.random().toString(36).slice(2)
}

export default function Chat() {
    const { messages, isSessionSaved, isSending, currentSessionId } = useChatStore(state => ({
        messages: state.messages,
        isSessionSaved: state.isSessionSaved,
        isSending: state.isSending,
        currentSessionId: state.currentSessionId,
    }))

    const sendingCounterRef = useRef(0)
    const hubInitialized = useRef(false)

    useEffect(() => {
        if (hubInitialized.current) {
            return;
        }
        hubInitialized.current = true;

        const initHub = async () => {
            try {
                const onMessageAdded = async (dto: MessageDto, sessionId: string) => {
                    // DEBUG: log every MessageAdded received for troubleshooting rendering issues
                    console.debug('[Hub] MessageAdded received:', { id: dto.id, clientMessageId: dto.clientMessageId, sessionId, semanticRole: dto.semanticRole, contentsCount: dto.contents?.length });

                    const store = useChatStore.getState();

                    // If this is the first message of a new session, adopt the session ID
                    if (store.currentSessionId === null && sessionId) {
                        console.debug('[Hub] Adopting session id from first server message:', sessionId);
                        store.setCurrentSessionId(sessionId);
                        store.setIsSessionSaved(true);
                    }

                    // Only process messages for the current session
                    if (sessionId === store.currentSessionId) {
                        if (dto.clientMessageId) {
                            // Check if this is an update to an optimistically rendered message
                            const existingMessage = store.messages.find(m => m.raw?.clientMessageId === dto.clientMessageId);
                            if (existingMessage) {
                                console.debug('[Hub] Updating optimistic message by clientMessageId:', dto.clientMessageId, '-> server id', dto.id);
                                // Update the existing message with the server-generated ID and full DTO
                                const mapped = mapDtoToUi(dto);
                                store.updateMessageByClientMessageId(dto.clientMessageId, dto.id, mapped.text, dto);
                            } else if (!store.messages.some(m => m.id === dto.id)) {
                                console.debug('[Hub] Adding server message (no optimistic match) id:', dto.id);
                                // If not an optimistic update and not already in store, add it
                                store.addDtoMessage(dto);
                            } else {
                                console.debug('[Hub] Message already present by id:', dto.id);
                            }
                        } else if (!store.messages.some(m => m.id === dto.id)) {
                            console.debug('[Hub] Adding server message without clientMessageId (likely assistant) id:', dto.id);
                            // If no clientMessageId, and not already in store, add it (e.g., assistant message)
                            store.addDtoMessage(dto);
                            store.setLastSavedMessageCount(store.lastSavedMessageCount + 1);
                        } else {
                            console.debug('[Hub] Message without clientMessageId already present id:', dto.id);
                        }
                        store.setLastActivityTime(Date.now());
                    } else {
                        // DEBUG: message is for a different session than currently active
                        console.debug('[Hub] Ignoring MessageAdded for different session. messageSession:', sessionId, 'currentSession:', store.currentSessionId, 'messageId:', dto.id);
                    }
                }

                const onMessageReceived = (user: string, message: string) => {
                    const store = useChatStore.getState();
                    const m: UiMessage = { id: newId(), role: 'developer', text: `${user}: ${message}`, createdAt: new Date().toISOString(), doNotSummarize: true }
                    store.addUiMessage(m)
                    store.setLastActivityTime(Date.now())
                }

                const onMessageUpdated = (dto: MessageDto, sessionId: string) => {
                    const store = useChatStore.getState();
                    if (sessionId === store.currentSessionId) {
                        // Use the mapper to extract full concatenated text instead of only the first part
                        const mapped = mapDtoToUi(dto);
                        store.updateMessage(dto.id, mapped.text)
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

                // Partial streaming handler: append deltas to the optimistic assistant message by clientMessageId
                const onPartial = (sessionId: string, clientMessageId: string | null, delta: string) => {
                    const store = useChatStore.getState();
                    if (!store.currentSessionId) return;
                    if (sessionId !== store.currentSessionId) return;

                    // hub.ts may forward structured analysis envelope as a JSON string:
                    // JSON.stringify({ kind: 'analysis', text: '...' })
                    // Try to parse that and route to analysis buffer; otherwise treat as final/partial text.
                    try {
                        const parsed = JSON.parse(delta);
                        if (parsed && parsed.kind === 'analysis' && typeof parsed.text === 'string') {
                            store.appendAnalysisPartial(clientMessageId, parsed.text);
                            return;
                        }
                    } catch {
                        // not JSON => fall through to plain-text handling
                    }

                    // Default: append plain-text streaming chunk to the message final buffer
                    store.updateMessagePartial(clientMessageId, delta);
                }

                await startHub(onMessageAdded, onMessageReceived, onMessageUpdated, onMessageDeleted, onPartial)

            } catch (e) {
                console.error('Failed to start hub or manage session', e)
            }
        }

        void initHub()
        return () => {
            stopHub()
        }
    }, [])

    async function handleSend(text: string, attachments: ClientAttachment[]) {
        const { setIsSending, currentSessionId, addUiMessage, updateMessageByClientMessageId } = useChatStore.getState();
        const { settingsLoaded } = useSettingsStore.getState();

        if (!settingsLoaded) {
            addUiMessage({ id: newId(), role: 'diagnostics', text: "Settings are still loading, please wait...", createdAt: new Date().toISOString(), doNotSummarize: true, isTransient: true });
            return;
        }

        const clientMessageId = newId()

        // Optimistically add user message to UI
        const userMessage: UiMessage = {
            id: clientMessageId, // Use clientMessageId as a temporary ID
            role: 'user',
            text: text,
            createdAt: new Date().toISOString(),
            isTransient: false,
            doNotSummarize: false,
            raw: { // Add a raw DTO with clientMessageId for later matching
                id: clientMessageId, // Temporary ID
                semanticRole: 'User',
                contents: [{ text: text }],
                createdUtc: new Date().toISOString(),
                isForModel: true,
                isTransient: false,
                doNotSummarize: false,
                clientMessageId: clientMessageId,
            }
        };
        addUiMessage(userMessage);

        sendingCounterRef.current += 1
        if (sendingCounterRef.current === 1) setIsSending(true)
        try {
            const req = await buildCreateMessageRequest(text, attachments, currentSessionId || undefined, clientMessageId);
            const res = await sendChat(req) as ChatHubAck;

            // If server returned a sessionId, adopt it and mark session saved.
            if (res && res.sessionId && res.sessionId !== useChatStore.getState().currentSessionId) {
                const store = useChatStore.getState()
                store.setCurrentSessionId(res.sessionId)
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
            useChatStore.getState().addUiMessage({ id: newId(), role: 'error', text: errorMessage, createdAt: new Date().toISOString(), doNotSummarize: true, isTransient: false });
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
