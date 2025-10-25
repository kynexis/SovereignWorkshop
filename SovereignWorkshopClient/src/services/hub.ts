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
    await conn.start()
}

export async function stopHub() {
  if (connection) await connection.stop()
}
