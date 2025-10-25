import * as signalR from '@microsoft/signalr'

const hubUrl = import.meta.env.VITE_HUB_URL || '/hubs/chat'

let connection: signalR.HubConnection | null = null

export function getHub() {
  if (!connection) {
    connection = new signalR.HubConnectionBuilder()
      .withUrl(hubUrl, { withCredentials: false })
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.Information)
      .build()
  }
  return connection
}

export async function startHub(
    onMessageAdded: (dto: any, sessionId: string, clientMessageId?: string) => void,
    onMessageReceived: (user: string, message: string) => void,
    onMessageUpdated: (dto: any, sessionId: string) => void,
    onMessageDeleted: (messageId: string, sessionId: string) => void
) {
    const conn = getHub()

    // Register handlers
    conn.on('MessageAdded', onMessageAdded)
    conn.on('MessageReceived', onMessageReceived)
    conn.on('MessageUpdated', onMessageUpdated)
    conn.on('MessageDeleted', onMessageDeleted)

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
