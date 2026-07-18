import React, { useCallback, useRef, useEffect, useState } from 'react';
import {
    Folder,
    FolderOpen,
    FileCode,
    FileText,
    ChevronRight,
    ChevronDown,
    RefreshCw,
    Eye,
    EyeOff,
    FilePlus,
    FolderPlus,
    Trash2,
    Pencil,
    GitCommit,
    History,
    Search,
    X,
} from 'lucide-react';
import { useEditorStore, type FileNode } from '../../store/editorStore';
import { SourceControl } from '../sourcecontrol/SourceControl';
import { CommitHistory } from '../sourcecontrol/CommitHistory';

const codeExtensions = new Set([
    '.cs', '.ts', '.tsx', '.js', '.jsx', '.py', '.rb', '.go', '.rs',
    '.java', '.kt', '.swift', '.vue', '.svelte', '.html', '.css',
    '.scss', '.less', '.sql', '.graphql', '.gql', '.proto', '.sh',
    '.ps1', '.bat', '.cmd', '.r', '.m', '.pl', '.php',
]);

const apiBase = import.meta.env.VITE_API_BASE_URL || '/api';

interface ContextMenuState {
    x: number;
    y: number;
    targetPath: string;
    targetKind: 'file' | 'folder';
}

interface CreatingState {
    parentPath: string;
    kind: 'file' | 'folder';
}

interface DeletingState {
    path: string;
    name: string;
    kind: 'file' | 'folder';
}

interface RenamingState {
    oldPath: string;
}

