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

    conn.on('TerminalWrite', (text: string) => {
        onTerminalWrite(text)
    })

    conn.on('Completion', (suggestions: string[]) => {
        onCompletion(suggestions)
    })

    conn.on('PromptChanged', (prompt: string) => {
        onPromptChanged(prompt)
    })

    conn.on('Notification', (message: string) => {
        onNotification?.(message)
    })

    if (conn.state === signalR.HubConnectionState.Connected) return

    let attempts = 5
    while (attempts > 0) {
        try {
            await conn.start()
            console.log('[TerminalHub] Connected.')
            return
        } catch (err) {
            console.warn(`[TerminalHub] Connection failed. Attempt ${6 - attempts} of 5.`)
            attempts--
            if (attempts === 0) {
                console.error('[TerminalHub] Connection failed.', err)
                throw err
            }
            await new Promise(resolve => setTimeout(resolve, 2000))
        }
    }
}

export async function stopTerminalHub() {
    if (connection) {
        await connection.stop()
        connection = null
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
