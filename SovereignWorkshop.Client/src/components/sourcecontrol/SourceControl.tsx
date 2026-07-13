import React, { useCallback, useEffect, useRef, useState, useMemo } from 'react';
import {
    GitCommit,
    RefreshCw,
    ChevronRight,
    ChevronDown,
    FileCode,
    FileText,
    Folder,
    FolderOpen,
    AlertTriangle,
    X,
    ArrowRight,
    Sparkles,
    Upload,
    Download,
} from 'lucide-react';
import { getGitStatus, gitCommit, getGitRepoState, gitMergeAbort, gitRebaseAbort, gitRebaseContinue, generateCommitMessage, gitPush, gitPull, getGitRemotes, getGitBranches, type GitFileStatus } from '../../services/gitApi';
import { useEditorStore } from '../../store/editorStore';
import { BranchSelector } from './BranchSelector';

const codeExtensions = new Set([
    '.cs', '.ts', '.tsx', '.js', '.jsx', '.py', '.rb', '.go', '.rs',
    '.java', '.kt', '.swift', '.vue', '.svelte', '.html', '.css',
    '.scss', '.less', '.sql', '.graphql', '.gql', '.proto', '.sh',
]);

const statusColors: Record<string, string> = {
    added: '#6a9955',
    modified: '#6796e6',
    deleted: '#e06c75',
    renamed: '#d19a66',
    untracked: '#888',
    conflicted: '#e06c75',
    typechanged: '#888',
};

const statusLabels: Record<string, string> = {
    added: 'A',
    modified: 'M',
    deleted: 'D',
    renamed: 'R',
    untracked: 'U',
    conflicted: 'C',
    typechanged: 'T',
};

interface SourceControlProps {
    onClose: () => void;
}

interface TreeFolder {
    name: string;
    path: string;
    files: GitFileStatus[];
}

