import * as signalR from '@microsoft/signalr'

const terminalHubUrl = import.meta.env.VITE_HUB_URL_TERMINAL || '/hubs/terminal'

let connection: signalR.HubConnection | null = null

export function getTerminalHub() {
    if (!connection) {
        connection = new signalR.HubConnectionBuilder()
            .withUrl(terminalHubUrl, {
                withCredentials: false,
                transport: signalR.HttpTransportType.WebSockets
            })
            .withAutomaticReconnect()
            .configureLogging(signalR.LogLevel.Warning)
            .build()

        connection.onreconnecting(() => {
            console.warn('[TerminalHub] Reconnecting...')
        })
        connection.onreconnected((id) => {
            console.info('[TerminalHub] Reconnected:', id)
        })
        connection.onclose(() => {
            console.info('[TerminalHub] Connection closed')
        })
    }
    return connection
}

export async function startTerminalHub(
    onTerminalWrite: (text: string) => void,
    onCompletion: (suggestions: string[]) => void,
    onPromptChanged: (prompt: string) => void,
    onNotification?: (message: string) => void
) {
    const conn = getTerminalHub()

    // Clear any existing handlers to prevent duplicate registrations on reconnect/remount
    conn.off('terminalWrite')
    conn.off('completion')
    conn.off('promptChanged')
    conn.off('notification')
    conn.off('DisplayQuestion')

    conn.on('terminalWrite', (text: string) => {
        onTerminalWrite(text)
    })

    conn.on('completion', (suggestions: string[]) => {
        onCompletion(suggestions)
    })

    conn.on('promptChanged', (prompt: string) => {
        onPromptChanged(prompt)
    })

    conn.on('notification', (message: string) => {
        onNotification?.(message)
    })

    conn.on('DisplayQuestion', async (targetSessionId: string, question: string) => {
        await conn.invoke('DisplayQuestion', targetSessionId, question)
    })

    // If the connection is already connecting or connected, do not start it again
    if (conn.state !== signalR.HubConnectionState.Disconnected) return

    let attempts = 5
    while (attempts > 0) {
        try {
            await conn.start()
            console.log('[TerminalHub] Connected.')
            return
        } catch (err) {
            // Guard: If the connection was intentionally stopped or replaced by a new
            // connection on remount, abort retrying immediately.
            if (conn !== connection) {
                return
            }

            console.warn(`[TerminalHub] Connection failed. Attempt ${6 - attempts} of 5.`)
            attempts--
            if (attempts === 0) {
                console.error('[TerminalHub] Connection failed.', err)
                throw err
            }

            await new Promise(resolve => setTimeout(resolve, 2000))

            // Guard: Check again after the timeout in case it was unmounted during the delay
            if (conn !== connection) {
                return
            }
        }
    }
}

export async function stopTerminalHub() {
    if (connection) {
        const connToStop = connection
        // Set connection to null synchronously so subsequent getTerminalHub() 
        // calls in the next mount phase correctly build a new instance.
        connection = null
        await connToStop.stop()
    }
}

export async function terminalSendInput(rawInput: string) {
    const conn = getTerminalHub()
    if (conn.state !== signalR.HubConnectionState.Connected) {
        throw new Error('TerminalHub not connected')
    }
    await conn.invoke('SendInput', rawInput)
}

export async function terminalRequestCompletion(buffer: string) {
    const conn = getTerminalHub()
    if (conn.state !== signalR.HubConnectionState.Connected) {
        throw new Error('TerminalHub not connected')
    }
    await conn.invoke('RequestCompletion', buffer)
}

export async function terminalJoinSession(sessionId: string) {
    const conn = getTerminalHub()
    if (conn.state !== signalR.HubConnectionState.Connected) {
        throw new Error('TerminalHub not connected')
    }
    await conn.invoke('JoinSession', sessionId)
}