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
    onMessagePartial?: (sessionId: string, clientMessageId: string | null, delta: string) => void
) {
    const conn = getHub()

    // Register handlers
    conn.on('MessageAdded', onMessageAdded)
    conn.on('MessageReceived', onMessageReceived)
    conn.on('MessageUpdated', onMessageUpdated)
    conn.on('MessageDeleted', onMessageDeleted)
    // Partial streaming updates (delta chunks)
    if (onMessagePartial) {
        conn.on('MessagePartial', (sessionId: string, clientMessageId: string | null, delta: string) => {
            try {
                onMessagePartial(sessionId, clientMessageId, delta)
            } catch (err) {
                console.warn('onMessagePartial handler threw', err)
            }
        })
    }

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