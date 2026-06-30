import React, { useCallback } from 'react';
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
} from 'lucide-react';
import { useEditorStore, type FileNode } from '../store/editorStore';

const codeExtensions = new Set([
    '.cs', '.ts', '.tsx', '.js', '.jsx', '.py', '.rb', '.go', '.rs',
    '.java', '.kt', '.swift', '.vue', '.svelte', '.html', '.css',
    '.scss', '.less', '.sql', '.graphql', '.gql', '.proto', '.sh',
    '.ps1', '.bat', '.cmd', '.r', '.m', '.pl', '.php',
]);

const FileExplorer: React.FC = () => {
    const fileTree = useEditorStore(state => state.fileTree);
    const expandedFolders = useEditorStore(state => state.expandedFolders);
    const activeFile = useEditorStore(state => state.activeFile);
    const showHidden = useEditorStore(state => state.showHidden);
    const loading = useEditorStore(state => state.loading);
    const toggleFolder = useEditorStore(state => state.toggleFolder);
    const openFile = useEditorStore(state => state.openFile);
    const setShowHidden = useEditorStore(state => state.setShowHidden);
    const loadFileTree = useEditorStore(state => state.loadFileTree);

    return (
        <div className="control-panel" style={{ display: 'flex', flexDirection: 'column', height: '100%' }}>
            <div style={{
                display: 'flex', alignItems: 'center', justifyContent: 'space-between',
                padding: '8px 12px', borderBottom: '1px solid #333',
            }}>
                <h4 style={{ margin: 0, fontSize: 13, fontWeight: 600 }}>Explorer</h4>
                <div style={{ display: 'flex', gap: 4 }}>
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
            <div style={{
                flex: 1, overflow: 'auto', padding: '4px 0',
            }}>
                {fileTree.map(node => (
                    <TreeNode
                        key={node.path}
                        node={node}
                        depth={0}
                        expandedFolders={expandedFolders}
                        activePath={activeFile?.path || null}
                        onToggleFolder={toggleFolder}
                        onOpenFile={openFile}
                    />
                ))}
                {fileTree.length === 0 && !loading && (
                    <div style={{ padding: '12px', color: '#888', fontSize: 12 }}>
                        No files loaded.
                    </div>
                )}
            </div>
        </div>
    );
};

interface TreeNodeProps {
    node: FileNode;
    depth: number;
    expandedFolders: Set<string>;
    activePath: string | null;
    onToggleFolder: (path: string) => void;
    onOpenFile: (path: string) => void;
}

const TreeNode: React.FC<TreeNodeProps> = ({
    node,
    depth,
    expandedFolders,
    activePath,
    onToggleFolder,
    onOpenFile,
}) => {
    const isExpanded = expandedFolders.has(node.path);
    const isActive = node.kind === 'file' && node.path === activePath;
    const isCodeFile = node.kind === 'file' && codeExtensions.has(getExtension(node.name));

    const handleClick = useCallback(() => {
        if (node.kind === 'folder') {
            onToggleFolder(node.path);
        } else {
            onOpenFile(node.path);
        }
    }, [node, onToggleFolder, onOpenFile]);

    return (
        <>
            <div
                onClick={handleClick}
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
                <span style={{ overflow: 'hidden', textOverflow: 'ellipsis' }}>{node.name}</span>
            </div>
            {node.kind === 'folder' && isExpanded && node.children && (
                <>
                    {node.children.map(child => (
                        <TreeNode
                            key={child.path}
                            node={child}
                            depth={depth + 1}
                            expandedFolders={expandedFolders}
                            activePath={activePath}
                            onToggleFolder={onToggleFolder}
                            onOpenFile={onOpenFile}
                        />
                    ))}
                </>
            )}
        </>
    );
};

function getExtension(name: string): string {
    const idx = name.lastIndexOf('.');
    return idx >= 0 ? name.slice(idx) : '';
}

export { FileExplorer };
