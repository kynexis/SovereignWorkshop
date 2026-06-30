import * as signalR from '@microsoft/signalr';
import { useEditorStore } from '../store/editorStore';

const hubUrl = import.meta.env.VITE_HUB_URL || '/hubs/editor';

let connection: signalR.HubConnection | null = null;

export function getEditorHub() {
    if (!connection) {
        connection = new signalR.HubConnectionBuilder()
            .withUrl(hubUrl, {
                withCredentials: false,
                transport: signalR.HttpTransportType.WebSockets,
            })
            .withAutomaticReconnect()
            .configureLogging(signalR.LogLevel.Warning)
            .build();

        connection.on('FileChanged', (path: string) => {
            console.log('[EditorHub] FileChanged received:', path);
            useEditorStore.getState().onDiskChange(path);
        });

        connection.on('FileDeleted', (path: string) => {
            const { activeFile } = useEditorStore.getState();
            if (activeFile && activeFile.path === path) {
                useEditorStore.setState({ activeFile: null });
            }
        });

        connection.on('FileRenamed', (oldPath: string, newPath: string) => {
            const { activeFile } = useEditorStore.getState();
            if (activeFile && activeFile.path === oldPath) {
                useEditorStore.setState({
                    activeFile: { ...activeFile, path: newPath },
                });
            }
        });

        connection.onreconnecting(() => {
            console.warn('[EditorHub] Reconnecting...');
        });

        connection.onreconnected((id) => {
            console.info('[EditorHub] Reconnected, connection id:', id);
        });

        connection.onclose((err) => {
            if (err) {
                console.error('[EditorHub] Connection closed with error:', err);
            }
        });
    }
    return connection;
}

export async function startEditorHub() {
    const conn = getEditorHub();
    if (conn.state === signalR.HubConnectionState.Connected) return;

    try {
        await conn.start();
        console.log('[EditorHub] Connected.');
    } catch (err) {
        console.warn('[EditorHub] Connection failed, retrying in 3s...', err);
        setTimeout(() => startEditorHub(), 3000);
    }
}

export async function stopEditorHub() {
    if (connection) {
        await connection.stop();
        connection = null;
    }
}
