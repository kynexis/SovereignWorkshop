import React, { useEffect, useRef } from 'react'
import { useChatStore } from '../../store/chatStore'
import { useTaskStore } from '../../store/taskStore'
import { ChatHeader } from './ChatHeader'
import { ChatWindow } from './ChatWindow'
import { MessageInput } from './MessageInput'
import { CommitPlanNotification } from './CommitPlanNotification'
import { ObserverQuestionModal } from './ObserverQuestionModal'
import { HelpModal } from './HelpModal'
import Live2DAvatar from './Live2DAvatar'
import {getHub, startHub, stopHub} from '../../services/hub'
import { sendChat, streamChat, buildCreateMessageRequest, deleteMessage, updateMessage } from '../../services/api'
import { useSettingsStore } from '../../store/settingsStore'
import { useCommitPlanStore } from '../../store/notificationStore'
import { speakAvatarBase64 } from './Live2DAvatar'
import type {MessageDto, UiMessage, ClientAttachment, ChatHubAck} from '../../types/chat'

async function tryDelete(sessionId: string, id: string): Promise<boolean> {
    try {
        await deleteMessage(sessionId, id);
        return true;
    } catch {
        return false;
    }
}

function newId() {
    return (typeof crypto !== 'undefined' && typeof (crypto as any).randomUUID === 'function')
        ? (crypto as any).randomUUID()
        : Math.random().toString(36).slice(2)
}

