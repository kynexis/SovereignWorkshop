import * as signalR from '@microsoft/signalr'

const hubUrl = import.meta.env.VITE_HUB_URL || '/hubs/chat'

let connection: signalR.HubConnection | null = null

export function getHub() {
    if (!connection) {
        connection = new signalR.HubConnectionBuilder()
            .withUrl(hubUrl, {
                withCredentials: false,
                transport: signalR.HttpTransportType.WebSockets
            })
            .withAutomaticReconnect()
            .configureLogging(signalR.LogLevel.Debug) // increase client logging to Debug
            .build()

        // Log connection lifecycle events for clearer diagnostics in the browser console
        connection.onreconnecting((err) => {
            console.warn('SignalR reconnecting', err)
        })
        connection.onreconnected((id) => {
            console.info('SignalR reconnected, connection id:', id)
        })
        connection.onclose((err) => {
            if (err) {
                console.error('SignalR connection closed with error:', err)
            } else {
                console.info('SignalR connection closed gracefully.')
            }
        })
    }
    return connection
}

export async function startHub(
    onMessageAdded: (dto: any, sessionId: string, clientMessageId?: string) => void,
    onMessageReceived: (user: string, message: string) => void,
    onMessageUpdated: (dto: any, sessionId: string) => void,
    onMessageDeleted: (messageId: string, sessionId: string) => void,
    onInitializeStream: (sessionId: string) => void,
    onReceiveToken: (token: string, sessionId: string) => void,
    onCommitPlanComplete?: (data: { blueprintId: string, masterObjective: string, isGrounded: boolean, milestoneCount: number, stepCount: number }) => void,
    onCommitPlanError?: (error: string) => void,
    onAudioReady?: (wavBase64: string, sampleRate: number, bitsPerSample: number, assistantId: string, index: number) => void,
    onTaskUpdated?: (task: any) => void,
    onTaskDeleted?: (id: string) => void,
    onObserverQuestion?: (data: { sessionId: string, question: string }) => void,
    onObserverAnswered?: (data: { sessionId: string }) => void,
    onObserverDismissed?: (data: { sessionId: string }) => void,
    onShowHelpModal?: () => void,
    onSessionRefresh?: (sessionId: string) => void
) {
    const conn = getHub()

    // Register passive event handlers for background synchronization
    conn.on('InitializeStream', (sessionId: string) => {
        console.log('[SignalR] Initializing new text stream chunk frame.');
        onInitializeStream(sessionId);
    });

    conn.on('ReceiveToken', (token: string, sessionId: string) => {
        onReceiveToken(token, sessionId);
    });

    conn.on('MessageAdded', (dto: any, sessionId: string, clientMessageId?: string) => {
        onMessageAdded(dto, sessionId, clientMessageId)
    })
    conn.on('MessageReceived', (user: string, message: string) => {
        onMessageReceived(user, message)
    })
    conn.on('MessageUpdated', (dto: any, sessionId: string) => {
        onMessageUpdated(dto, sessionId)
    })
    conn.on('MessageDeleted', (messageId: string, sessionId: string) => {
        onMessageDeleted(messageId, sessionId)
    })

    // Commit-plan events
    conn.on('CommitPlanComplete', (data: { blueprintId: string, masterObjective: string, isGrounded: boolean, milestoneCount: number, stepCount: number }) => {
        console.log('[SignalR] CommitPlanComplete received:', data);
        onCommitPlanComplete?.(data);
    });
    conn.on('CommitPlanError', (data: { error: string }) => {
        console.warn('[SignalR] CommitPlanError received:', data.error);
        onCommitPlanError?.(data.error);
    });

    conn.on('AudioReady', (wavBase64: string, sampleRate: number, bitsPerSample: number, assistantId: string, index: number) => {
        console.log('[SignalR] AudioReady received for message:', assistantId, 'index:', index);
        onAudioReady?.(wavBase64, sampleRate, bitsPerSample, assistantId, index);
    });

    // Task events
    conn.on('TaskUpdated', (task: any) => {
        onTaskUpdated?.(task);
    });
    conn.on('TaskDeleted', (id: string) => {
        onTaskDeleted?.(id);
    });

    // Observer question events
    conn.on('ObserverQuestion', (data: { sessionId: string, question: string }) => {
        console.log('[SignalR] ObserverQuestion received:', data);
        onObserverQuestion?.(data);
    });
    conn.on('ObserverAnswered', (data: { sessionId: string }) => {
        console.log('[SignalR] ObserverAnswered received:', data);
        onObserverAnswered?.(data);
    });
    conn.on('ObserverDismissed', (data: { sessionId: string }) => {
        console.log('[SignalR] ObserverDismissed received:', data);
        onObserverDismissed?.(data);
    });

    conn.on('ShowHelpModal', () => {
        console.log('[SignalR] ShowHelpModal received');
        onShowHelpModal?.();
    });

    conn.on('SessionRefresh', (sessionId: string) => {
        console.log('[SignalR] SessionRefresh received for:', sessionId);
        onSessionRefresh?.(sessionId);
    });

    if (conn.state === signalR.HubConnectionState.Connected) return

    // Add retry logic for development race conditions
    let attempts = 5;
    while (attempts > 0) {
        try {
            await conn.start();
            console.log("SignalR Connected.");
            return; // Success
        } catch (err) {
            console.warn(`SignalR connection failed. Attempt ${6 - attempts} of 5. Retrying in 2 seconds...`);
            attempts--;
            if (attempts === 0) {
                console.error("SignalR connection failed after multiple attempts.", err);
                throw err; // Rethrow after final attempt
            }
            await new Promise(resolve => setTimeout(resolve, 2000));
        }
    }
}