const FileExplorer: React.FC = () => {
    const fileTree = useEditorStore(state => state.fileTree);
    const expandedFolders = useEditorStore(state => state.expandedFolders);
    const activeTabPath = useEditorStore(state => state.activeTabPath);
    const showHidden = useEditorStore(state => state.showHidden);
    const loading = useEditorStore(state => state.loading);
    const treeLoaded = useEditorStore(state => state.treeLoaded);
    const toggleFolder = useEditorStore(state => state.toggleFolder);
    const openTab = useEditorStore(state => state.openTab);
    const setShowHidden = useEditorStore(state => state.setShowHidden);
    const loadFileTree = useEditorStore(state => state.loadFileTree);
    const loadFolderChildren = useEditorStore(state => state.loadFolderChildren);

    const [contextMenu, setContextMenu] = useState<ContextMenuState | null>(null);
    const [creating, setCreating] = useState<CreatingState | null>(null);
    const [deleting, setDeleting] = useState<DeletingState | null>(null);
    const [renaming, setRenaming] = useState<RenamingState | null>(null);
    const [showSourceControl, setShowSourceControl] = useState(false);
    const [showCommitHistory, setShowCommitHistory] = useState(false);
    const [filterActive, setFilterActive] = useState(false);
    const [filterText, setFilterText] = useState('');
    const menuRef = useRef<HTMLDivElement>(null);
    const filterInputRef = useRef<HTMLInputElement>(null);
    const rootRef = useRef<HTMLDivElement>(null);

    const effectiveExpanded = filterText
        ? (() => {
            const auto = new Set<string>();
            for (const node of fileTree) {
                collectExpandedFolders(node, filterText, [], auto);
            }
            const merged = new Set(expandedFolders);
            for (const p of auto) merged.add(p);
            return merged;
        })()
        : expandedFolders;

    useEffect(() => {
        const handleClick = (e: MouseEvent) => {
            if (menuRef.current && !menuRef.current.contains(e.target as Node)) {
                setContextMenu(null);
            }
        };
        const handleKey = (e: KeyboardEvent) => {
            if (e.key === 'Escape') setContextMenu(null);
        };
        document.addEventListener('mousedown', handleClick);
        document.addEventListener('keydown', handleKey);
        return () => {
            document.removeEventListener('mousedown', handleClick);
            document.removeEventListener('keydown', handleKey);
        };
    }, []);

    const handleFilterKeyDown = useCallback((e: React.KeyboardEvent) => {
        if ((e.ctrlKey || e.metaKey) && e.key === 'f') {
            e.preventDefault();
            e.stopPropagation();
            setFilterActive(true);
            setTimeout(() => filterInputRef.current?.focus(), 0);
        }
        if (e.key === 'Escape' && filterActive) {
            e.preventDefault();
            e.stopPropagation();
            setFilterActive(false);
            setFilterText('');
        }
    }, [filterActive]);

    const handleFilterInputKeyDown = useCallback((e: React.KeyboardEvent<HTMLInputElement>) => {
        if (e.key === 'Escape') {
            e.preventDefault();
            e.stopPropagation();
            setFilterActive(false);
            setFilterText('');
            rootRef.current?.focus();
        }
    }, []);

    const handleContextMenu = useCallback((e: React.MouseEvent, path: string, kind: 'file' | 'folder') => {
        e.preventDefault();
        e.stopPropagation();
        setContextMenu({ x: e.clientX, y: e.clientY, targetPath: path, targetKind: kind });
    }, []);

    const handleCreate = useCallback(async (kind: 'file' | 'folder') => {
        setContextMenu(null);
        if (creating) return;

        const parentPath = contextMenu?.targetPath || '';
        const folderPath = parentPath;

        if (folderPath && !expandedFolders.has(folderPath)) {
            toggleFolder(folderPath);
        }

        setTimeout(() => {
            setCreating({ parentPath: folderPath, kind });
        }, 100);
    }, [contextMenu, creating, expandedFolders, toggleFolder]);

    const handleDelete = useCallback(async (path: string) => {
        const parentPath = path.includes('/') ? path.substring(0, path.lastIndexOf('/')) : '';
        try {
            const res = await fetch(`${apiBase}/v1/files?path=${encodeURIComponent(path)}`, {
                method: 'DELETE',
            });
            if (!res.ok) {
                const err = await res.json().catch(() => ({ error: 'Failed to delete' }));
                console.error('[FileExplorer] Delete failed:', err);
                return;
            }
            if (parentPath) {
                loadFolderChildren(parentPath);
            } else {
                loadFileTree();
            }
        } catch (err) {
            console.error('[FileExplorer] Delete error:', err);
        } finally {
            setDeleting(null);
        }
    }, [loadFileTree, loadFolderChildren]);

    const handleRename = useCallback(async (oldPath: string, newName: string) => {
        const trimmed = newName.trim();
        if (!trimmed) return;

        const parentPath = oldPath.includes('/') ? oldPath.substring(0, oldPath.lastIndexOf('/')) : '';
        const newPath = parentPath ? `${parentPath}/${trimmed}` : trimmed;

        try {
            const res = await fetch(`${apiBase}/v1/files/rename`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ oldPath, newPath }),
            });
            if (!res.ok) {
                const err = await res.json().catch(() => ({ error: 'Failed to rename' }));
                console.error('[FileExplorer] Rename failed:', err);
                return;
            }
            if (parentPath) {
                loadFolderChildren(parentPath);
            } else {
                loadFileTree();
            }
        } catch (err) {
            console.error('[FileExplorer] Rename error:', err);
        } finally {
            setRenaming(null);
        }
    }, [loadFileTree, loadFolderChildren]);

    const handleCreateSubmit = useCallback(async (name: string, parentPath: string, kind: 'file' | 'folder') => {
        const trimmed = name.trim();
        if (!trimmed) return;

        const path = parentPath ? `${parentPath}/${trimmed}` : trimmed;

        try {
            const res = await fetch(`${apiBase}/v1/files`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ path, kind }),
            });
            if (!res.ok) {
                const err = await res.json().catch(() => ({ error: 'Failed to create' }));
                console.error('[FileExplorer] Create failed:', err);
                return;
            }
            if (parentPath) {
                loadFolderChildren(parentPath);
            } else {
                loadFileTree();
            }
        } catch (err) {
            console.error('[FileExplorer] Create error:', err);
        } finally {
            setCreating(null);
        }
    }, [loadFileTree, loadFolderChildren]);

    return (
        <div
            ref={rootRef}
            className="control-panel"
            style={{ display: 'flex', flexDirection: 'column', height: '100%', position: 'relative', outline: 'none' }}
            onKeyDown={handleFilterKeyDown}
            tabIndex={-1}
        >
            <div style={{
                display: 'flex', alignItems: 'center', justifyContent: 'space-between',
                padding: '8px 12px', borderBottom: '1px solid #333',
                gap: 8,
            }}>
                <h4 style={{ margin: 0, fontSize: 13, fontWeight: 600 }}>Explorer</h4>
                <div style={{ display: 'flex', gap: 4, alignItems: 'center' }}>
                    <button
                        className="btn-ghost"
                        onClick={() => {
                            setFilterActive(true);
                            setTimeout(() => filterInputRef.current?.focus(), 0);
                        }}
                        title="Search files (Ctrl+F)"
                        style={{ padding: '2px 4px', display: 'flex', alignItems: 'center' }}
                    >
                        <Search size={14} />
                    </button>
                    <button
                        className="btn-ghost"
                        onClick={() => setShowSourceControl(true)}
                        title="Source Control"
                        style={{ padding: '2px 4px', display: 'flex', alignItems: 'center' }}
                    >
                        <GitCommit size={14} />
                    </button>
                    <button
                        className="btn-ghost"
                        onClick={() => setShowCommitHistory(true)}
                        title="Commit History"
                        style={{ padding: '2px 4px', display: 'flex', alignItems: 'center' }}
                    >
                        <History size={14} />
                    </button>
                    <button
                        className="btn-ghost"
                        onClick={() => setShowHidden(!showHidden)}
                        title={showHidden ? 'Hide hidden files' : 'Show hidden files'}
                        style={{ padding: '2px 4px', display: 'flex', alignItems: 'center' }}
                    >
                        {showHidden ? <EyeOff size={14} /> : <Eye size={14} />}
                    </button>
                    <button
                        className="btn-ghost"
                        onClick={loadFileTree}
                        title="Refresh"
                        disabled={loading}
                        style={{ padding: '2px 4px', display: 'flex', alignItems: 'center' }}
                    >
                        <RefreshCw size={14} style={{ opacity: loading ? 0.5 : 1 }} />
                    </button>
                </div>
            </div>
            {filterActive && (
                <div style={{
                    display: 'flex', alignItems: 'center', padding: '4px 8px', gap: 4,
                    borderBottom: '1px solid #333',
                }}>
                    <Search size={12} style={{ opacity: 0.5, flexShrink: 0 }} />
                    <input
                        ref={filterInputRef}
                        value={filterText}
                        onChange={e => setFilterText(e.target.value)}
                        onKeyDown={handleFilterInputKeyDown}
                        placeholder="Filter files..."
                        style={{
                            flex: 1, backgroundColor: '#3c3c3c', border: '1px solid #555',
                            borderRadius: 2, color: '#e0e0e0', fontSize: 12, padding: '2px 6px',
                            outline: 'none', minWidth: 0,
                        }}
                    />
                    {filterText && (
                        <button
                            onClick={() => { setFilterText(''); setFilterActive(false); }}
                            style={{
                                background: 'none', border: 'none', cursor: 'pointer',
                                color: '#888', display: 'flex', padding: '1px 2px', flexShrink: 0,
                            }}
                        >
                            <X size={12} />
                        </button>
                    )}
                </div>
            )}
            <div
                style={{ flex: 1, overflow: 'auto', padding: '4px 0' }}
                onContextMenu={(e) => {
                    if (fileTree.length > 0) return;
                    handleContextMenu(e, '', 'folder');
                }}
            >
                {fileTree.map(node => (
                    <TreeNode
                        key={node.path}
                        node={node}
                        depth={0}
                        expandedFolders={effectiveExpanded}
                        activePath={activeTabPath || null}
                        filterText={filterText || null}
                        onToggleFolder={toggleFolder}
                        onOpenFile={openTab}
                        onContextMenu={handleContextMenu}
                        creating={creating}
                        onCreateSubmit={handleCreateSubmit}
                        renaming={renaming}
                        onRenameSubmit={handleRename}
                    />
                ))}
                {fileTree.length === 0 && loading && !treeLoaded && (
                    <div style={{ padding: '12px', color: '#888', fontSize: 12 }}>
                        Loading file tree...
                    </div>
                )}
                {fileTree.length === 0 && !loading && (
                    <div style={{ padding: '12px', color: '#888', fontSize: 12 }}>
                        No files loaded.
                    </div>
                )}
            </div>

            {contextMenu && (
                <ContextMenu
                    ref={menuRef}
                    x={contextMenu.x}
                    y={contextMenu.y}
                    targetKind={contextMenu.targetKind}
                    onCreateFile={() => handleCreate('file')}
                    onCreateFolder={() => handleCreate('folder')}
                    onDelete={() => {
                        setContextMenu(null);
                        const name = contextMenu.targetPath.split('/').pop() || contextMenu.targetPath;
                        setDeleting({ path: contextMenu.targetPath, name, kind: contextMenu.targetKind });
                    }}
                    onRename={() => {
                        setContextMenu(null);
                        setRenaming({ oldPath: contextMenu.targetPath });
                    }}
                />
            )}

            {deleting && (
                <DeleteConfirmModal
                    name={deleting.name}
                    kind={deleting.kind}
                    onConfirm={() => handleDelete(deleting.path)}
                    onCancel={() => setDeleting(null)}
                />
            )}

            {showSourceControl && (
                <div style={{
                    position: 'absolute',
                    inset: 0,
                    zIndex: 100,
                    backgroundColor: '#181818',
                    display: 'flex',
                    flexDirection: 'column'
                }}>
                    <SourceControl onClose={() => setShowSourceControl(false)} />
                </div>
            )}

            {showCommitHistory && (
                <div style={{
                    position: 'absolute',
                    inset: 0,
                    zIndex: 100,
                    backgroundColor: '#181818',
                    display: 'flex',
                    flexDirection: 'column'
                }}>
                    <CommitHistory onClose={() => setShowCommitHistory(false)} />
                </div>
            )}
        </div>
    );
};

