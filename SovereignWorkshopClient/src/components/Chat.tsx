import React, { useEffect, useRef, useState } from 'react'
import { useChatStore } from '../store/chatStore'
import { ChatWindow } from './ChatWindow'
import { MessageInput } from './MessageInput'
import { buildCreateMessageRequest, sendChat, uploadAttachment, createSession, getSession, updateSessionMetadata, appendMessagesToSession } from '../services/api'
import { getHub, startHub } from '../services/hub'
import type { GhostChatMessageDto, UiMessage } from '../types/chat'
import { mapDtoToUi } from '../types/mappers'

// Prefer crypto.randomUUID when available for collision-resistant ids; fall back to Math.random.
function newId() {
    return (typeof crypto !== 'undefined' && typeof (crypto as any).randomUUID === 'function')
        ? (crypto as any).randomUUID()
        : Math.random().toString(36).slice(2)
}

const MESSAGE_COUNT_AUTO_SAVE_THRESHOLD = 10; // Auto-save after 10 new messages

export default function Chat() {
    const pendingBookmarksRef = useRef<string[]>([])

    // Mutex to serialize saves and a counter to track concurrent sending/saving ops.
    const saveMutexRef = useRef(false)
    const sendingCounterRef = useRef(0)

    // Subscribe to derived store values used in render to avoid unresolved identifiers.
    const { sessionName, isSessionSaved, isSending } = useChatStore(state => ({
        sessionName: state.sessionName,
        isSessionSaved: state.isSessionSaved,
        isSending: state.isSending,
    }))

    // Function to handle saving the session
    const handleSaveSession = async () => {
        const { currentSessionId, isSessionSaved, sessionName, messages, lastSavedMessageCount, setCurrentSessionId, setIsSessionSaved, setSessionName, setLastSavedMessageCount, setLastActivityTime, setIsSending } = useChatStore.getState();

        if (!currentSessionId) return

        // Prevent concurrent saves
        if (saveMutexRef.current) return
        saveMutexRef.current = true
        // increment sending counter and set global sending if this is the first
        sendingCounterRef.current += 1
        if (sendingCounterRef.current === 1) setIsSending(true)
        try {

            const messagesToSave: GhostChatMessageDto[] = messages.slice(lastSavedMessageCount).map(m => ({
                id: m.id,
                semanticRole: m.role === 'user' ? 'User' : 'Assistant',
                contents: [{ text: m.text }],
                createdUtc: m.createdAt,
                isForModel: true,
                isTransient: false,
                isSacred: false,
            }));

            if (!isSessionSaved) {
                // Create a new session on the backend
                const newSession = await createSession(sessionName)
                setCurrentSessionId(newSession.id)
                setIsSessionSaved(true)
                setSessionName(newSession.name)
                try { localStorage.setItem('currentChatSessionId', newSession.id) } catch { /* ignore */ }

                // Send all current messages to the newly created session
                await appendMessagesToSession(newSession.id, messagesToSave)
                setLastSavedMessageCount(messages.length);

            } else {
                // Only append new messages for existing sessions
                if (messagesToSave.length > 0) {
                    await appendMessagesToSession(currentSessionId, messagesToSave);
                    setLastSavedMessageCount(messages.length);
                }
            }
            setLastActivityTime(Date.now())
        } catch (e) {
            console.error('Failed to save session', e)
            // Optionally, show an error message to the user
        } finally {
            // decrement sending counter and clear global sending only when no other ops remain
            try {
                sendingCounterRef.current = Math.max(0, sendingCounterRef.current - 1)
                if (sendingCounterRef.current === 0) setIsSending(false)
            } finally {
                saveMutexRef.current = false
            }
        }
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
                        // Dedupe: if this assistant corresponds to a clientMessageId we created, remove the local 'thinking' placeholder.
                        if (clientMessageId) {
                            // remove any 'thinking' placeholder we added previously (id format: thinking-{clientMessageId})
                            const thinkingId = `thinking-${clientMessageId}`
                            const store = useChatStore.getState()
                            const hasThinking = store.messages.some(m => m.id === thinkingId)
                            if (hasThinking) {
                                // remove the placeholder before adding real message
                                store.setMessages(store.messages.filter(m => m.id !== thinkingId))
                            }
                        }

                        // Avoid duplicate assistant messages (by message id)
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
                    const m: UiMessage = { id: newId(), role: 'other', text: `${user}: ${message}`, createdAt: new Date().toISOString() }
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
                            setMessages(session.sessionData.messages.map(mapDtoToUi))
                            setIsSessionSaved(true)
                            setSessionName(session.name || `Session ${session.id.substring(0, 8)}`)
                            try { localStorage.setItem('currentChatSessionId', session.id) } catch { /* ignore */ }
                            setLastSavedMessageCount(session.sessionData.messages.length); // Set initial saved message count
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
            try {
                const { isSessionSaved, currentSessionId, messages, lastSavedMessageCount } = useChatStore.getState()
                if (isSessionSaved && currentSessionId && messages.length > lastSavedMessageCount) {
                    const newMessages = messages.slice(lastSavedMessageCount)
                    if (newMessages.length > 0) {
                        const messagesToSave: GhostChatMessageDto[] = newMessages.map(m => ({
                            id: m.id,
                            semanticRole: m.role === 'user' ? 'User' : 'Assistant',
                            contents: [{ text: m.text }],
                            createdUtc: m.createdAt,
                            isForModel: true,
                            isTransient: false,
                            isSacred: false,
                        }))
                        try {
                            // Use a Blob with explicit content-type for better interoperability
                            const payload = new Blob([JSON.stringify(messagesToSave)], { type: 'application/json' })
                            navigator.sendBeacon(`/api/Sessions/${currentSessionId}/messages`, payload)
                        } catch (sendErr) {
                            console.warn('sendBeacon failed', sendErr)
                        }
                    }
                }
            } catch (e) {
                // Best-effort: swallow to avoid blocking unload
                console.warn('beforeunload handler failed', e)
            }
        }

        window.addEventListener('beforeunload', handleBeforeUnload)
        return () => {
            window.removeEventListener('beforeunload', handleBeforeUnload)
        }
    }, [])

    async function handlePickFiles(files: FileList) {
        const uploads = Array.from(files)
        const results = await Promise.allSettled(uploads.map(uploadAttachment))
        const okIds = results
            .filter((r): r is PromiseFulfilledResult<Awaited<ReturnType<typeof uploadAttachment>>> => r.status === 'fulfilled')
            .map(r => r.value.Id)
        pendingBookmarksRef.current.push(...okIds)
    }

    async function handleSend(text: string) {
        const { addUiMessage, setLastActivityTime, setIsSending, isSessionSaved, currentSessionId, messages, lastSavedMessageCount } = useChatStore.getState();

        // Generate a stable client correlation id for this user message
        const clientMessageId = newId()

        // Add user message optimistically
        addUiMessage({ id: newId(), role: 'user', text, createdAt: new Date().toISOString() })
        setLastActivityTime(Date.now()) // Update last activity on user message

        // Add a "thinking" placeholder tied to this clientMessageId so we can replace/dedupe later.
        addUiMessage({ id: `thinking-${clientMessageId}`, role: 'assistant', text: 'Thinking…', createdAt: new Date().toISOString() })

        // increment sending counter and set global sending if this is the first
        sendingCounterRef.current += 1
        if (sendingCounterRef.current === 1) setIsSending(true)

        try {
            const bookmarks = pendingBookmarksRef.current.length ? [...pendingBookmarksRef.current] : undefined
            pendingBookmarksRef.current = []

            // Build request including attachment bookmarks, the current session id and clientMessageId
            const req = buildCreateMessageRequest(text, bookmarks, currentSessionId || undefined, clientMessageId)
            // sendChat may return reply and the echoed clientMessageId
            const res = await sendChat(req)

            // If server returned a sessionId, adopt it and mark session saved.
            if (res && res.sessionId && res.sessionId !== currentSessionId) {
                const { setCurrentSessionId, setIsSessionSaved, setLastSavedMessageCount, messages } = useChatStore.getState()
                setCurrentSessionId(res.sessionId)
                try { localStorage.setItem('currentChatSessionId', res.sessionId) } catch { /* ignore */ }
                setIsSessionSaved(true)
                setLastSavedMessageCount(messages.length)
            }

            // If the server returned an immediate reply, replace the thinking placeholder with the real assistant reply.
            if (res && typeof res.reply === 'string' && res.reply.length > 0) {
                // remove thinking placeholder then add assistant message
                const store = useChatStore.getState()
                store.setMessages(store.messages.filter(m => m.id !== `thinking-${clientMessageId}`))
                useChatStore.getState().addUiMessage({
                    id: newId(),
                    role: 'assistant',
                    text: res.reply,
                    createdAt: new Date().toISOString()
                })
            }

            // If server echoed clientMessageId, we keep it — hub broadcasts should include same id (handled in MessageAdded handler).
        } catch (e) {
            console.error(e)
            addUiMessage({ id: newId(), role: 'assistant', text: 'Upload or send failed.', createdAt: new Date().toISOString() })
        } finally {
            // decrement sending counter and clear global sending only when no other ops remain
            try {
                sendingCounterRef.current = Math.max(0, sendingCounterRef.current - 1)
                if (sendingCounterRef.current === 0) setIsSending(false)
            } catch {
                setIsSending(false)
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
            <ChatWindow />
            <MessageInput onSend={handleSend} onPickFiles={handlePickFiles} disabled={isSending} />
        </div>
    )
}