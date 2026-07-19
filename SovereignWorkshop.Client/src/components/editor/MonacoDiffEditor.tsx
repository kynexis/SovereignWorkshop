import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { MonacoEditorReactComp } from '@typefox/monaco-editor-react';
import type { EditorAppConfig } from 'monaco-languageclient/editorApp';
import type { EditorApp } from 'monaco-languageclient/editorApp';
import * as monaco from 'monaco-editor';
import { X } from 'lucide-react';
import { useEditorStore } from '../../store/editorStore';
import { getGitDiff, type GitDiffResponse } from '../../services/gitApi';
import { lspManager } from '../../services/lspManager';

const EDITOR_CONTAINER_STYLE: React.CSSProperties = { height: '100%', width: '100%' };
const EMPTY_ORIGINAL = '// (empty file)\n';
const DELETED_MODIFIED = '// (deleted)\n';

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

const MonacoDiffEditor: React.FC = () => {
    const diffPath = useEditorStore(state => state.diffPath);
    const closeDiff = useEditorStore(state => state.closeDiff);
    const getFullUri = useEditorStore(state => state.getFullUri);

    const editorAppRef = useRef<EditorApp | null>(null);
    const [diffData, setDiffData] = useState<GitDiffResponse | null>(null);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState<string | null>(null);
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
        if (!diffPath) return;

        setLoading(true);
        setError(null);
        setDiffData(null);

        getGitDiff(diffPath)
            .then(data => {
                setDiffData(data);
                setError(null);
            })
            .catch(err => {
                setError(err.message || 'Failed to load diff');
            })
            .finally(() => setLoading(false));
    }, [diffPath]);

    const editorAppConfig = useMemo((): EditorAppConfig | undefined => {
        if (!diffData) return undefined;

        const language = detectLanguage(diffData.path);
        const fileName = diffData.path.split('/').pop() || diffData.path;
        const originalUri = getFullUri(diffData.path) + '.original';
        const modifiedUri = getFullUri(diffData.path) + '.modified';

        const originalText = diffData.original ?? (diffData.status === 'added' ? EMPTY_ORIGINAL : '');
        const modifiedText = diffData.modified ?? (diffData.status === 'deleted' ? DELETED_MODIFIED : '');

        return {
            codeResources: {
                original: {
                    text: originalText,
                    uri: originalUri,
                    enforceLanguageId: language,
                },
                modified: {
                    text: modifiedText,
                    uri: modifiedUri,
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
    }, [diffData, getFullUri]);

    const handleEditorStart = useCallback((editorApp?: EditorApp) => {
        if (editorApp) {
            editorAppRef.current = editorApp;
        }
    }, []);

    const handleClose = useCallback(() => {
        closeDiff();
    }, [closeDiff]);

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
                    <span>{error || `Loading diff for ${diffPath}...`}</span>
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
            {diffData && !loading && (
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
                        <span style={{ color: '#6796e6', fontWeight: 600, marginRight: 8 }}>
                            {diffData.status.toUpperCase()}
                        </span>
                        {diffData.path}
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
                        title="Close diff"
                    >
                        <X size={14} color="#888" />
                    </button>
                </div>
            )}
            <div style={{ position: 'absolute', top: 0, left: 0, right: 0, bottom: 0 }}>
                <MonacoEditorReactComp
                    key={diffPath}
                    editorAppConfig={editorAppConfig}
                    onEditorStartDone={handleEditorStart}
                    style={EDITOR_CONTAINER_STYLE}
                />
            </div>
        </div>
    );
};

export { MonacoDiffEditor };