interface TreeNodeProps {
    node: FileNode;
    depth: number;
    expandedFolders: Set<string>;
    activePath: string | null;
    filterText: string | null;
    onToggleFolder: (path: string) => void;
    onOpenFile: (path: string) => void;
    onContextMenu: (e: React.MouseEvent, path: string, kind: 'file' | 'folder') => void;
    creating: CreatingState | null;
    onCreateSubmit: (name: string, parentPath: string, kind: 'file' | 'folder') => void;
    renaming: RenamingState | null;
    onRenameSubmit: (oldPath: string, newName: string) => void;
}

const TreeNode: React.FC<TreeNodeProps> = ({
    node,
    depth,
    expandedFolders,
    activePath,
    filterText,
    onToggleFolder,
    onOpenFile,
    onContextMenu,
    creating,
    onCreateSubmit,
    renaming,
    onRenameSubmit,
}) => {
    const isExpanded = expandedFolders.has(node.path);
    const isActive = node.kind === 'file' && node.path === activePath;
    const isCodeFile = node.kind === 'file' && codeExtensions.has(getExtension(node.name));

    const isCreatingHere = node.kind === 'folder' && creating?.parentPath === node.path;
    const isRenaming = renaming?.oldPath === node.path;

    if (filterText) {
        const matchResult = nodeMatchesFilter(node, filterText);
        if (!matchResult) return null;
    }

    const handleClick = useCallback(() => {
        if (node.kind === 'folder') {
            onToggleFolder(node.path);
        }
    }, [node, onToggleFolder]);

    const handleDoubleClick = useCallback(() => {
        onOpenFile(node.path);
    }, [node, onOpenFile]);

    return (
        <>
            <div
                onClick={handleClick}
                onDoubleClick={handleDoubleClick}
                onContextMenu={(e) => {
                    onContextMenu(e, node.path, node.kind);
                }}
                style={{
                    display: 'flex',
                    alignItems: 'center',
                    padding: '2px 8px',
                    paddingLeft: 8 + depth * 16,
                    cursor: 'pointer',
                    fontSize: 13,
                    lineHeight: '22px',
                    color: isActive ? '#9cdcfe' : '#cccccc',
                    backgroundColor: isActive ? 'rgba(0, 122, 204, 0.3)' : 'transparent',
                    borderLeft: isActive ? '2px solid #007acc' : '2px solid transparent',
                    userSelect: 'none',
                    whiteSpace: 'nowrap',
                    overflow: 'hidden',
                    textOverflow: 'ellipsis',
                }}
                onMouseEnter={e => {
                    if (!isActive) {
                        (e.currentTarget as HTMLDivElement).style.backgroundColor = 'rgba(255, 255, 255, 0.06)';
                    }
                }}
                onMouseLeave={e => {
                    if (!isActive) {
                        (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
                    }
                }}
            >
                {node.kind === 'folder' && (
                    <span style={{ width: 16, display: 'inline-flex', marginRight: 2 }}>
                        {isExpanded ? (
                            <ChevronDown size={14} style={{ opacity: 0.7 }} />
                        ) : (
                            <ChevronRight size={14} style={{ opacity: 0.7 }} />
                        )}
                    </span>
                )}
                {node.kind === 'folder' ? (
                    isExpanded ? <FolderOpen size={15} style={{ marginRight: 6, color: '#dcb67a' }} /> :
                        <Folder size={15} style={{ marginRight: 6, color: '#dcb67a' }} />
                ) : isCodeFile ? (
                    <FileCode size={14} style={{ marginRight: 6, color: '#569cd6' }} />
                ) : (
                    <FileText size={14} style={{ marginRight: 6, color: '#888' }} />
                )}
                {isRenaming ? (
                    <RenameInput
                        depth={depth}
                        initialName={node.name}
                        onSubmit={(newName) => onRenameSubmit(node.path, newName)}
                        onCancel={() => {}}
                    />
                ) : (
                    <span style={{ overflow: 'hidden', textOverflow: 'ellipsis' }}>{node.name}</span>
                )}
            </div>

            {isCreatingHere && (
                <CreateInput
                    depth={depth + 1}
                    kind={creating.kind}
                    onSubmit={(name) => onCreateSubmit(name, node.path, creating.kind)}
                    onCancel={() => {}}
                />
            )}

            {node.kind === 'folder' && isExpanded && node.children && (
                <>
                    {node.children.map(child => (
                        <TreeNode
                            key={child.path}
                            node={child}
                            depth={depth + 1}
                            expandedFolders={expandedFolders}
                            activePath={activePath}
                            filterText={filterText}
                            onToggleFolder={onToggleFolder}
                            onOpenFile={onOpenFile}
                            onContextMenu={onContextMenu}
                            creating={creating}
                            onCreateSubmit={onCreateSubmit}
                            renaming={renaming}
                            onRenameSubmit={onRenameSubmit}
                        />
                    ))}
                </>
            )}
        </>
    );
};

interface CreateInputProps {
    depth: number;
    kind: 'file' | 'folder';
    onSubmit: (name: string) => void;
    onCancel: () => void;
}

const CreateInput: React.FC<CreateInputProps> = ({ depth, kind, onSubmit, onCancel }) => {
    const inputRef = useRef<HTMLInputElement>(null);
    const [name, setName] = useState('');

    useEffect(() => {
        inputRef.current?.focus();
        inputRef.current?.select();
    }, []);

    const handleSubmit = () => {
        if (name.trim()) {
            onSubmit(name);
        }
    };

    const handleKeyDown = (e: React.KeyboardEvent) => {
        if (e.key === 'Enter') {
            e.preventDefault();
            handleSubmit();
        } else if (e.key === 'Escape') {
            onCancel();
        }
    };

    return (
        <div
            style={{
                display: 'flex',
                alignItems: 'center',
                padding: '2px 8px',
                paddingLeft: 8 + depth * 16,
                fontSize: 13,
                lineHeight: '22px',
                color: '#cccccc',
                backgroundColor: 'rgba(0, 122, 204, 0.1)',
                borderLeft: '2px solid #007acc',
            }}
        >
            {kind === 'folder' ? (
                <FolderPlus size={15} style={{ marginRight: 6, color: '#dcb67a', flexShrink: 0 }} />
            ) : (
                <FilePlus size={14} style={{ marginRight: 6, color: '#569cd6', flexShrink: 0 }} />
            )}
            <input
                ref={inputRef}
                value={name}
                onChange={e => setName(e.target.value)}
                onKeyDown={handleKeyDown}
                onBlur={handleSubmit}
                placeholder={kind === 'folder' ? 'New folder name' : 'New file name'}
                style={{
                    flex: 1,
                    backgroundColor: '#3c3c3c',
                    border: '1px solid #007acc',
                    borderRadius: 2,
                    color: '#e0e0e0',
                    fontSize: 12,
                    padding: '1px 4px',
                    outline: 'none',
                    minWidth: 0,
                }}
            />
        </div>
    );
};

interface ContextMenuProps {
    x: number;
    y: number;
    targetKind: 'file' | 'folder';
    onCreateFile: () => void;
    onCreateFolder: () => void;
    onDelete: () => void;
    onRename: () => void;
}

const ContextMenu = React.forwardRef<HTMLDivElement, ContextMenuProps>((
    { x, y, targetKind, onCreateFile, onCreateFolder, onDelete, onRename }, ref) => {
    return (
        <div
            ref={ref}
            style={{
                position: 'fixed',
                left: x,
                top: y,
                zIndex: 2000,
                backgroundColor: '#2d2d2d',
                border: '1px solid #555',
                borderRadius: 4,
                padding: '4px 0',
                minWidth: 180,
                boxShadow: '0 4px 16px rgba(0, 0, 0, 0.4)',
            }}
        >
            {targetKind === 'folder' && (
                <>
                    <MenuItem icon={<FilePlus size={14} />} label="New File..." onClick={onCreateFile} />
                    <MenuItem icon={<FolderPlus size={14} />} label="New Folder..." onClick={onCreateFolder} />
                    <div style={{ height: 1, backgroundColor: '#444', margin: '4px 0' }} />
                </>
            )}
            <MenuItem icon={<Pencil size={14} />} label="Rename" onClick={onRename} />
            <MenuItem icon={<Trash2 size={14} />} label="Delete" onClick={onDelete} danger />
        </div>
    );
});

interface MenuItemProps {
    icon: React.ReactNode;
    label: string;
    onClick: () => void;
    danger?: boolean;
}

const MenuItem: React.FC<MenuItemProps> = ({ icon, label, onClick, danger }) => {
    return (
        <div
            onClick={onClick}
            style={{
                display: 'flex',
                alignItems: 'center',
                gap: 8,
                padding: '6px 16px',
                fontSize: 13,
                color: danger ? '#f48771' : '#cccccc',
                cursor: 'pointer',
                fontFamily: "'Segoe UI', system-ui, sans-serif",
            }}
            onMouseEnter={e => {
                (e.currentTarget as HTMLDivElement).style.backgroundColor = '#094771';
            }}
            onMouseLeave={e => {
                (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
            }}
        >
            <span style={{ opacity: 0.7, display: 'flex' }}>{icon}</span>
            <span>{label}</span>
        </div>
    );
};

function getExtension(name: string): string {
    const idx = name.lastIndexOf('.');
    return idx >= 0 ? name.slice(idx) : '';
}

function nodeMatchesFilter(node: FileNode, filterText: string): boolean {
    const query = filterText.toLowerCase();
    if (node.kind === 'file') {
        return node.name.toLowerCase().includes(query);
    }
    if (!node.children || node.children.length === 0) return false;
    return node.children.some(child => nodeMatchesFilter(child, filterText));
}

function collectExpandedFolders(node: FileNode, filterText: string, ancestors: string[], result: Set<string>): void {
    const query = filterText.toLowerCase();
    const selfMatches = node.kind === 'file' && node.name.toLowerCase().includes(query);

    if (selfMatches) {
        for (const a of ancestors) result.add(a);
        return;
    }

    if (node.kind === 'folder' && node.children) {
        for (const child of node.children) {
            collectExpandedFolders(child, filterText, [...ancestors, node.path], result);
        }
    }
}

interface RenameInputProps {
    depth: number;
    initialName: string;
    onSubmit: (newName: string) => void;
    onCancel: () => void;
}

const RenameInput: React.FC<RenameInputProps> = ({ depth, initialName, onSubmit, onCancel }) => {
    const inputRef = useRef<HTMLInputElement>(null);
    const [name, setName] = useState(initialName);

    useEffect(() => {
        inputRef.current?.focus();
        inputRef.current?.select();
    }, []);

    const handleSubmit = () => {
        const trimmed = name.trim();
        if (trimmed && trimmed !== initialName) {
            onSubmit(trimmed);
        } else {
            onCancel();
        }
    };

    const handleKeyDown = (e: React.KeyboardEvent) => {
        if (e.key === 'Enter') {
            e.preventDefault();
            handleSubmit();
        } else if (e.key === 'Escape') {
            onCancel();
        }
    };

    return (
        <input
            ref={inputRef}
            value={name}
            onChange={e => setName(e.target.value)}
            onKeyDown={handleKeyDown}
            onBlur={handleSubmit}
            style={{
                flex: 1,
                backgroundColor: '#3c3c3c',
                border: '1px solid #007acc',
                borderRadius: 2,
                color: '#e0e0e0',
                fontSize: 12,
                padding: '1px 4px',
                outline: 'none',
                minWidth: 0,
                maxWidth: 200,
            }}
        />
    );
};

interface DeleteConfirmModalProps {
    name: string;
    kind: 'file' | 'folder';
    onConfirm: () => void;
    onCancel: () => void;
}

const DeleteConfirmModal: React.FC<DeleteConfirmModalProps> = ({ name, kind, onConfirm, onCancel }) => {
    return (
        <div
            onClick={onCancel}
            style={{
                position: 'fixed',
                inset: 0,
                zIndex: 1000,
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'center',
                backgroundColor: 'rgba(0, 0, 0, 0.5)',
            }}
        >
            <div
                onClick={e => e.stopPropagation()}
                style={{
                    backgroundColor: '#2d2d2d',
                    border: '1px solid #555',
                    borderRadius: 6,
                    padding: '20px 24px',
                    minWidth: 360,
                    maxWidth: 440,
                    fontFamily: "'Segoe UI', system-ui, sans-serif",
                }}
            >
                <p style={{
                    margin: '0 0 20px',
                    fontSize: 13,
                    color: '#ccc',
                    lineHeight: 1.5,
                }}>
                    Are you sure you want to delete <strong>{name}</strong>
                    {kind === 'folder' ? ' and all its contents?' : '?'}
                </p>
                <div style={{
                    display: 'flex',
                    justifyContent: 'flex-end',
                    gap: 8,
                }}>
                    <button
                        onClick={onCancel}
                        style={{
                            padding: '4px 14px',
                            fontSize: 12,
                            backgroundColor: '#3c3c3c',
                            color: '#ccc',
                            border: '1px solid #555',
                            borderRadius: 3,
                            cursor: 'pointer',
                        }}
                        onMouseEnter={e => (e.currentTarget as HTMLButtonElement).style.backgroundColor = '#4c4c4c'}
                        onMouseLeave={e => (e.currentTarget as HTMLButtonElement).style.backgroundColor = '#3c3c3c'}
                    >
                        Cancel
                    </button>
                    <button
                        onClick={onConfirm}
                        style={{
                            padding: '4px 14px',
                            fontSize: 12,
                            backgroundColor: '#c42b1c',
                            color: '#fff',
                            border: '1px solid #c42b1c',
                            borderRadius: 3,
                            cursor: 'pointer',
                        }}
                        onMouseEnter={e => (e.currentTarget as HTMLButtonElement).style.backgroundColor = '#d43b2c'}
                        onMouseLeave={e => (e.currentTarget as HTMLButtonElement).style.backgroundColor = '#c42b1c'}
                    >
                        Delete
                    </button>
                </div>
            </div>
        </div>
    );
};

export { FileExplorer };
