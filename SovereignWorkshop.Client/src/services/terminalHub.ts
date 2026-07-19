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
    onPtyData: (base64: string) => void,
    onNotification?: (message: string) => void
) {
    const conn = getTerminalHub()

    conn.off('ptyData')
    conn.off('ptyExited')
    conn.off('notification')

    conn.on('ptyData', (base64: string) => {
        onPtyData(base64)
    })

    conn.on('ptyExited', (message: string) => {
        onPtyData?.('\r\n\x1b[1;33m' + message + '\x1b[0m\r\n')
    })

    conn.on('notification', (message: string) => {
        onNotification?.(message)
    })

    if (conn.state !== signalR.HubConnectionState.Disconnected) return

    let attempts = 5
    while (attempts > 0) {
        try {
            await conn.start()
            console.log('[TerminalHub] Connected.')
            return
        } catch (err) {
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

            if (conn !== connection) {
                return
            }
        }
    }
}

export async function stopTerminalHub() {
    if (connection) {
        const connToStop = connection
        connection = null
        await connToStop.stop()
    }
}

export async function terminalSendData(base64Data: string) {
    try {
        console.debug('[TerminalHub] Sending data:', {
            rawLength: base64Data?.length,
            payload: base64Data
        })

        const conn = getTerminalHub()
        if (conn.state !== signalR.HubConnectionState.Connected) {
            console.warn('[TerminalHub] Cannot send data, hub is not in Connected state.')
            return
        }
        await conn.invoke('SendData', base64Data)
    } catch (err) {
        console.error('[TerminalHub] SendData invocation failed:', err)
    }
}

export async function terminalResize(cols: number, rows: number) {
    try {
        const conn = getTerminalHub()
        if (conn.state !== signalR.HubConnectionState.Connected) {
            return // Ignore resizing attempts until connection is established
        }
        await conn.invoke('ResizeTerminal', cols, rows)
    } catch (err) {
        console.warn('[TerminalHub] Failed to send resize configuration:', err)
    }
}