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
    onReceiveToken: (token: string, sessionId: string) => void
) {
    const conn = getHub()

    // Register handlers
    // 1. Wire up the single-turn text chunk collectors
    conn.on('InitializeStream', (sessionId: string) => {
        console.log('[SignalR] Initializing new text stream chunk frame.');
        onInitializeStream(sessionId);
    });

    conn.on('ReceiveToken', (token: string, sessionId: string) => {
        onReceiveToken(token, sessionId);
    });

    // Keep your legacy event tracking hooks running alongside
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

// helper to invoke the SendChat hub method from other client code.
// Ensures the connection is started before invoking. This keeps the client-side send path purely SignalR.
export async function sendChatViaHub(clientDto: any) {
    const conn = getHub()
    // If not connected, start the connection. startHub normally registers handlers and starts the connection,
    // but in case caller invoked this before startHub completed, ensure connection is running.
    if (conn.state !== signalR.HubConnectionState.Connected) {
        try {
            await conn.start()
            console.log('SignalR started (sendChatViaHub fallback).')
        } catch (err) {
            console.error('Failed to start SignalR connection in sendChatViaHub.', err)
            throw err
        }
    }

    // Invoke the hub method implemented server-side: SendChat(ClientRequestDto)
    // The server returns a lightweight ack object { sessionId, sessionName, clientMessageId }
    const ack = await conn.invoke('SendChat', clientDto)
    return ack
}