export async function stopHub() {
    if (connection) await connection.stop()
}

/**
 * Initiates an IAsyncEnumerable stream with the SignalR backend.
 * Returns an ISubscription object. Call `.dispose()` on it to abort the stream
 * (which propagates a CancellationToken immediately up to the server-side model generator).
 */
export async function streamChatViaHub(
    clientDto: any,
    callbacks: {
        onNext: (item: {
            type: string;
            token?: string;
            message?: any;
            ack?: any;
            clientMessageId?: string;
        }) => void;
        onComplete: () => void;
        onError: (err: any) => void;
    }
) {
    const conn = getHub()

    if (conn.state !== signalR.HubConnectionState.Connected) {
        try {
            await conn.start()
            console.log('SignalR started (streamChatViaHub fallback).')
        } catch (err) {
            console.error('Failed to start SignalR connection in streamChatViaHub.', err)
            throw err
        }
    }

    // Call .stream on the IAsyncEnumerable hub endpoint instead of invoking it
    const stream = conn.stream('StreamChat', clientDto)
    // Expose the subscription so the UI context can unsubscribe/dispose of it on demand
    return stream.subscribe({
        next: (item: any) => callbacks.onNext(item),
        complete: () => callbacks.onComplete(),
        error: (err: any) => callbacks.onError(err)
    })
}

// Keep legacy fallback for compatibility
export async function sendChatViaHub(clientDto: any) {
    const conn = getHub()
    if (conn.state !== signalR.HubConnectionState.Connected) {
        try {
            await conn.start()
            console.log('SignalR started (sendChatViaHub fallback).')
        } catch (err) {
            console.error('Failed to start SignalR connection in sendChatViaHub.', err)
            throw err
        }
    }

    const ack = await conn.invoke('SendChat', clientDto)
    return ack
}

export async function sendObserverAnswer(sessionId: string, answer: string) {
    const conn = getHub()
    await conn.invoke('SendObserverAnswer', sessionId, answer)
}

export async function dismissObserverQuestion(sessionId: string) {
    const conn = getHub()
    await conn.invoke('DismissObserverQuestion', sessionId)
}