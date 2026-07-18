import * as signalR from '@microsoft/signalr';
import { useEditorStore } from '../store/editorStore';
import { modelCache } from '../services/modelCache';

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
            useEditorStore.getState().onDiskChange(path);
        });

        connection.on('FileDeleted', (path: string) => {
            const store = useEditorStore.getState();
            if (store.openTabs[path]) {
                const uri = store.getFullUri(path);
                modelCache.dispose(uri);
                store.closeTab(path);
            }
            store.onFileDeleted(path);
        });

        connection.on('FileRenamed', (oldPath: string, newPath: string) => {
            const store = useEditorStore.getState();
            const oldUri = store.getFullUri(oldPath);
            const newUri = store.getFullUri(newPath);

            // Save and migrate view state
            const oldViewState = modelCache.getViewState(oldUri);
            if (oldViewState) {
                modelCache.saveViewState(newUri, oldViewState);
            }

            // Dispose old model (triggers LSP didClose for old path)
            modelCache.dispose(oldUri);

            // Update store — MonacoEditor will create new model for new path
            store.renameTab(oldPath, newPath);
            store.onFileRenamed(oldPath, newPath);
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
