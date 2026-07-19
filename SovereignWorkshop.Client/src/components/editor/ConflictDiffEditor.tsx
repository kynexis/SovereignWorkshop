import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { MonacoEditorReactComp } from '@typefox/monaco-editor-react';
import type { EditorAppConfig } from 'monaco-languageclient/editorApp';
import type { EditorApp } from 'monaco-languageclient/editorApp';
import { X, Check } from 'lucide-react';
import { useEditorStore } from '../../store/editorStore';
import { getGitConflicts, resolveConflict, type GitConflictEntry } from '../../services/gitApi';
import { lspManager } from '../../services/lspManager';

const EDITOR_CONTAINER_STYLE: React.CSSProperties = { height: '100%', width: '100%' };

function detectLanguage(path: string): string {
    const ext = path.split('.').pop()?.toLowerCase() || '';
    const langMap: Record<string, string> = {
        cs: 'csharp', ts: 'typescript', tsx: 'typescriptreact',
        js: 'javascript', jsx: 'javascriptreact', json: 'json',
        css: 'css', scss: 'scss', less: 'less', html: 'html',
        xml: 'xml', csproj: 'xml', sln: 'ini', props: 'xml',
        targets: 'xml', md: 'markdown', yaml: 'yaml', yml: 'yaml',
        sh: 'shell', ps1: 'powershell', bat: 'bat', cmd: 'bat',
        py: 'python', rb: 'ruby', go: 'go', rs: 'rust',
        java: 'java', kt: 'kotlin', swift: 'swift', sql: 'sql',
        graphql: 'graphql', gql: 'graphql', proto: 'protobuf',
        toml: 'toml', ini: 'ini', cfg: 'ini', env: 'ini',
        vue: 'vue', svelte: 'html', txt: 'plaintext', log: 'plaintext',
    };
    return langMap[ext] || 'plaintext';
}

