import * as monaco from 'monaco-editor';
import * as vscode from 'vscode';
import 'vscode/localExtensionHost';

interface CachedModel {
    model: monaco.editor.ITextModel;
    viewState: monaco.editor.ICodeEditorViewState | null;
    changeListener: monaco.IDisposable | null;
}

export class ModelCacheManager {
    private cache = new Map<string, CachedModel>();

    /**
     * Get an existing model or create a new one.
     */
    async getOrCreate(
        uri: string,
        content: string,
        language: string,
        onContentChanged?: () => void
    ): Promise<monaco.editor.ITextModel> {
        let cached = this.cache.get(uri);
        if (cached) {
            return cached.model;
        }

        const parsedUri = monaco.Uri.parse(uri);

        // Write the file to VS Code's virtual file system.
        try {
            const vsUri = vscode.Uri.parse(uri);
            const encoder = new TextEncoder();
            await vscode.workspace.fs.writeFile(vsUri, encoder.encode(content));
        } catch (err) {
            console.warn('[ModelCache] Failed to write to VFS:', err);
        }

        const model = monaco.editor.createModel(content, language, parsedUri);

        let changeListener: monaco.IDisposable | null = null;
        if (onContentChanged) {
            changeListener = model.onDidChangeContent(() => {
                onContentChanged();
            });
        }

        cached = { model, viewState: null, changeListener };
        this.cache.set(uri, cached);
        return model;
    }

    /**
     * Get a model by URI without creating one.
     */
    getByUri(uri: string): monaco.editor.ITextModel | undefined {
        return this.cache.get(uri)?.model;
    }

    /**
     * Save the editor's view state.
     */
    saveViewState(uri: string, state: monaco.editor.ICodeEditorViewState): void {
        const cached = this.cache.get(uri);
        if (cached) {
            cached.viewState = state;
        }
    }

    /**
     * Get the saved view state.
     */
    getViewState(uri: string): monaco.editor.ICodeEditorViewState | null {
        return this.cache.get(uri)?.viewState ?? null;
    }

    /**
     * Update content and sync to VFS.
     */
    async updateContent(uri: string, content: string): Promise<void> {
        const cached = this.cache.get(uri);
        if (cached) {
            cached.model.setValue(content);
        }
        try {
            const vsUri = vscode.Uri.parse(uri);
            const encoder = new TextEncoder();
            await vscode.workspace.fs.writeFile(vsUri, encoder.encode(content));
        } catch (err) {}
    }

    /**
     * Dispose a model and delete it from the VFS.
     */
    dispose(uri: string): void {
        const cached = this.cache.get(uri);
        if (cached) {
            cached.changeListener?.dispose();
            cached.model.dispose();
            this.cache.delete(uri);
            
            try {
                const vsUri = vscode.Uri.parse(uri);
                Promise.resolve(vscode.workspace.fs.delete(vsUri)).catch(() => {});
            } catch (err) {}
        }
    }

    /**
     * Dispose all cached models.
     */
    disposeAll(): void {
        const uris = Array.from(this.cache.keys());

        const disposeBatch = () => {
            // Process a small batch (e.g., 5 files) per frame
            const batch = uris.splice(0, 5);
            for (const uri of batch) {
                this.dispose(uri);
            }

            if (uris.length > 0) {
                requestAnimationFrame(disposeBatch);
            }
        };

        disposeBatch();
    }

    /**
     * Get all cached URIs.
     */
    getUris(): string[] {
        return Array.from(this.cache.keys());
    }
}

export const modelCache = new ModelCacheManager();