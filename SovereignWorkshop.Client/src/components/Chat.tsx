import React, { useEffect, useRef } from 'react'
import { useChatStore } from '../store/chatStore'
import { ChatHeader } from './ChatHeader'
import { ChatWindow } from './ChatWindow'
import { MessageInput } from './MessageInput'
import {getHub, startHub, stopHub} from '../services/hub'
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
        const syncGroup = async () => {
            const hub = getHub();
            if (hub.state === 'Connected' && currentSessionId) {
                console.log(`[SignalR] Joining group for session: ${currentSessionId}`);
                await hub.invoke('JoinSessionGroup', currentSessionId);
            }
        };
        void syncGroup();
    }, [currentSessionId]);

    useEffect(() => {
        if (hubInitialized.current) {
            return;
        }
        hubInitialized.current = true;

        const initHub = async () => {
            try {
                const onMessageAdded = async (dto: MessageDto, sessionId: string) => {
                    console.log('[SignalR] MessageAdded received:', dto);

                    const state = useChatStore.getState();

                    // Prevent duplicating the user's optimistic message
                    if (dto.semanticRole === 'User' && state.messages.some(m => m.id === dto.clientMessageId)) {
                        return;
                    }

                    // Cleanup streaming placeholder
                    useChatStore.setState((state) => ({
                        messages: state.messages.filter((m) => !m.id.startsWith('stream-active-'))
                    }));

                    useChatStore.getState().addDtoMessage(dto);
                    useChatStore.getState().setIsSending(false);
                };

                const onMessageReceived = (user: string, message: string) => {
                    console.log(`[SignalR] Legacy raw message from ${user}: ${message}`);
                };

                const onMessageUpdated = (dto: any, sessionId: string) => {
                    console.log('[SignalR] Message updated frame:', dto);
                };

                const onMessageDeleted = (messageId: string, sessionId: string) => {
                    useChatStore.getState().removeMessage(messageId);
                };

                const onInitializeStream = (sessionId: string) => {
                    console.log('[SignalR] Stream Initializing for session:', sessionId);
                    useChatStore.getState().initializeStreamLocal(sessionId);
                };

                const onReceiveToken = (token: string, sessionId: string) => {
                    console.log(`[SignalR] Token received for ${sessionId}: ${token}`);
                    useChatStore.getState().receiveTokenLocal(token, sessionId);
                };
                
                await startHub(
                    onMessageAdded,
                    onMessageReceived,
                    onMessageUpdated,
                    onMessageDeleted,
                    onInitializeStream,
                    onReceiveToken
                );

                console.log('SignalR framework connected successfully.');
            } catch (err) {
                console.error('SignalR structural binding failed:', err);
            }
        };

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

        // OPTIMISTIC SESSION ID: If there is no active session, create a prospective UUID now
        // so we can join its SignalR group before sending the message.
        const targetSessionId = currentSessionId || newId();
        const clientMessageId = newId();

        if (!currentSessionId) {
            const store = useChatStore.getState();
            store.setCurrentSessionId(targetSessionId);
            const hub = getHub();
            if (hub.state === 'Connected') {
                console.log(`[SignalR] Pre-joining optimistic group: ${targetSessionId}`);
                await hub.invoke('JoinSessionGroup', targetSessionId);
            }
        }

        // Optimistically add user message to UI
        const userMessage: UiMessage = {
            id: clientMessageId,
            role: 'user',
            text: text,
            createdAt: new Date().toISOString(),
            isTransient: false,
            doNotSummarize: false,
            raw: {
                id: clientMessageId,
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
            // Pass targetSessionId instead of currentSessionId
            const req = await buildCreateMessageRequest(text, attachments, targetSessionId, clientMessageId);
            const res = await sendChat(req) as ChatHubAck;

            if (res && res.sessionId) {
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
            setIsSending(false); // Only set false on actual error
        } finally {
            sendingCounterRef.current = Math.max(0, sendingCounterRef.current - 1);
            // Only stop the spinner if the counter hit zero and we aren't waiting for a stream
            // (Though usually counter is enough)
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