const ConflictDiffEditor: React.FC = () => {
    const conflictPath = useEditorStore(state => state.conflictPath);
    const closeConflict = useEditorStore(state => state.closeConflict);
    const getFullUri = useEditorStore(state => state.getFullUri);

    const editorAppRef = useRef<EditorApp | null>(null);
    const [conflictData, setConflictData] = useState<GitConflictEntry | null>(null);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState<string | null>(null);
    const [resolving, setResolving] = useState(false);
    const [success, setSuccess] = useState<string | null>(null);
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
            if (checkReady()) clearInterval(timer);
        }, 100);
        return () => clearInterval(timer);
    }, [isApiReady]);

    useEffect(() => {
        if (!conflictPath) return;

        setLoading(true);
        setError(null);
        setSuccess(null);
        setConflictData(null);

        getGitConflicts()
            .then(resp => {
                const entry = resp.conflicts.find(c => c.path === conflictPath);
                if (entry) {
                    setConflictData(entry);
                    setError(null);
                } else {
                    setError(`Conflict not found for '${conflictPath}'. It may already be resolved.`);
                }
            })
            .catch(err => {
                setError(err.message || 'Failed to load conflicts');
            })
            .finally(() => setLoading(false));
    }, [conflictPath]);

    const editorAppConfig = useMemo((): EditorAppConfig | undefined => {
        if (!conflictData) return undefined;

        const language = detectLanguage(conflictData.path);
        const fileName = conflictData.path.split('/').pop() || conflictData.path;
        const oursUri = getFullUri(conflictData.path) + '.ours';
        const theirsUri = getFullUri(conflictData.path) + '.theirs';

        const oursText = conflictData.ours ?? '// (empty)\n';
        const theirsText = conflictData.theirs ?? '// (empty)\n';

        return {
            codeResources: {
                original: {
                    text: oursText,
                    uri: oursUri,
                    enforceLanguageId: language,
                },
                modified: {
                    text: theirsText,
                    uri: theirsUri,
                    enforceLanguageId: language,
                },
            },
            useDiffEditor: true,
            readOnly: true,
            editorOptions: {
                readOnly: true,
                minimap: { enabled: false },
                lineNumbersMinChars: 5,
                renderWhitespace: 'selection',
            },
            diffEditorOptions: {
                readOnly: true,
                renderSideBySide: true,
                ignoreTrimWhitespace: false,
                diffWordWrap: 'off',
                renderIndicators: true,
            },
        };
    }, [conflictData, getFullUri]);

    const handleEditorStart = useCallback((editorApp?: EditorApp) => {
        if (editorApp) {
            editorAppRef.current = editorApp;
        }
    }, []);

    const handleResolve = useCallback(async (resolution: 'ours' | 'theirs') => {
        if (!conflictPath || resolving) return;
        setResolving(true);
        setError(null);
        setSuccess(null);
        try {
            await resolveConflict(conflictPath, resolution);
            setSuccess(`Resolved as '${resolution}'`);
            setTimeout(() => {
                closeConflict();
            }, 800);
        } catch (err: any) {
            setError(err.message || 'Failed to resolve conflict');
        } finally {
            setResolving(false);
        }
    }, [conflictPath, resolving, closeConflict]);

    const handleClose = useCallback(() => {
        closeConflict();
    }, [closeConflict]);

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
            {(loading || error) && (
                <div style={{
                    padding: '8px 16px',
                    backgroundColor: '#2d2d2d',
                    borderBottom: '1px solid #444',
                    fontSize: 12,
                    color: error ? '#f48771' : '#888',
                    display: 'flex',
                    alignItems: 'center',
                    justifyContent: 'space-between',
                }}>
                    <span>{error || `Loading conflict for ${conflictPath}...`}</span>
                    <button
                        onClick={handleClose}
                        style={{
                            background: 'none',
                            border: 'none',
                            cursor: 'pointer',
                            padding: '2px 4px',
                            display: 'flex',
                            alignItems: 'center',
                        }}
                    >
                        <X size={14} color="#888" />
                    </button>
                </div>
            )}
            {conflictData && !loading && (
                <>
                    <div style={{
                        padding: '6px 16px',
                        backgroundColor: '#2d2d2d',
                        borderBottom: '1px solid #444',
                        fontSize: 12,
                        color: '#cccccc',
                        display: 'flex',
                        alignItems: 'center',
                        justifyContent: 'space-between',
                    }}>
                        <span>
                            <span style={{ color: '#e06c75', fontWeight: 600, marginRight: 8 }}>
                                CONFLICT
                            </span>
                            <span style={{ color: '#6796e6', marginRight: 8 }}>Ours</span>
                            <span style={{ color: '#888', marginRight: 8 }}>&#8594;</span>
                            <span style={{ color: '#6a9955', marginRight: 8 }}>Theirs</span>
                            <span style={{ color: '#888', marginLeft: 8 }}>|</span>
                            <span style={{ marginLeft: 8 }}>{conflictData.path}</span>
                        </span>
                        <button
                            onClick={handleClose}
                            style={{
                                background: 'none',
                                border: 'none',
                                cursor: 'pointer',
                                padding: '2px 4px',
                                display: 'flex',
                                alignItems: 'center',
                            }}
                            title="Close"
                        >
                            <X size={14} color="#888" />
                        </button>
                    </div>

                    {(error || success) && (
                        <div style={{
                            padding: '4px 16px',
                            fontSize: 12,
                            color: error ? '#f48771' : '#6a9955',
                            backgroundColor: error ? 'rgba(224, 108, 117, 0.1)' : 'rgba(106, 153, 85, 0.1)',
                            display: 'flex',
                            alignItems: 'center',
                            gap: 6,
                        }}>
                            {success && <Check size={12} />}
                            {error || success}
                        </div>
                    )}
                </>
            )}
            <div style={{ position: 'absolute', top: 0, left: 0, right: 0, bottom: 0 }}>
                <MonacoEditorReactComp
                    key={conflictPath}
                    editorAppConfig={editorAppConfig}
                    onEditorStartDone={handleEditorStart}
                    style={EDITOR_CONTAINER_STYLE}
                />
            </div>
            {conflictData && !loading && (
                <div style={{
                    padding: '8px 16px',
                    backgroundColor: '#2d2d2d',
                    borderTop: '1px solid #444',
                    display: 'flex',
                    justifyContent: 'center',
                    gap: 12,
                }}>
                    <button
                        onClick={() => handleResolve('ours')}
                        disabled={resolving}
                        style={{
                            padding: '6px 20px',
                            fontSize: 12,
                            fontWeight: 600,
                            backgroundColor: resolving ? '#3c3c3c' : '#6796e6',
                            color: resolving ? '#666' : '#fff',
                            border: 'none',
                            borderRadius: 3,
                            cursor: resolving ? 'not-allowed' : 'pointer',
                            display: 'flex',
                            alignItems: 'center',
                            gap: 6,
                        }}
                    >
                        <Check size={12} />
                        {resolving ? '...' : "Resolve as Ours"}
                    </button>
                    <button
                        onClick={() => handleResolve('theirs')}
                        disabled={resolving}
                        style={{
                            padding: '6px 20px',
                            fontSize: 12,
                            fontWeight: 600,
                            backgroundColor: resolving ? '#3c3c3c' : '#6a9955',
                            color: resolving ? '#666' : '#fff',
                            border: 'none',
                            borderRadius: 3,
                            cursor: resolving ? 'not-allowed' : 'pointer',
                            display: 'flex',
                            alignItems: 'center',
                            gap: 6,
                        }}
                    >
                        <Check size={12} />
                        {resolving ? '...' : "Resolve as Theirs"}
                    </button>
                </div>
            )}
        </div>
    );
};

export { ConflictDiffEditor };