export default function Chat() {
    const { messages, isSessionSaved, isSending, currentSessionId, pendingQuestion, showHelpModal } = useChatStore(state => ({
        messages: state.messages,
        isSessionSaved: state.isSessionSaved,
        isSending: state.isSending,
        currentSessionId: state.currentSessionId,
        pendingQuestion: state.pendingQuestion,
        showHelpModal: state.showHelpModal,
    }))
    const setPendingQuestion = useChatStore(state => state.setPendingQuestion)
    const clearPendingQuestion = useChatStore(state => state.clearPendingQuestion)
    const setShowHelpModal = useChatStore(state => state.setShowHelpModal)
    const setCommitPlanResult = useCommitPlanStore(state => state.setCommitPlanResult)
    const ttsEnabled = useSettingsStore(state => state.ttsEnabled)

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

                    // Sync server-assigned ID onto the user's optimistic message
                    if (dto.semanticRole === 'User' && state.messages.some(m => m.id === dto.clientMessageId)) {
                        useChatStore.getState().updateOptimisticMessage(dto);
                        return;
                    }

                    // Tool messages during agentic streaming: add without disrupting the stream placeholder
                    if (dto.semanticRole === 'Tool') {
                        useChatStore.getState().addDtoMessage(dto);
                        return;
                    }

                    // Capture local thinking content from the placeholder before removing it
                    const streamMsg = state.messages.find(m => m.isTransient && m.id.startsWith('stream-active-'));
                    const savedThinking = streamMsg?.thinkingContent;

                    // Assistant/Error messages: finalize the streaming placeholder
                    useChatStore.setState((s) => ({
                        messages: s.messages.filter((m) => !m.id.startsWith('stream-active-'))
                    }));

                    // Merge accumulated thinking content into the final DTO's content parts
                    const finalDto: MessageDto = { ...dto };
                    if (savedThinking) {
                        finalDto.contents = (dto.contents ?? []).map((c, i) =>
                            i === 0 ? { ...c, thinkingText: savedThinking } : c
                        );
                        if (finalDto.contents.length === 0) {
                            finalDto.contents = [{ thinkingText: savedThinking }];
                        }
                    }

                    useChatStore.getState().addDtoMessage(finalDto);

                    const { streamingMode } = useSettingsStore.getState();
                    if (!streamingMode) {
                        useChatStore.getState().setIsSending(false);
                    }
                };

                const onMessageReceived = (user: string, message: string) => {
                    console.log(`[SignalR] Legacy raw message from ${user}: ${message}`);
                };

                const onMessageUpdated = (dto: MessageDto, sessionId: string) => {
                    console.log('[SignalR] Message updated:', dto.id);
                    useChatStore.getState().replaceMessageWithDto(dto.id, dto);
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
                    onReceiveToken,
                    (data) => {
                        console.log('[Chat] Commit plan complete:', data);
                        setCommitPlanResult({ type: 'success', ...data });
                    },
                    (error: string) => {
                        console.error('[Chat] Commit plan error:', error);
                        setCommitPlanResult({ type: 'error', error });
                    },
                    // Updated signature: receives WAV base64, metadata, assistant Id and chronological sequence index
                    (wavBase64: string, sampleRate: number, bitsPerSample: number, assistantId: string, index: number) => {
                        const currentTtsEnabled = useSettingsStore.getState().ttsEnabled;

                        console.log(`[SignalR Callback] Received chunk #${index} for assistant: ${assistantId}. length: ${wavBase64?.length ?? 0}`);

                        if (currentTtsEnabled) {
                            speakAvatarBase64(wavBase64, assistantId, index);
                        }
                    },
                    (task) => {
                        useTaskStore.getState().applySignalRUpdate(task);
                    },
                    (id) => {
                        useTaskStore.getState().applySignalRDelete(id);
                    },
                    (data) => {
                        console.log('[Chat] ObserverQuestion received:', data);
                        useChatStore.getState().setPendingQuestion({ sessionId: data.sessionId, question: data.question });
                    },
                    (data) => {
                        console.log('[Chat] ObserverAnswered, clearing modal for:', data.sessionId);
                        useChatStore.getState().clearPendingQuestion();
                    },
                    (data) => {
                        console.log('[Chat] ObserverDismissed, clearing modal for:', data.sessionId);
                        useChatStore.getState().clearPendingQuestion();
                    },
                    () => {
                        console.log('[Chat] ShowHelpModal triggered');
                        useChatStore.getState().setShowHelpModal(true);
                    },
                    (sessionId: string) => {
                        console.log('[Chat] SessionRefresh triggered for:', sessionId);
                        useChatStore.getState().refreshSession(sessionId);
                    }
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

    async function handleEditMessage(msgId: string, newText: string) {
        const store = useChatStore.getState();
        const msg = store.messages.find(m => m.id === msgId);
        if (!msg) return;

        // Update the message text in local state
        const updatedMsg: UiMessage = { ...msg, text: newText };
        store.replaceMessageWithDto(msgId, {
            ...msg.raw!,
            contents: msg.raw?.contents?.map((c, i) => i === 0 ? { ...c, text: newText } : c) ?? [{ text: newText }],
            updatedUtc: new Date().toISOString(),
        });

        // Persist to backend
        const sessionId = store.currentSessionId;
        if (sessionId) {
            const serverMsgId = msg.raw?.id || msgId;
            try {
                await updateMessage(sessionId, serverMsgId, newText);
            } catch (err) {
                console.error('Failed to persist message edit:', err);
            }
        }
    }

    async function handleRegenerateMessage(assistantMsgId: string) {
        const store = useChatStore.getState();
        const sessionId = store.currentSessionId;
        if (!sessionId) return;

        // Find the assistant message
        const assistantIdx = store.messages.findIndex(m => m.id === assistantMsgId);
        if (assistantIdx === -1) return;

        // Find the preceding user message
        let precedingUserIdx = -1;
        for (let i = assistantIdx - 1; i >= 0; i--) {
            if (store.messages[i].role === 'user') {
                precedingUserIdx = i;
                break;
            }
        }
        if (precedingUserIdx === -1) return;

        const precedingUser = store.messages[precedingUserIdx];
        const userText = precedingUser.text;

        // Collect all messages from the preceding user onward that need to be removed
        const messagesToRemove = store.messages.slice(precedingUserIdx);

        // Remove from backend (skip transient messages)
        for (const m of messagesToRemove) {
            const serverMsgId = m.raw?.id || m.id;
            if (serverMsgId && !m.isTransient) {
                try {
                    await tryDelete(sessionId, serverMsgId);
                } catch {
                    // ignore individual deletion failures
                }
            }
        }

        // Remove from local state
        for (const m of messagesToRemove) {
            store.removeMessage(m.id);
        }

        // Re-send the preceding user message to trigger regeneration with full history
        handleSend(userText, []);
    }

    async function handleDeleteMessage(msgId: string) {
        const store = useChatStore.getState();

        // Remove the pair from local state first for instant feedback
        const { removedUser, removedAssistant } = store.removeMessagePair(msgId);
        if (!removedUser) return;

        const sessionId = store.currentSessionId;
        if (!sessionId) return;

        // Delete both from backend (assistant first, then user)
        const assistantDeleted = removedAssistant?.raw?.id
            ? await tryDelete(sessionId, removedAssistant.raw.id)
            : true;
        const userDeleted = await tryDelete(sessionId, removedUser.raw?.id || removedUser.id);

        if (!userDeleted || !assistantDeleted) {
            // Re-add messages to UI in reverse order if deletion failed
            if (removedAssistant && !assistantDeleted) {
                store.addDtoMessage(removedAssistant.raw!);
            }
            if (!userDeleted) {
                store.addDtoMessage(removedUser.raw!);
            }
        }
    }

    async function handleSend(text: string, attachments: ClientAttachment[]) {
        const { setIsSending, currentSessionId, addUiMessage } = useChatStore.getState();
        const { settingsLoaded, streamingMode } = useSettingsStore.getState();

        if (!settingsLoaded) {
            addUiMessage({ id: newId(), role: 'diagnostics', text: "Settings are still loading, please wait...", createdAt: new Date().toISOString(), doNotSummarize: true, isTransient: true });
            return;
        }

        // Detect command input — skip optimistic user message + stream placeholder
        const isCommand = text.trim().startsWith('/');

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

        // Optimistically add user message to UI (skip for commands — they produce notification bubbles, not user messages)
        if (!isCommand) {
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
        }
        
        sendingCounterRef.current += 1
        if (sendingCounterRef.current === 1) setIsSending(true)
        try {
            // Pass targetSessionId instead of currentSessionId
            const req = await buildCreateMessageRequest(text, attachments, targetSessionId, clientMessageId);

            if (streamingMode) {
                let tokenBuffer = "";
                let lastUpdateTime = 0;
                const UPDATE_INTERVAL = 16;

                await streamChat(
                    req,
                    (item) => {
                        const store = useChatStore.getState();

                        // Normalize type to lowercase to avoid case-sensitivity issues
                        const itemType = item.type?.toLowerCase();

                        // 1. Handle Metadata/Ack first to ensure session context
                        if (itemType === 'ack' && item.ack) {
                            if (!isCommand) {
                                store.initializeStreamLocal(targetSessionId);
                            }
                            const res = item.ack as ChatHubAck;
                            store.setCurrentSessionId(res.sessionId);
                            store.setIsSessionSaved(true);
                            store.setSessionName(res.sessionName || `Session ${res.sessionId.substring(0, 8)}`);
                        }
                        // 2. Handle Tokens
                        else if (itemType === 'token' && item.token) {
                            // Optional: Log token arrivals for debugging
                            console.log(`[Stream] Token received: "${item.token}"`);

                            // Ensure bubble exists before we start buffering
                            if (!store.messages.some(m => m.isTransient && m.id.startsWith('stream-active-'))) {
                                store.initializeStreamLocal(targetSessionId);
                            }

                            tokenBuffer += item.token;

                            const now = Date.now();
                            if (now - lastUpdateTime > UPDATE_INTERVAL || lastUpdateTime === 0) {
                                store.receiveTokenLocal(tokenBuffer, targetSessionId);
                                tokenBuffer = "";
                                lastUpdateTime = now;
                            }
                        }
                        // 2a. Handle Thinking (reasoning) tokens
                        else if (itemType === 'thinking' && item.token) {
                            if (!store.messages.some(m => m.isTransient && m.id.startsWith('stream-active-'))) {
                                store.initializeStreamLocal(targetSessionId);
                            }
                            store.receiveThinkingTokenLocal(item.token, targetSessionId);
                        }
                        // 2b. Handle Status updates (e.g. "Using tools...")
                        else if (itemType === 'status' && item.token) {
                            store.updateStreamStatus(item.token);
                            if (item.archivedMessageIds && item.archivedMessageIds.length > 0) {
                                item.archivedMessageIds.forEach((id: string) => store.removeMessage(id));
                            }
                        }
                        // 2b. Handle Tool messages from agentic loop
                        else if (itemType === 'toolmessage' && item.message) {
                            store.addDtoMessage(item.message);
                        }
                        // 3. Handle Final Message (AssistantMessageAdded)
                        else if ((itemType === 'assistantmessageadded' || itemType === 'message') && item.message) {
                            // Capture accumulated text and thinking content from streaming placeholder
                            const streamMsg = store.messages.find(m => m.isTransient && m.id.startsWith('stream-active-'));
                            const savedThinking = streamMsg?.thinkingContent;
                            const savedText = streamMsg?.text;

                            // Cleanup placeholder BEFORE adding final DTO to avoid flicker
                            useChatStore.setState((state) => ({
                                messages: state.messages.filter((m) => !m.id.startsWith('stream-active-'))
                            }));

                            // Merge accumulated content onto the final assistant message
                            const finalDto: MessageDto = { ...item.message };
                            // Merge accumulated thinking content into content parts
                            if (savedThinking) {
                                finalDto.contents = (item.message.contents ?? []).map((c: any, i: number) =>
                                    i === 0 ? { ...c, thinkingText: savedThinking } : c
                                );
                                if (finalDto.contents.length === 0) {
                                    finalDto.contents = [{ thinkingText: savedThinking }];
                                }
                            }
                            // If server's final text is shorter than what was streamed (e.g. buffering gap),
                            // use the accumulated text to avoid content disappearing
                            if (savedText && savedText.length > (item.message.contents?.[0]?.text?.length ?? 0)) {
                                finalDto.contents = [{ ...finalDto.contents?.[0], text: savedText, thinkingText: finalDto.contents?.[0]?.thinkingText }];
                            }
                            store.addDtoMessage(finalDto);
                        }
                    },
                    () => {
                        // Flush remaining tokens on completion
                        if (tokenBuffer.length > 0) {
                            useChatStore.getState().receiveTokenLocal(tokenBuffer, targetSessionId);
                        }
                        useChatStore.getState().setIsSending(false);
                        sendingCounterRef.current = Math.max(0, sendingCounterRef.current - 1);
                    },
                    (err) => {
                        console.error("Streaming error:", err);
                        setIsSending(false);
                    }
                );
            } else {
                const res = await sendChat(req) as ChatHubAck;

                if (res && res.sessionId) {
                    const store = useChatStore.getState()
                    store.setCurrentSessionId(res.sessionId)
                    store.setIsSessionSaved(true)
                    store.setSessionName(res.sessionName || `Session ${res.sessionId.substring(0, 8)}`)
                    store.setLastSavedMessageCount(store.messages.length)
                }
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
        <div className="flex flex-col h-screen" style={{ position: 'relative' }}>
            <ChatHeader />
            <ChatWindow messages={messages} onEditMessage={handleEditMessage} onDeleteMessage={handleDeleteMessage} onRegenerateMessage={handleRegenerateMessage} />
            <MessageInput onSend={handleSend} disabled={isSending || pendingQuestion !== null} />
            <CommitPlanNotification />
            {ttsEnabled && <Live2DAvatar />}
            {pendingQuestion && (
                <ObserverQuestionModal
                    show={true}
                    sessionId={pendingQuestion.sessionId}
                    question={pendingQuestion.question}
                    onClose={clearPendingQuestion}
                />
            )}
            <HelpModal show={showHelpModal} onClose={() => setShowHelpModal(false)} />
        </div>
    )
}
