import React, { useEffect, useRef, useState } from 'react'
import { useChatStore } from '../store/chatStore'
import { ChatWindow } from './ChatWindow'
import { MessageInput } from './MessageInput'
import { ChatHeader } from './ChatHeader'
import { buildCreateMessageRequest, sendChat, createSession, getSession, updateSessionMetadata, appendMessagesToSession } from '../services/api'
import { getHub, startHub } from '../services/hub'
import type { GhostChatMessageDto, UiMessage, ClientAttachment } from '../types/chat'
import { mapDtoToUi } from '../types/mappers'

// Prefer crypto.randomUUID when available for collision-resistant ids; fall back to Math.random.
function newId() {
    return (typeof crypto !== 'undefined' && typeof (crypto as any).randomUUID === 'function')
        ? (crypto as any).randomUUID()
        : Math.random().toString(36).slice(2)
}

const MESSAGE_COUNT_AUTO_SAVE_THRESHOLD = 10; // Auto-save after 10 new messages

export default function Chat() {
    // Mutex to serialize saves and a counter to track concurrent sending/saving ops.
    const saveMutexRef = useRef(false)
    const sendingCounterRef = useRef(0)

    // Subscribe to derived store values used in render to avoid unresolved identifiers.
    const { isSessionSaved, isSending } = useChatStore(state => ({
        isSessionSaved: state.isSessionSaved,
        isSending: state.isSending,
    }))

    // Function to handle saving the session
    const handleSaveSession = async () => {
        await useChatStore.getState().saveSessionDelta()
    }

    useEffect(() => {
        let mounted = true
        // AbortController to cancel any in-flight work when component unmounts.
        const controller = new AbortController()
        const { signal } = controller

        async function initHub() {
            const { setCurrentSessionId, setMessages, setIsSessionSaved, setSessionName, resetSession, setLastActivityTime, addDtoMessage, addUiMessage, setLastSavedMessageCount, setIsConnecting } = useChatStore.getState();

            setIsConnecting(true)
            try {
                // Respect abort signal before starting long-running operations.
                if (signal.aborted) return
                const conn = await startHub()
                // store handler references so we can unsubscribe specifically on cleanup
                const onMessageAdded = async (dto: GhostChatMessageDto, sessionId: string, clientMessageId?: string) => {
                    const { currentSessionId, isSessionSaved, messages, lastSavedMessageCount } = useChatStore.getState();
                    if (sessionId === currentSessionId) {
                        // Avoid duplicate messages (by message id)
                        const storeAfter = useChatStore.getState()
                        if (!storeAfter.messages.some(m => m.id === dto.id?.toString?.() || m.id === dto.id)) {
                            addDtoMessage(dto)
                        }
                        setLastActivityTime(Date.now()) // Update last activity on new message

                        // After AI response, check if session needs to be saved
                        if (!isSessionSaved) {
                            if (!signal.aborted) await handleSaveSession(); // Save the ephemeral session
                        } else if (messages.length - lastSavedMessageCount >= MESSAGE_COUNT_AUTO_SAVE_THRESHOLD) {
                            if (!signal.aborted) await handleSaveSession(); // Auto-save based on message count
                        }
                    }
                }
                const onMessageUpdated = (_dto: GhostChatMessageDto) => { /* optionally handle */ }
                const onMessageDeleted = (_id: string) => { /* optionally handle */ }
                const onMessageReceived = (user: string, message: string) => {
                    const m: UiMessage = { id: newId(), role: 'developer', text: `${user}: ${message}`, createdAt: new Date().toISOString(), doNotSummarize: true, isTransient: true }
                    addUiMessage(m)
                    setLastActivityTime(Date.now()) // Update last activity on new message
                }
                conn.on('MessageAdded', onMessageAdded)
                conn.on('MessageUpdated', onMessageUpdated)
                conn.on('MessageDeleted', onMessageDeleted)
                conn.on('MessageReceived', onMessageReceived)

                // Session initialization
                let sessionToLoad = useChatStore.getState().currentSessionId;
                if (!sessionToLoad) {
                    try { sessionToLoad = localStorage.getItem('currentChatSessionId') } catch { sessionToLoad = null }
                }

                if (sessionToLoad) {
                    try {
                        if (signal.aborted) return
                        const session = await getSession(sessionToLoad)
                        if (session) {
                            setCurrentSessionId(session.id)
                            setMessages(session.messages.map(mapDtoToUi))
                            setIsSessionSaved(true)
                            setSessionName(session.name || `Session ${session.id.substring(0, 8)}`)
                            try { localStorage.setItem('currentChatSessionId', session.id) } catch { /* ignore */ }
                            setLastSavedMessageCount(session.messages.length); // Set initial saved message count
                        } else {
                            // Session not found on backend, start a new ephemeral one
                            resetSession()
                            try { localStorage.removeItem('currentChatSessionId') } catch { /* ignore */ }
                        }
                    } catch (e) {
                        console.error('Failed to load session, starting new one', e)
                        resetSession()
                        try { localStorage.removeItem('currentChatSessionId') } catch { /* ignore */ }
                    }
                } else {
                    // No session ID, start a new ephemeral one
                    resetSession()
                    try { localStorage.removeItem('currentChatSessionId') } catch { /* ignore */ }
                }
                setLastActivityTime(Date.now()) // Initial activity time
            } catch (e) {
                console.error('Failed to start hub or manage session', e)
            } finally {
                if (mounted) setIsConnecting(false)
            }
        }

        initHub()
        return () => {
            mounted = false
            // Abort any in-flight async work that respects the signal.
            try { controller.abort() } catch { /* ignore */ }
            const conn = getHub()
            // Unsubscribe handlers; best-effort cleanup.
            try {
                if (conn) {
                    conn.off('MessageAdded'); conn.off('MessageUpdated'); conn.off('MessageDeleted'); conn.off('MessageReceived')
                }
            } catch (err) {
                console.warn('Failed to remove hub handlers on cleanup', err)
            }
        }
    }, []) // Empty dependency array

    // Window unload / disconnect auto-save
    useEffect(() => {
        // beforeunload handler must be synchronous. Build payload and use navigator.sendBeacon synchronously.
        const handleBeforeUnload = () => {
            // Re-fetch the latest state directly from the store inside the handler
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
                                                                                                                    }));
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

        window.addEventListener('beforeunload', handleBeforeUnload)
        return () => {
            window.removeEventListener('beforeunload', handleBeforeUnload)
        }
    }, [])

    async function handleSend(text: string, attachments: ClientAttachment[]) {
        const { addUiMessage, setLastActivityTime, setIsSending, isSessionSaved, currentSessionId, messages, lastSavedMessageCount } = useChatStore.getState();

        // Generate a stable client correlation id for this user message
        const clientMessageId = newId()

        // increment sending counter and set global sending if this is the first
        sendingCounterRef.current += 1
        if (sendingCounterRef.current === 1) setIsSending(true)

        try {
            // Build request including attachment bookmarks, the current session id and clientMessageId
            const req = await buildCreateMessageRequest(text, attachments, currentSessionId || undefined, clientMessageId);
            // sendChat will trigger server-side logic, which will then broadcast messages via SignalR
            await sendChat(req);

            // The UI will now update exclusively via the SignalR 'onMessageAdded' handler.
            // This avoids message duplication and creates a single source of truth.

        } catch (e: any) {
            console.error(e);
            let errorMessage = 'Upload or send failed.';
            if (e.response && e.response.data && e.response.data.error) {
                errorMessage = `Error: ${e.response.data.error}`;
            } else if (e.message) {
                errorMessage = `Error: ${e.message}`;
            }
            // Since optimistic UI is removed, we need a way to show errors.
            // We can add a temporary system message to the UI.
            useChatStore.getState().addUiMessage({ id: newId(), role: 'system', text: errorMessage, createdAt: new Date().toISOString(), doNotSummarize: true, isTransient: true });
        } finally {
            // decrement sending counter and clear global sending only when no other ops remain
            try {
                sendingCounterRef.current = Math.max(0, sendingCounterRef.current - 1);
                if (sendingCounterRef.current === 0) setIsSending(false);
            } catch {
                setIsSending(false);
            }
        }
    }

    const handleDiscardSession = () => {
        if (window.confirm('Are you sure you want to discard the current session and start a new one?')) {
            // resetSession is referenced from the store inside initHub; call via store to ensure availability
            useChatStore.getState().resetSession()
            try { localStorage.removeItem('currentChatSessionId') } catch { /* ignore */ }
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