import React, { useEffect, useMemo, useRef, useCallback } from 'react';
import { MonacoEditorReactComp } from '@typefox/monaco-editor-react';
import { configureDefaultWorkerFactory } from 'monaco-languageclient/workerFactory';
import type { MonacoVscodeApiConfig } from 'monaco-languageclient/vscodeApiWrapper';
import type { EditorAppConfig } from 'monaco-languageclient/editorApp';
import type { EditorApp } from 'monaco-languageclient/editorApp';
import '@codingame/monaco-vscode-csharp-default-extension';
import '@codingame/monaco-vscode-theme-defaults-default-extension';
import { useEditorStore } from '../store/editorStore';

export const MonacoEditor: React.FC = () => {
    const activeFile = useEditorStore(state => state.activeFile);
    const diskChangedFiles = useEditorStore(state => state.diskChangedFiles);
    const setDirty = useEditorStore(state => state.setDirty);
    const overwriteLocal = useEditorStore(state => state.overwriteLocal);
    const getFullUri = useEditorStore(state => state.getFullUri);

    const editorAppRef = useRef<EditorApp | null>(null);
    const isProgrammaticUpdate = useRef(false);
    const lastLoadedPathRef = useRef<string | null>(null);

    const vscodeApiConfig: MonacoVscodeApiConfig = useMemo(() => ({
        $type: 'extended',
        viewsConfig: {
            $type: 'EditorService',
        },
        userConfiguration: {
            json: JSON.stringify({
                'workbench.colorTheme': 'Default Dark Modern',
                'editor.wordBasedSuggestions': 'off',
            }),
        },
        monacoWorkerFactory: configureDefaultWorkerFactory,
    }), []);

    const initialEditorAppConfig: EditorAppConfig = useMemo(() => ({
        codeResources: {
            modified: {
                text: '// Select a file from the explorer to begin editing.\n',
                uri: 'file:///untitled/welcome',
                enforceLanguageId: 'plaintext',
            },
        },
        useDiffEditor: false,
        readOnly: true,
    }), []);

    const handleEditorStart = useCallback((editorApp?: EditorApp) => {
        if (editorApp) {
            editorAppRef.current = editorApp;
        }
    }, []);

    const handleTextChanged = useCallback((textContents: { modified?: string }) => {
        if (isProgrammaticUpdate.current) {
            isProgrammaticUpdate.current = false;
            return;
        }

        if (activeFile && textContents.modified !== undefined) {
            if (textContents.modified !== activeFile.content) {
                setDirty(activeFile.path, true);
            }
        }
    }, [activeFile, setDirty]);

    // File loading and reloading hook
    useEffect(() => {
        if (!activeFile || !editorAppRef.current) return;

        const currentPath = activeFile.path;
        const uri = getFullUri(currentPath);

        isProgrammaticUpdate.current = true;

        if (lastLoadedPathRef.current !== currentPath) {
            // SCENARIO 1: File Switch (URI changes)
            lastLoadedPathRef.current = currentPath;

            editorAppRef.current.updateCodeResources({
                modified: {
                    text: activeFile.content,
                    uri: uri,
                    enforceLanguageId: activeFile.language,
                },
            }).finally(() => {
                queueMicrotask(() => {
                    isProgrammaticUpdate.current = false;
                });
            });
        } else {
            // SCENARIO 2: Disk Reload / Refresh (Same URI)
            editorAppRef.current.updateCode({
                modified: activeFile.content,
            });
            isProgrammaticUpdate.current = false;
        }
    }, [activeFile?.path, activeFile?.lastModified, activeFile?.diskVersion]);

    // Periodic check: compare editor content with store content
    useEffect(() => {
        if (!activeFile) return;

        const interval = setInterval(() => {
            if (!editorAppRef.current) return;
            const editor = editorAppRef.current.getEditor();
            if (!editor) return;

            const currentContent = editor.getValue();
            if (currentContent !== activeFile.content && !isProgrammaticUpdate.current) {
                setDirty(activeFile.path, true);
            }
        }, 1000);

        return () => clearInterval(interval);
    }, [activeFile?.content, activeFile?.path, setDirty]);

    const hasDiskChanges = activeFile ? diskChangedFiles.has(activeFile.path) : false;

    return (
        <div style={{ height: '100%', width: '100%', display: 'flex', flexDirection: 'column', position: 'relative' }}>
            {hasDiskChanges && activeFile && (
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
                        onClick={() => overwriteLocal(activeFile!.path)}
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
            <div style={{ flex: 1, minHeight: 0 }}>
                <MonacoEditorReactComp
                    vscodeApiConfig={vscodeApiConfig}
                    editorAppConfig={initialEditorAppConfig}
                    // languageClientConfig={languageClientConfig} <-- Removed completely
                    onEditorStartDone={handleEditorStart}
                    onTextChanged={handleTextChanged}
                    style={{ height: '100%', width: '100%' }}
                />
            </div>
        </div>
    );
};