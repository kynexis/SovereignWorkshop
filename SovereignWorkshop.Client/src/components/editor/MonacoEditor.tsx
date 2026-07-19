import React, { useEffect, useMemo, useRef, useCallback, useState } from 'react';
import { MonacoEditorReactComp } from '@typefox/monaco-editor-react';
import type { EditorAppConfig } from 'monaco-languageclient/editorApp';
import type { EditorApp } from 'monaco-languageclient/editorApp';
import * as monaco from 'monaco-editor';
import { KeyMod, KeyCode } from 'monaco-editor';
import { useEditorStore } from '../../store/editorStore';
import { lspManager } from '../../services/lspManager';
import { modelCache } from '../../services/modelCache';

const EDITOR_CONTAINER_STYLE: React.CSSProperties = { height: '100%', width: '100%' };

export const MonacoEditor: React.FC = () => {
    const activeTabPath = useEditorStore(state => state.activeTabPath);
    const diskChangedFiles = useEditorStore(state => state.diskChangedFiles);
    const markDirty = useEditorStore(state => state.markDirty);
    const overwriteLocal = useEditorStore(state => state.overwriteLocal);
    const getFullUri = useEditorStore(state => state.getFullUri);
    const activeFile = useEditorStore(state => state.activeFile);
    const saveFile = useEditorStore(state => state.saveFile);
    const saveAllDirtyFiles = useEditorStore(state => state.saveAllDirtyFiles);
    const targetLine = useEditorStore(state => state.targetLine);
    const clearTargetLine = useEditorStore(state => state.clearTargetLine);

    const editorAppRef = useRef<EditorApp | null>(null);
    const welcomeModelRef = useRef<monaco.editor.ITextModel | null>(null);
    const isProgrammaticUpdate = useRef(false);
    const commandsRegistered = useRef(false);

    const [isApiReady, setIsApiReady] = useState(lspManager.isStarted());

    useEffect(() => {
        if (isApiReady) return;

        const checkReady = () => {
            if (lspManager.isStarted()) {
                setIsApiReady(true);
                return true;
            }
            return false;
        };

        if (checkReady()) return;

        const timer = setInterval(() => {
            if (checkReady()) {
                clearInterval(timer);
            }
        }, 100);

        return () => clearInterval(timer);
    }, [isApiReady]);

    const initialEditorAppConfig: EditorAppConfig = useMemo(() => ({
        codeResources: {
            modified: {
                text: '// Select a file from the explorer to begin editing.\n',
                uri: 'file:///untitled/welcome',
                enforceLanguageId: 'plaintext',
            },
        },
        useDiffEditor: false,
        readOnly: false,
    }), []);

    const handleEditorStart = useCallback((editorApp?: EditorApp) => {
        if (editorApp) {
            editorAppRef.current = editorApp;
            const editor = editorApp.getEditor();
            if (editor) {
                welcomeModelRef.current = editor.getModel();

                // Register save commands once on the Monaco editor
                if (!commandsRegistered.current) {
                    commandsRegistered.current = true;
                    editor.addCommand(KeyMod.CtrlCmd | KeyCode.KeyS, () => {
                        const state = useEditorStore.getState();
                        if (state.activeTabPath) {
                            state.saveFile(state.activeTabPath);
                        }
                    });
                    editor.addCommand(KeyMod.CtrlCmd | KeyMod.Shift | KeyCode.KeyS, () => {
                        useEditorStore.getState().saveAllDirtyFiles();
                    });
                }
            }
        }
    }, []);

    // Tab switching — Option B: manual model management
    useEffect(() => {
        if (!isApiReady || !editorAppRef.current) return;

        const editor = editorAppRef.current.getEditor();
        if (!editor) return;

        let isActive = true;

        const switchTab = async () => {
            // No tabs open — restore welcome model
            if (!activeTabPath) {
                const currentModel = editor.getModel();
                if (currentModel && currentModel.uri.toString() !== 'file:///untitled/welcome') {
                    const outgoingUri = currentModel.uri.toString();
                    const viewState = editor.saveViewState();
                    if (viewState) {
                        modelCache.saveViewState(outgoingUri, viewState);
                    }
                }

                isProgrammaticUpdate.current = true;
                const welcomeUri = monaco.Uri.parse('file:///untitled/welcome');
                let welcomeModel = monaco.editor.getModel(welcomeUri);
                if (!welcomeModel) {
                    welcomeModel = monaco.editor.createModel(
                        '// Select a file from the explorer to begin editing.\n',
                        'plaintext',
                        welcomeUri
                    );
                }
                welcomeModelRef.current = welcomeModel;
                editor.setModel(welcomeModel);
                queueMicrotask(() => {
                    isProgrammaticUpdate.current = false;
                });
                return;
            }

            // Fetch the tab dynamically from state to avoid stale closures inside the async block
            const state = useEditorStore.getState();
            const tab = state.openTabs[activeTabPath];
            if (!tab) return;

            // Save view state of outgoing model
            const currentModel = editor.getModel();
            if (currentModel) {
                const currentUri = currentModel.uri.toString();
                if (currentUri !== 'file:///untitled/welcome') {
                    const viewState = editor.saveViewState();
                    if (viewState) {
                        modelCache.saveViewState(currentUri, viewState);
                    }
                }
            }

            // Dispose welcome model on first real file open
            if (welcomeModelRef.current) {
                welcomeModelRef.current.dispose();
                welcomeModelRef.current = null;
            }

            const uri = getFullUri(activeTabPath);
            isProgrammaticUpdate.current = true;

            // Wait for model to be created and written to VFS
            const model = await modelCache.getOrCreate(
                uri,
                tab.content,
                tab.language,
                () => {
                    if (!isProgrammaticUpdate.current) {
                        markDirty(activeTabPath, true);
                    }
                }
            );

            // Prevent race condition if user rapidly clicked through tabs
            if (!isActive) return;

            // Switch model on editor
            editor.setModel(model);

            // Restore saved view state
            const savedState = modelCache.getViewState(uri);
            if (savedState) {
                editor.restoreViewState(savedState);
            }

            // Restore editor focus so keyboard input works immediately
            editor.focus();

            queueMicrotask(() => {
                isProgrammaticUpdate.current = false;
            });
        };

        switchTab();

        return () => {
            isActive = false;
        };

    }, [isApiReady, activeTabPath, getFullUri, markDirty]);

    // Scroll to target line after tab switch
    useEffect(() => {
        if (!targetLine || !editorAppRef.current) return;
        const editor = editorAppRef.current.getEditor();
        if (!editor) return;

        const model = editor.getModel();
        if (!model) return;

        const clampedLine = Math.max(1, Math.min(targetLine, model.getLineCount()));
        editor.revealLineInCenter(clampedLine);
        const selection = new monaco.Selection(clampedLine, 1, clampedLine, 1);
        editor.setSelection(selection);
        editor.focus();
        clearTargetLine();
    }, [targetLine, clearTargetLine]);

    // Disk reload — only if tab is NOT dirty (protects unsaved edits)
    useEffect(() => {
        if (!activeTabPath || !activeFile) return;

        const state = useEditorStore.getState();
        const tab = state.openTabs[activeTabPath];
        if (!tab || tab.isDirty) return;

        const uri = getFullUri(activeTabPath);
        const model = modelCache.getByUri(uri);
        
        if (model && model.getValue() !== activeFile.content) {
            isProgrammaticUpdate.current = true;
            
            // Sync to VFS in background so LSP stays updated with disk, 
            // the Monaco model syncs automatically to the UI.
            modelCache.updateContent(uri, activeFile.content).catch(err => {
                 console.warn("Failed to sync updated content to VFS", err);
            });
            
            queueMicrotask(() => {
                isProgrammaticUpdate.current = false;
            });
        }
    }, [activeTabPath, activeFile?.content, activeFile?.diskVersion, getFullUri]);

    // Cleanup on unmount
    useEffect(() => {
        return () => {
            welcomeModelRef.current?.dispose();
            modelCache.disposeAll();
        };
    }, []);

    const hasDiskChanges = activeTabPath ? diskChangedFiles.has(activeTabPath) : false;

    if (!isApiReady) {
        return (
            <div style={{
                height: '100%', width: '100%',
                display: 'flex', alignItems: 'center', justifyContent: 'center',
                backgroundColor: '#1e1e1e', color: '#888', fontSize: 13
            }}>
                Initializing editor environment...
            </div>
        );
    }

    return (
        <div style={{ height: '100%', width: '100%', display: 'flex', flexDirection: 'column', position: 'relative' }}>
            {hasDiskChanges && activeTabPath && (
                <div style={{
                    display: 'flex', alignItems: 'center', justifyContent: 'center', gap: 12,
                    padding: '6px 16px',
                    backgroundColor: '#2d2d2d',
                    borderBottom: '1px solid #444',
                    fontSize: 12, color: '#cca700',
                }}>
                    <span>This file was modified on disk.</span>
                    <button
                        disabled
                        style={{
                            padding: '2px 10px', fontSize: 11,
                            backgroundColor: '#3c3c3c', color: '#666',
                            border: '1px solid #555', borderRadius: 3,
                            cursor: 'not-allowed',
                        }}
                        title="Coming soon"
                    >
                        Compare Changes
                    </button>
                    <button
                        onClick={() => overwriteLocal(activeTabPath!)}
                        style={{
                            padding: '2px 10px', fontSize: 11,
                            backgroundColor: '#0e639c', color: '#fff',
                            border: '1px solid #0e639c', borderRadius: 3,
                            cursor: 'pointer',
                        }}
                    >
                        Overwrite Local
                    </button>
                </div>
            )}
            <div style={{ position: 'absolute', top: 0, left: 0, right: 0, bottom: 0 }}>
                <MonacoEditorReactComp
                    editorAppConfig={initialEditorAppConfig}
                    onEditorStartDone={handleEditorStart}
                    style={EDITOR_CONTAINER_STYLE}
                />
            </div>
        </div>
    );
};