const SourceControl: React.FC<SourceControlProps> = ({ onClose }) => {
    const [files, setFiles] = useState<GitFileStatus[]>([]);
    const [selectedPaths, setSelectedPaths] = useState<Set<string>>(new Set());
    const [commitMessage, setCommitMessage] = useState('');
    const [loading, setLoading] = useState(true);
    const [committing, setCommitting] = useState(false);
    const [generating, setGenerating] = useState(false);
    const [pushing, setPushing] = useState(false);
    const [pulling, setPulling] = useState(false);
    const [hasOrigin, setHasOrigin] = useState(false);
    const [currentAheadBy, setCurrentAheadBy] = useState<number>(0);
    const [expandedFolders, setExpandedFolders] = useState<Set<string>>(new Set());
    const [expandedSections, setExpandedSections] = useState<Record<string, boolean>>({
        changed: true,
        untracked: true,
    });
    const [error, setError] = useState<string | null>(null);
    const [success, setSuccess] = useState<string | null>(null);
    const [repoState, setRepoState] = useState<{ isMerging: boolean; isRebasing: boolean; hasConflicts: boolean } | null>(null);
    const [stateAction, setStateAction] = useState(false);
    const textareaRef = useRef<HTMLTextAreaElement>(null);
    const openDiff = useEditorStore(state => state.openDiff);
    const openConflict = useEditorStore(state => state.openConflict);
    const conflictPath = useEditorStore(state => state.conflictPath);

    // Track the active conflict path to detect when it gets resolved and closed
    const previousConflictPath = useRef<string | null>(null);
    const resolvedPathPendingSelection = useRef<string | null>(null);

    const loadStatus = useCallback(async () => {
        setLoading(true);
        setError(null);
        setSuccess(null);
        try {
            const [statusResp, stateResp, remotesResp, branchesResp] = await Promise.all([
                getGitStatus(),
                getGitRepoState(),
                getGitRemotes().catch(() => ({ remotes: [] as any })),
                getGitBranches().catch(() => ({ branches: [] as any, currentBranch: '' })),
            ]);
            setFiles(statusResp.files);
            setRepoState({
                isMerging: stateResp.isMerging,
                isRebasing: stateResp.isRebasing,
                hasConflicts: stateResp.hasConflicts,
            });
            setHasOrigin(remotesResp.remotes.some((r: any) => r.name === 'origin'));
            const currentBranch = branchesResp.branches.find((b: any) => b.isCurrent);
            setCurrentAheadBy(currentBranch?.aheadBy ?? 0);

            setSelectedPaths(prev => {
                const next = new Set<string>();

                // Preserve valid selections that are still present in the workspace
                for (const file of statusResp.files) {
                    if (prev.has(file.path)) {
                        next.add(file.path);
                    }
                }

                // If a conflict was just resolved, auto-select it if it's no longer conflicted
                if (resolvedPathPendingSelection.current) {
                    const path = resolvedPathPendingSelection.current;
                    const correspondingFile = statusResp.files.find(f => f.path === path);
                    if (correspondingFile && correspondingFile.status !== 'conflicted') {
                        next.add(path);
                    }
                    resolvedPathPendingSelection.current = null;
                }
                return next;
            });
        } catch (err: any) {
            setError(err.message || 'Failed to load git status');
        } finally {
            setLoading(false);
        }
    }, []);

    // Consolidate status loading and tracking of closed/resolved conflicts
    useEffect(() => {
        if (conflictPath) {
            previousConflictPath.current = conflictPath;
        } else if (previousConflictPath.current) {
            resolvedPathPendingSelection.current = previousConflictPath.current;
            previousConflictPath.current = null;
        }
        loadStatus();
    }, [conflictPath, loadStatus]);

    const grouped = useMemo(() => ({
        changed: files.filter(f => f.status !== 'untracked'),
        untracked: files.filter(f => f.status === 'untracked'),
    }), [files]);

    const buildTreeFolders = useCallback((groupFiles: GitFileStatus[]): TreeFolder[] => {
        const map = new Map<string, TreeFolder>();
        for (const file of groupFiles) {
            const segments = file.path.split('/');
            if (segments.length <= 1) {
                const key = '__root__';
                if (!map.has(key)) {
                    map.set(key, { name: '(root)', path: key, files: [] });
                }
                map.get(key)!.files.push(file);
            } else {
                const folderName = segments[0];
                if (!map.has(folderName)) {
                    map.set(folderName, { name: folderName, path: folderName, files: [] });
                }
                map.get(folderName)!.files.push(file);
            }
        }
        return Array.from(map.values()).sort((a, b) =>
            a.name.localeCompare(b.name, undefined, { numeric: true }));
    }, []);

    const togglePath = useCallback((path: string) => {
        setSelectedPaths(prev => {
            const next = new Set(prev);
            if (next.has(path)) {
                next.delete(path);
            } else {
                next.add(path);
            }
            return next;
        });
    }, []);

    const toggleFolder = useCallback((folderPath: string, groupFiles: GitFileStatus[]) => {
        setExpandedFolders(prev => {
            const next = new Set(prev);
            if (next.has(folderPath)) {
                next.delete(folderPath);
            } else {
                next.add(folderPath);
            }
            return next;
        });
    }, []);

    const toggleFolderSelection = useCallback((folder: TreeFolder, checked: boolean) => {
        setSelectedPaths(prev => {
            const next = new Set(prev);
            for (const f of folder.files) {
                if (checked) {
                    next.add(f.path);
                } else {
                    next.delete(f.path);
                }
            }
            return next;
        });
    }, []);

    const toggleSection = useCallback((section: 'changed' | 'untracked') => {
        setExpandedSections(prev => ({ ...prev, [section]: !prev[section] }));
    }, []);

    const selectAllInGroup = useCallback((group: GitFileStatus[], checked: boolean) => {
        setSelectedPaths(prev => {
            const next = new Set(prev);
            for (const f of group) {
                if (checked) {
                    next.add(f.path);
                } else {
                    next.delete(f.path);
                }
            }
            return next;
        });
    }, []);

    const handleCommit = useCallback(async () => {
        if (committing || selectedPaths.size === 0) return;
        if (!commitMessage.trim()) {
            setError('Commit message is required');
            return;
        }

        setCommitting(true);
        setError(null);
        setSuccess(null);
        try {
            const resp = await gitCommit(commitMessage, Array.from(selectedPaths));
            setSuccess(`Committed ${resp.shortSha}`);
            setCommitMessage('');
            setSelectedPaths(new Set());
            await loadStatus();
            if (textareaRef.current) {
                textareaRef.current.value = '';
            }
        } catch (err: any) {
            setError(err.message || 'Commit failed');
        } finally {
            setCommitting(false);
        }
    }, [committing, selectedPaths, commitMessage, loadStatus]);

    const handleAbort = useCallback(async () => {
        if (stateAction || !repoState) return;
        setStateAction(true);
        setError(null);
        setSuccess(null);
        try {
            if (repoState.isRebasing) {
                await gitRebaseAbort();
            } else {
                await gitMergeAbort();
            }
            setSuccess('Operation aborted');
            await loadStatus();
        } catch (err: any) {
            setError(err.message || 'Failed to abort');
        } finally {
            setStateAction(false);
        }
    }, [stateAction, repoState, loadStatus]);

    const handleRebaseContinue = useCallback(async () => {
        if (stateAction || !repoState?.isRebasing) return;
        setStateAction(true);
        setError(null);
        setSuccess(null);
        try {
            const resp = await gitRebaseContinue();
            if (resp.hasConflicts) {
                setSuccess('More conflicts to resolve');
            } else {
                setSuccess('Rebase completed');
            }
            await loadStatus();
        } catch (err: any) {
            setError(err.message || 'Failed to continue rebase');
        } finally {
            setStateAction(false);
        }
    }, [stateAction, repoState, loadStatus]);

    const handleGenerateMessage = useCallback(async () => {
        if (generating || selectedPaths.size === 0) return;
        setGenerating(true);
        setError(null);
        try {
            const resp = await generateCommitMessage(Array.from(selectedPaths));
            setCommitMessage(resp.message);
        } catch (err: any) {
            setError(err.message || 'Failed to generate commit message');
        } finally {
            setGenerating(false);
        }
    }, [generating, selectedPaths]);

    const handlePush = useCallback(async () => {
        if (pushing || !hasOrigin) return;
        setPushing(true);
        setError(null);
        setSuccess(null);
        try {
            const resp = await gitPush();
            if (resp.success) {
                setSuccess(resp.message);
                await loadStatus();
            } else {
                setError(resp.error || resp.message || 'Push failed');
            }
        } catch (err: any) {
            setError(err.message || 'Push failed');
        } finally {
            setPushing(false);
        }
    }, [pushing, hasOrigin]);

    const handlePull = useCallback(async () => {
        if (pulling || !hasOrigin) return;
        setPulling(true);
        setError(null);
        setSuccess(null);
        try {
            const resp = await gitPull();
            if (resp.success) {
                setSuccess(resp.message);
                await loadStatus();
            } else {
                setError(resp.error || resp.message || 'Pull failed');
                await loadStatus();
            }
        } catch (err: any) {
            setError(err.message || 'Pull failed');
        } finally {
            setPulling(false);
        }
    }, [pulling, hasOrigin, loadStatus]);

    const getFileName = (path: string) => path.split('/').pop() || path;
    const getExtension = (name: string) => {
        const idx = name.lastIndexOf('.');
        return idx >= 0 ? name.slice(idx) : '';
    };

    const renderFileRow = (file: GitFileStatus, depth: number = 1) => {
        const isSelected = selectedPaths.has(file.path);
        const fileName = getFileName(file.path);
        const isCode = codeExtensions.has(getExtension(fileName));
        const color = statusColors[file.status] || '#888';
        const label = statusLabels[file.status] || '?';
        const isConflicted = file.status === 'conflicted';

        return (
            <div
                key={file.path}
                style={{
                    display: 'flex',
                    alignItems: 'center',
                    padding: '2px 8px',
                    paddingLeft: 24 + (depth - 1) * 16,
                    fontSize: 13,
                    lineHeight: '22px',
                    color: '#cccccc',
                    cursor: 'pointer',
                    userSelect: 'none',
                }}
                onClick={() => !isConflicted && togglePath(file.path)}
                onDoubleClick={() => isConflicted ? openConflict(file.path) : openDiff(file.path)}
                onMouseEnter={e => {
                    (e.currentTarget as HTMLDivElement).style.backgroundColor = 'rgba(255, 255, 255, 0.06)';
                }}
                onMouseLeave={e => {
                    (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
                }}
            >
                <input
                    type="checkbox"
                    checked={isSelected}
                    onChange={() => togglePath(file.path)}
                    onClick={e => e.stopPropagation()}
                    style={{ marginRight: 6, accentColor: '#007acc', cursor: 'pointer' }}
                />
                <span
                    style={{
                        marginRight: 6,
                        width: 14,
                        textAlign: 'center',
                        fontSize: 11,
                        fontWeight: 600,
                        color,
                        flexShrink: 0,
                    }}
                >
                    {label}
                </span>
                {isCode ? (
                    <FileCode size={13} style={{ marginRight: 6, color: '#569cd6', flexShrink: 0 }} />
                ) : (
                    <FileText size={13} style={{ marginRight: 6, color: '#888', flexShrink: 0 }} />
                )}
                <span style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                    {fileName}
                </span>
                {file.path.split('/').length > 2 && (
                    <span style={{ color: '#666', marginLeft: 4, fontSize: 11, whiteSpace: 'nowrap' }}>
                        {file.path.split('/').slice(1, -1).join('/')}
                    </span>
                )}
            </div>
        );
    };

    const renderFolder = (folder: TreeFolder, groupFiles: GitFileStatus[]) => {
        const isExpanded = expandedFolders.has(folder.path);
        const folderSelected = folder.files.every(f => selectedPaths.has(f.path));
        const folderSome = folder.files.some(f => selectedPaths.has(f.path)) && !folderSelected;

        return (
            <React.Fragment key={folder.path}>
                <div
                    style={{
                        display: 'flex',
                        alignItems: 'center',
                        padding: '2px 8px',
                        paddingLeft: 16,
                        fontSize: 13,
                        lineHeight: '22px',
                        color: '#dcb67a',
                        cursor: 'pointer',
                        userSelect: 'none',
                    }}
                    onClick={() => toggleFolder(folder.path, groupFiles)}
                    onMouseEnter={e => {
                        (e.currentTarget as HTMLDivElement).style.backgroundColor = 'rgba(255, 255, 255, 0.06)';
                    }}
                    onMouseLeave={e => {
                        (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
                    }}
                >
                    <span style={{ width: 16, display: 'inline-flex', marginRight: 2 }}>
                        {isExpanded ? <ChevronDown size={12} /> : <ChevronRight size={12} />}
                    </span>
                    {isExpanded ? (
                        <FolderOpen size={14} style={{ marginRight: 6, flexShrink: 0 }} />
                    ) : (
                        <Folder size={14} style={{ marginRight: 6, flexShrink: 0 }} />
                    )}
                    <span style={{ flex: 1, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                        {folder.name}
                    </span>
                    <span style={{ fontSize: 11, color: '#888', marginRight: 6 }}>
                        ({folder.files.length})
                    </span>
                    <input
                        type="checkbox"
                        checked={folderSelected}
                        ref={el => {
                            if (el) el.indeterminate = folderSome;
                        }}
                        onChange={e => toggleFolderSelection(folder, e.target.checked)}
                        onClick={e => e.stopPropagation()}
                        style={{ accentColor: '#007acc', cursor: 'pointer' }}
                    />
                </div>
                {isExpanded && folder.files.map(f => renderFileRow(f))}
            </React.Fragment>
        );
    };

    const renderSection = (title: string, sectionKey: 'changed' | 'untracked', groupFiles: GitFileStatus[]) => {
        if (groupFiles.length === 0) return null;
        const isExpanded = expandedSections[sectionKey];
        const allSelected = groupFiles.length > 0 && groupFiles.every(f => selectedPaths.has(f.path));
        const someSelected = groupFiles.some(f => selectedPaths.has(f.path)) && !allSelected;
        const folders = buildTreeFolders(groupFiles);

        return (
            <div key={sectionKey}>
                <div
                    onClick={() => toggleSection(sectionKey)}
                    style={{
                        display: 'flex',
                        alignItems: 'center',
                        padding: '4px 8px',
                        fontSize: 11,
                        fontWeight: 700,
                        textTransform: 'uppercase',
                        color: '#bbb',
                        cursor: 'pointer',
                        userSelect: 'none',
                        backgroundColor: 'rgba(255, 255, 255, 0.03)',
                    }}
                >
                    <span style={{ width: 16, display: 'inline-flex', marginRight: 2 }}>
                        {isExpanded ? <ChevronDown size={12} /> : <ChevronRight size={12} />}
                    </span>
                    <span style={{ flex: 1 }}>{title} ({groupFiles.length})</span>
                    <input
                        type="checkbox"
                        checked={allSelected}
                        ref={el => {
                            if (el) el.indeterminate = someSelected;
                        }}
                        onChange={e => selectAllInGroup(groupFiles, e.target.checked)}
                        onClick={e => e.stopPropagation()}
                        style={{ accentColor: '#007acc', cursor: 'pointer' }}
                    />
                </div>
                {isExpanded && folders.map(folder => renderFolder(folder, groupFiles))}
            </div>
        );
    };

    return (
        <div className="control-panel" style={{ display: 'flex', flexDirection: 'column', height: '100%' }}>
            <div style={{
                display: 'flex', alignItems: 'center', justifyContent: 'space-between',
                padding: '8px 12px', borderBottom: '1px solid #333',
            }}>
                <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                    <GitCommit size={14} style={{ color: '#6796e6' }} />
                    <h4 style={{ margin: 0, fontSize: 13, fontWeight: 600 }}>Source Control</h4>
                </div>
                <div style={{ display: 'flex', gap: 4, alignItems: 'center' }}>
                    <BranchSelector onBranchChange={loadStatus} aheadBy={currentAheadBy} />
                    <button
                        className="btn-ghost"
                        onClick={handlePush}
                        title="Push to origin"
                        disabled={pushing || !hasOrigin}
                        style={{ padding: '2px 4px', display: 'flex', alignItems: 'center', opacity: pushing || !hasOrigin ? 0.4 : 1 }}
                    >
                        <Upload size={14} />
                    </button>
                    <button
                        className="btn-ghost"
                        onClick={handlePull}
                        title="Pull from origin"
                        disabled={pulling || !hasOrigin}
                        style={{ padding: '2px 4px', display: 'flex', alignItems: 'center', opacity: pulling || !hasOrigin ? 0.4 : 1 }}
                    >
                        <Download size={14} />
                    </button>
                    <button
                        className="btn-ghost"
                        onClick={loadStatus}
                        title="Refresh"
                        disabled={loading}
                        style={{ padding: '2px 4px', display: 'flex', alignItems: 'center' }}
                    >
                        <RefreshCw size={14} style={{ opacity: loading ? 0.5 : 1 }} />
                    </button>
                    <button
                        className="btn-ghost"
                        onClick={onClose}
                        title="Close"
                        style={{ padding: '2px 4px', display: 'flex', alignItems: 'center' }}
                    >
                        <span style={{ fontSize: 16, lineHeight: 1, color: '#888' }}>&times;</span>
                    </button>
                </div>
            </div>

            <div style={{ flex: 1, overflow: 'auto', padding: '4px 0' }}>
                {loading ? (
                    <div style={{ padding: '12px', color: '#888', fontSize: 12 }}>Loading...</div>
                ) : (
                    <>
                        {repoState && (repoState.isMerging || repoState.isRebasing) && (
                            <div style={{
                                margin: '4px 8px',
                                padding: '8px 10px',
                                backgroundColor: repoState.hasConflicts ? 'rgba(224, 108, 117, 0.15)' : 'rgba(106, 153, 85, 0.15)',
                                border: `1px solid ${repoState.hasConflicts ? 'rgba(224, 108, 117, 0.3)' : 'rgba(106, 153, 85, 0.3)'}`,
                                borderRadius: 4,
                                fontSize: 12,
                            }}>
                                <div style={{
                                    display: 'flex',
                                    alignItems: 'center',
                                    gap: 6,
                                    marginBottom: repoState.hasConflicts ? 8 : 0,
                                    color: repoState.hasConflicts ? '#e06c75' : '#6a9955',
                                }}>
                                    <AlertTriangle size={13} />
                                    <span style={{ fontWeight: 600 }}>
                                        {repoState.isRebasing ? 'Rebase in progress' : 'Merge in progress'}
                                        {repoState.hasConflicts && ' — Conflicts!'}
                                    </span>
                                </div>
                                <div style={{ display: 'flex', gap: 6 }}>
                                    {repoState.isRebasing && repoState.hasConflicts && (
                                        <button
                                            onClick={handleRebaseContinue}
                                            disabled={stateAction}
                                            style={{
                                                padding: '3px 10px',
                                                fontSize: 11,
                                                fontWeight: 600,
                                                backgroundColor: '#6a9955',
                                                color: '#fff',
                                                border: 'none',
                                                borderRadius: 3,
                                                cursor: stateAction ? 'not-allowed' : 'pointer',
                                                opacity: stateAction ? 0.5 : 1,
                                                display: 'flex',
                                                alignItems: 'center',
                                                gap: 4,
                                            }}
                                        >
                                            <ArrowRight size={11} />
                                            {stateAction ? '...' : 'Continue'}
                                        </button>
                                    )}
                                    <button
                                        onClick={handleAbort}
                                        disabled={stateAction}
                                        style={{
                                            padding: '3px 10px',
                                            fontSize: 11,
                                            fontWeight: 600,
                                            backgroundColor: '#c42b1c',
                                            color: '#fff',
                                            border: 'none',
                                            borderRadius: 3,
                                            cursor: stateAction ? 'not-allowed' : 'pointer',
                                            opacity: stateAction ? 0.5 : 1,
                                            display: 'flex',
                                            alignItems: 'center',
                                            gap: 4,
                                        }}
                                    >
                                        <X size={11} />
                                        {stateAction ? '...' : 'Abort'}
                                    </button>
                                </div>
                            </div>
                        )}
                        {files.length === 0 ? (
                            <div style={{ padding: '12px', color: '#888', fontSize: 12 }}>No changes</div>
                        ) : (
                            <>
                                {renderSection('Changes', 'changed', grouped.changed)}
                                {renderSection('Untracked', 'untracked', grouped.untracked)}
                            </>
                        )}
                    </>
                )}
            </div>

            {(error || success) && (
                <div style={{
                    padding: '6px 12px',
                    fontSize: 12,
                    color: error ? '#f48771' : '#6a9955',
                    backgroundColor: error ? 'rgba(224, 108, 117, 0.1)' : 'rgba(106, 153, 85, 0.1)',
                    borderTop: '1px solid #333',
                }}>
                    {error || success}
                </div>
            )}

            <div style={{ padding: '8px 12px', borderTop: '1px solid #333' }}>
                <textarea
                    ref={textareaRef}
                    value={commitMessage}
                    onChange={e => setCommitMessage(e.target.value)}
                    placeholder="Commit message..."
                    rows={2}
                    style={{
                        width: '100%',
                        backgroundColor: '#3c3c3c',
                        border: '1px solid #555',
                        borderRadius: 3,
                        color: '#e0e0e0',
                        fontSize: 12,
                        padding: '6px 8px',
                        outline: 'none',
                        resize: 'none',
                        fontFamily: "'Segoe UI', system-ui, sans-serif",
                        boxSizing: 'border-box',
                    }}
                    onFocus={e => (e.target.style.borderColor = '#007acc')}
                    onBlur={e => (e.target.style.borderColor = '#555')}
                />
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginTop: 6 }}>
                    <span style={{ fontSize: 11, color: '#888' }}>
                        {selectedPaths.size > 0 ? `${selectedPaths.size} file${selectedPaths.size > 1 ? 's' : ''} selected` : 'No files selected'}
                    </span>
                    <div style={{ display: 'flex', gap: 6 }}>
                        <button
                            onClick={handleGenerateMessage}
                            disabled={generating || selectedPaths.size === 0}
                            title="Generate commit message with AI"
                            style={{
                                padding: '4px 10px',
                                fontSize: 11,
                                fontWeight: 600,
                                backgroundColor: selectedPaths.size > 0 && !generating ? '#3c3c3c' : '#2a2a2a',
                                color: selectedPaths.size > 0 && !generating ? '#c4a444' : '#666',
                                border: '1px solid #555',
                                borderRadius: 3,
                                cursor: selectedPaths.size > 0 && !generating ? 'pointer' : 'not-allowed',
                                display: 'flex',
                                alignItems: 'center',
                                gap: 4,
                            }}
                        >
                            <Sparkles size={11} />
                            {generating ? '...' : 'Generate'}
                        </button>
                        <button
                            onClick={handleCommit}
                            disabled={committing || selectedPaths.size === 0}
                            style={{
                                padding: '4px 14px',
                                fontSize: 12,
                                fontWeight: 600,
                                backgroundColor: selectedPaths.size > 0 && !committing ? '#007acc' : '#3c3c3c',
                                color: selectedPaths.size > 0 && !committing ? '#fff' : '#666',
                                border: 'none',
                                borderRadius: 3,
                                cursor: selectedPaths.size > 0 && !committing ? 'pointer' : 'not-allowed',
                            }}
                        >
                            {committing ? '...' : 'Commit'}
                        </button>
                    </div>
                </div>
            </div>
        </div>
    );
};

export { SourceControl };