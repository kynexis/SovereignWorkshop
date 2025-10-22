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

export async function startHub() {
  const conn = getHub()
  if (conn.state === signalR.HubConnectionState.Connected) return conn
  await conn.start()
  return conn
}

export async function stopHub() {
  if (connection) await connection.stop()
}
