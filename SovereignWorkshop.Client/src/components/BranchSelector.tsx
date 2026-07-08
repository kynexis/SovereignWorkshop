import React, { useCallback, useEffect, useRef, useState } from 'react';
import { GitBranch, GitCommit, Plus, Trash2, ChevronDown, Check, GitMerge, GitPullRequest } from 'lucide-react';
import { getGitBranches, checkoutBranch, createBranch, deleteBranch, gitMerge, gitRebase, type GitBranchEntry } from '../services/gitApi';

interface BranchSelectorProps {
    onBranchChange: () => void;
}

interface ContextMenuState {
    x: number;
    y: number;
    branch: GitBranchEntry;
}

interface ActionConfirmState {
    branch: GitBranchEntry;
    action: 'merge' | 'rebase';
}

const BranchSelector: React.FC<BranchSelectorProps> = ({ onBranchChange }) => {
    const [branches, setBranches] = useState<GitBranchEntry[]>([]);
    const [currentBranch, setCurrentBranch] = useState('');
    const [isOpen, setIsOpen] = useState(false);
    const [loading, setLoading] = useState(true);
    const [creating, setCreating] = useState(false);
    const [newBranchName, setNewBranchName] = useState('');
    const [contextMenu, setContextMenu] = useState<ContextMenuState | null>(null);
    const [deleting, setDeleting] = useState<GitBranchEntry | null>(null);
    const [actionConfirm, setActionConfirm] = useState<ActionConfirmState | null>(null);
    const [actionLoading, setActionLoading] = useState(false);
    const [error, setError] = useState<string | null>(null);
    const [success, setSuccess] = useState<string | null>(null);
    const dropdownRef = useRef<HTMLDivElement>(null);
    const inputRef = useRef<HTMLInputElement>(null);

    const loadBranches = useCallback(async () => {
        setLoading(true);
        setError(null);
        setSuccess(null);
        try {
            const resp = await getGitBranches();
            setBranches(resp.branches);
            setCurrentBranch(resp.currentBranch);
        } catch (err: any) {
            setError(err.message || 'Failed to load branches');
        } finally {
            setLoading(false);
        }
    }, []);

    useEffect(() => {
        loadBranches();
    }, [loadBranches]);

    useEffect(() => {
        const handleClick = (e: MouseEvent) => {
            if (dropdownRef.current && !dropdownRef.current.contains(e.target as Node)) {
                setIsOpen(false);
                setContextMenu(null);
            }
        };
        const handleKey = (e: KeyboardEvent) => {
            if (e.key === 'Escape') {
                setIsOpen(false);
                setContextMenu(null);
                setDeleting(null);
            }
        };
        document.addEventListener('mousedown', handleClick);
        document.addEventListener('keydown', handleKey);
        return () => {
            document.removeEventListener('mousedown', handleClick);
            document.removeEventListener('keydown', handleKey);
        };
    }, []);

    useEffect(() => {
        if (creating && inputRef.current) {
            inputRef.current.focus();
        }
    }, [creating]);

    const handleToggle = useCallback(() => {
        setIsOpen(prev => !prev);
        setContextMenu(null);
    }, []);

    const handleCreate = useCallback(async () => {
        const trimmed = newBranchName.trim();
        if (!trimmed) return;

        setError(null);
        setSuccess(null);
        try {
            await createBranch(trimmed);
            setSuccess(`Created branch '${trimmed}'`);
            setCreating(false);
            setNewBranchName('');
            await loadBranches();
            onBranchChange();
        } catch (err: any) {
            setError(err.message || 'Failed to create branch');
        }
    }, [newBranchName, loadBranches, onBranchChange]);

    const handleCheckout = useCallback(async (branchName: string) => {
        setContextMenu(null);
        setError(null);
        setSuccess(null);
        try {
            await checkoutBranch(branchName);
            setSuccess(`Checked out '${branchName}'`);
            await loadBranches();
            onBranchChange();
        } catch (err: any) {
            setError(err.message || 'Failed to checkout branch');
        }
    }, [loadBranches, onBranchChange]);

    const handleDelete = useCallback(async () => {
        if (!deleting) return;
        setError(null);
        setSuccess(null);
        try {
            await deleteBranch(deleting.name);
            setSuccess(`Deleted branch '${deleting.name}'`);
            setDeleting(null);
            await loadBranches();
            onBranchChange();
        } catch (err: any) {
            setError(err.message || 'Failed to delete branch');
        }
    }, [deleting, loadBranches, onBranchChange]);

    const handleMerge = useCallback(async (branchName: string) => {
        setContextMenu(null);
        setActionConfirm({ branch: branches.find(b => b.name === branchName)!, action: 'merge' });
    }, [branches]);

    const handleRebase = useCallback(async (branchName: string) => {
        setContextMenu(null);
        setActionConfirm({ branch: branches.find(b => b.name === branchName)!, action: 'rebase' });
    }, [branches]);

    const handleActionConfirm = useCallback(async () => {
        if (!actionConfirm || actionLoading) return;
        setError(null);
        setSuccess(null);
        setActionLoading(true);
        try {
            if (actionConfirm.action === 'merge') {
                const resp = await gitMerge(actionConfirm.branch.name);
                if (resp.hasConflicts) {
                    setSuccess(`Merge has conflicts — resolve them below`);
                } else {
                    setSuccess(resp.message);
                }
            } else {
                const resp = await gitRebase(actionConfirm.branch.name);
                if (resp.hasConflicts) {
                    setSuccess(`Rebase has conflicts — resolve them below`);
                } else {
                    setSuccess(resp.message);
                }
            }
            setActionConfirm(null);
            await loadBranches();
            onBranchChange();
        } catch (err: any) {
            setError(err.message || `Failed to ${actionConfirm.action}`);
            setActionConfirm(null);
        } finally {
            setActionLoading(false);
        }
    }, [actionConfirm, actionLoading, loadBranches, onBranchChange]);

    const formatRelativeDate = (dateStr: string) => {
        const date = new Date(dateStr);
        const now = new Date();
        const diffMs = now.getTime() - date.getTime();
        const diffSec = Math.floor(diffMs / 1000);
        const diffMin = Math.floor(diffSec / 60);
        const diffHour = Math.floor(diffMin / 60);
        const diffDay = Math.floor(diffHour / 24);
        const diffWeek = Math.floor(diffDay / 7);
        const diffMonth = Math.floor(diffDay / 30);

        if (diffSec < 60) return 'just now';
        if (diffMin < 60) return `${diffMin}m ago`;
        if (diffHour < 24) return `${diffHour}h ago`;
        if (diffDay < 7) return `${diffDay}d ago`;
        if (diffWeek < 4) return `${diffWeek}w ago`;
        return `${diffMonth}mo ago`;
    };

    return (
        <div ref={dropdownRef} style={{ position: 'relative' }}>
            <div
                onClick={handleToggle}
                style={{
                    display: 'flex',
                    alignItems: 'center',
                    gap: 4,
                    padding: '2px 6px',
                    fontSize: 12,
                    color: '#e0e0e0',
                    cursor: 'pointer',
                    borderRadius: 3,
                    userSelect: 'none',
                }}
                onMouseEnter={e => {
                    (e.currentTarget as HTMLDivElement).style.backgroundColor = 'rgba(255, 255, 255, 0.06)';
                }}
                onMouseLeave={e => {
                    (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
                }}
            >
                <GitBranch size={13} style={{ color: '#6796e6' }} />
                <span style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', maxWidth: 120 }}>
                    {loading ? '...' : currentBranch || '(none)'}
                </span>
                <ChevronDown size={11} style={{ opacity: 0.6 }} />
            </div>

            {isOpen && (
                <div style={{
                    position: 'absolute',
                    top: '100%',
                    right: 0,
                    zIndex: 3000,
                    marginTop: 4,
                    minWidth: 280,
                    maxWidth: 360,
                    backgroundColor: '#2d2d2d',
                    border: '1px solid #555',
                    borderRadius: 6,
                    boxShadow: '0 8px 24px rgba(0, 0, 0, 0.5)',
                    fontFamily: "'Segoe UI', system-ui, sans-serif",
                    overflow: 'hidden',
                }}>
                    <div style={{ padding: '8px 10px', borderBottom: '1px solid #444' }}>
                        {creating ? (
                            <div style={{ display: 'flex', gap: 4 }}>
                                <input
                                    ref={inputRef}
                                    value={newBranchName}
                                    onChange={e => setNewBranchName(e.target.value)}
                                    onKeyDown={e => {
                                        if (e.key === 'Enter') handleCreate();
                                        if (e.key === 'Escape') { setCreating(false); setNewBranchName(''); }
                                    }}
                                    onBlur={handleCreate}
                                    placeholder="Branch name..."
                                    style={{
                                        flex: 1,
                                        backgroundColor: '#3c3c3c',
                                        border: '1px solid #007acc',
                                        borderRadius: 3,
                                        color: '#e0e0e0',
                                        fontSize: 12,
                                        padding: '4px 8px',
                                        outline: 'none',
                                    }}
                                />
                                <button
                                    onClick={() => { setCreating(false); setNewBranchName(''); }}
                                    style={{
                                        padding: '4px 8px',
                                        fontSize: 11,
                                        backgroundColor: '#3c3c3c',
                                        color: '#ccc',
                                        border: '1px solid #555',
                                        borderRadius: 3,
                                        cursor: 'pointer',
                                    }}
                                >
                                    Cancel
                                </button>
                            </div>
                        ) : (
                            <div
                                onClick={() => setCreating(true)}
                                style={{
                                    display: 'flex',
                                    alignItems: 'center',
                                    gap: 6,
                                    padding: '4px 0',
                                    fontSize: 12,
                                    color: '#888',
                                    cursor: 'pointer',
                                }}
                                onMouseEnter={e => {
                                    (e.currentTarget as HTMLDivElement).style.color = '#ccc';
                                }}
                                onMouseLeave={e => {
                                    (e.currentTarget as HTMLDivElement).style.color = '#888';
                                }}
                            >
                                <Plus size={13} />
                                <span>Create branch...</span>
                            </div>
                        )}
                    </div>

                    <div style={{ maxHeight: 240, overflow: 'auto' }}>
                        {branches.map(branch => {
                            const isCurrent = branch.name === currentBranch;
                            return (
                                <div
                                    key={branch.name}
                                    style={{
                                        display: 'flex',
                                        alignItems: 'center',
                                        padding: '4px 10px',
                                        fontSize: 12,
                                        color: isCurrent ? '#6796e6' : '#cccccc',
                                        cursor: 'pointer',
                                        backgroundColor: isCurrent ? 'rgba(0, 122, 204, 0.15)' : 'transparent',
                                    }}
                                    onClick={() => {
                                        if (!isCurrent) handleCheckout(branch.name);
                                    }}
                                    onContextMenu={e => {
                                        e.preventDefault();
                                        setContextMenu({ x: e.clientX, y: e.clientY, branch });
                                    }}
                                    onMouseEnter={e => {
                                        if (!isCurrent) {
                                            (e.currentTarget as HTMLDivElement).style.backgroundColor = 'rgba(255, 255, 255, 0.06)';
                                        }
                                    }}
                                    onMouseLeave={e => {
                                        if (!isCurrent) {
                                            (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
                                        }
                                    }}
                                >
                                    {isCurrent && <Check size={13} style={{ marginRight: 6, flexShrink: 0 }} />}
                                    {!isCurrent && <span style={{ width: 19, marginRight: 6, flexShrink: 0 }} />}
                                    <GitBranch size={12} style={{ marginRight: 6, opacity: 0.6, flexShrink: 0 }} />
                                    <span style={{ flex: 1, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                                        {branch.name}
                                    </span>
                                    {branch.aheadBy > 0 && (
                                        <span style={{ fontSize: 10, color: '#6796e6', marginLeft: 4, flexShrink: 0, fontWeight: 600 }}>
                                            +{branch.aheadBy}
                                        </span>
                                    )}
                                    <span style={{ fontSize: 10, color: '#666', marginLeft: 4, flexShrink: 0 }}>
                                        {branch.lastCommitShortSha}
                                    </span>
                                    <span style={{ fontSize: 10, color: '#555', marginLeft: 4, flexShrink: 0 }}>
                                        {formatRelativeDate(branch.lastCommitDate)}
                                    </span>
                                </div>
                            );
                        })}
                        {branches.length === 0 && !loading && (
                            <div style={{ padding: '12px', fontSize: 12, color: '#888', textAlign: 'center' }}>
                                No branches
                            </div>
                        )}
                    </div>

                    {(error || success) && (
                        <div style={{
                            padding: '6px 10px',
                            fontSize: 11,
                            color: error ? '#f48771' : '#6a9955',
                            backgroundColor: error ? 'rgba(224, 108, 117, 0.1)' : 'rgba(106, 153, 85, 0.1)',
                            borderTop: '1px solid #444',
                        }}>
                            {error || success}
                        </div>
                    )}
                </div>
            )}

            {contextMenu && (
                <ContextMenu
                    x={contextMenu.x}
                    y={contextMenu.y}
                    branch={contextMenu.branch}
                    isCurrent={contextMenu.branch.name === currentBranch}
                    onCheckout={() => handleCheckout(contextMenu.branch.name)}
                    onDelete={() => setDeleting(contextMenu.branch)}
                    onMerge={() => handleMerge(contextMenu.branch.name)}
                    onRebase={() => handleRebase(contextMenu.branch.name)}
                />
            )}

            {deleting && (
                <DeleteConfirmModal
                    name={deleting.name}
                    onConfirm={handleDelete}
                    onCancel={() => setDeleting(null)}
                />
            )}

            {actionConfirm && (
                <ActionConfirmModal
                    branch={actionConfirm.branch}
                    action={actionConfirm.action}
                    onConfirm={handleActionConfirm}
                    onCancel={() => setActionConfirm(null)}
                    loading={actionLoading}
                />
            )}
        </div>
    );
};

interface ContextMenuProps {
    x: number;
    y: number;
    branch: GitBranchEntry;
    isCurrent: boolean;
    onCheckout: () => void;
    onDelete: () => void;
    onMerge: () => void;
    onRebase: () => void;
}

const ContextMenu: React.FC<ContextMenuProps> = ({ x, y, branch, isCurrent, onCheckout, onDelete, onMerge, onRebase }) => {
    const menuRef = useRef<HTMLDivElement>(null);
    const [adjustedPos, setAdjustedPos] = useState({ left: x, top: y });

    useEffect(() => {
        if (!menuRef.current) return;
        const rect = menuRef.current.getBoundingClientRect();
        const vw = window.innerWidth;
        const vh = window.innerHeight;
        setAdjustedPos({
            left: x + rect.width > vw ? x - rect.width : x,
            top: y + rect.height > vh ? y - rect.height : y,
        });
    }, []);

    useEffect(() => {
        const handleClick = (e: MouseEvent) => {
            if (menuRef.current && !menuRef.current.contains(e.target as Node)) {
                // Let parent handle cleanup
            }
        };
        document.addEventListener('mousedown', handleClick);
        return () => document.removeEventListener('mousedown', handleClick);
    }, []);

    return (
        <div
            ref={menuRef}
            style={{
                position: 'fixed',
                left: adjustedPos.left,
                top: adjustedPos.top,
                zIndex: 4000,
                backgroundColor: '#2d2d2d',
                border: '1px solid #555',
                borderRadius: 4,
                padding: '4px 0',
                minWidth: 180,
                boxShadow: '0 4px 16px rgba(0, 0, 0, 0.4)',
                fontFamily: "'Segoe UI', system-ui, sans-serif",
            }}
        >
            {!isCurrent && (
                <>
                    <div
                        onClick={onCheckout}
                        style={{
                            display: 'flex',
                            alignItems: 'center',
                            gap: 8,
                            padding: '6px 16px',
                            fontSize: 12,
                            color: '#cccccc',
                            cursor: 'pointer',
                        }}
                        onMouseEnter={e => {
                            (e.currentTarget as HTMLDivElement).style.backgroundColor = '#094771';
                        }}
                        onMouseLeave={e => {
                            (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
                        }}
                    >
                        <GitCommit size={13} style={{ opacity: 0.7 }} />
                        <span>Checkout</span>
                    </div>
                    <div
                        onClick={onMerge}
                        style={{
                            display: 'flex',
                            alignItems: 'center',
                            gap: 8,
                            padding: '6px 16px',
                            fontSize: 12,
                            color: '#6a9955',
                            cursor: 'pointer',
                        }}
                        onMouseEnter={e => {
                            (e.currentTarget as HTMLDivElement).style.backgroundColor = '#094771';
                        }}
                        onMouseLeave={e => {
                            (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
                        }}
                    >
                        <GitMerge size={13} style={{ opacity: 0.7 }} />
                        <span>Merge into current</span>
                    </div>
                    <div
                        onClick={onRebase}
                        style={{
                            display: 'flex',
                            alignItems: 'center',
                            gap: 8,
                            padding: '6px 16px',
                            fontSize: 12,
                            color: '#d19a66',
                            cursor: 'pointer',
                        }}
                        onMouseEnter={e => {
                            (e.currentTarget as HTMLDivElement).style.backgroundColor = '#094771';
                        }}
                        onMouseLeave={e => {
                            (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
                        }}
                    >
                        <GitPullRequest size={13} style={{ opacity: 0.7 }} />
                        <span>Rebase current onto</span>
                    </div>
                </>
            )}
            <div
                onClick={onDelete}
                style={{
                    display: 'flex',
                    alignItems: 'center',
                    gap: 8,
                    padding: '6px 16px',
                    fontSize: 12,
                    color: '#f48771',
                    cursor: 'pointer',
                }}
                onMouseEnter={e => {
                    (e.currentTarget as HTMLDivElement).style.backgroundColor = '#094771';
                }}
                onMouseLeave={e => {
                    (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
                }}
            >
                <Trash2 size={13} style={{ opacity: 0.7 }} />
                <span>Delete</span>
            </div>
        </div>
    );
};

interface DeleteConfirmModalProps {
    name: string;
    onConfirm: () => void;
    onCancel: () => void;
}

const DeleteConfirmModal: React.FC<DeleteConfirmModalProps> = ({ name, onConfirm, onCancel }) => {
    return (
        <div
            onClick={onCancel}
            style={{
                position: 'fixed',
                inset: 0,
                zIndex: 5000,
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
                    minWidth: 340,
                    maxWidth: 420,
                    fontFamily: "'Segoe UI', system-ui, sans-serif",
                }}
            >
                <p style={{
                    margin: '0 0 20px',
                    fontSize: 13,
                    color: '#ccc',
                    lineHeight: 1.5,
                }}>
                    Are you sure you want to delete branch <strong>{name}</strong>?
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

interface ActionConfirmModalProps {
    branch: GitBranchEntry;
    action: 'merge' | 'rebase';
    onConfirm: () => void;
    onCancel: () => void;
    loading: boolean;
}

const ActionConfirmModal: React.FC<ActionConfirmModalProps> = ({ branch, action, onConfirm, onCancel, loading }) => {
    const isMerge = action === 'merge';
    const title = isMerge ? `Merge "${branch.name}" into current?` : `Rebase current onto "${branch.name}"?`;
    const desc = isMerge
        ? `This will merge branch "${branch.name}" into your current branch.`
        : `This will rebase your current branch onto "${branch.name}".`;

    return (
        <div
            onClick={onCancel}
            style={{
                position: 'fixed',
                inset: 0,
                zIndex: 5000,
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
                    minWidth: 340,
                    maxWidth: 420,
                    fontFamily: "'Segoe UI', system-ui, sans-serif",
                }}
            >
                <p style={{
                    margin: '0 0 8px',
                    fontSize: 14,
                    fontWeight: 600,
                    color: '#e0e0e0',
                    lineHeight: 1.4,
                }}>
                    {title}
                </p>
                <p style={{
                    margin: '0 0 20px',
                    fontSize: 12,
                    color: '#999',
                    lineHeight: 1.5,
                }}>
                    {desc}
                </p>
                <div style={{
                    display: 'flex',
                    justifyContent: 'flex-end',
                    gap: 8,
                }}>
                    <button
                        onClick={onCancel}
                        disabled={loading}
                        style={{
                            padding: '4px 14px',
                            fontSize: 12,
                            backgroundColor: '#3c3c3c',
                            color: '#ccc',
                            border: '1px solid #555',
                            borderRadius: 3,
                            cursor: loading ? 'not-allowed' : 'pointer',
                            opacity: loading ? 0.5 : 1,
                        }}
                    >
                        Cancel
                    </button>
                    <button
                        onClick={onConfirm}
                        disabled={loading}
                        style={{
                            padding: '4px 14px',
                            fontSize: 12,
                            backgroundColor: isMerge ? '#6a9955' : '#d19a66',
                            color: '#fff',
                            border: `1px solid ${isMerge ? '#6a9955' : '#d19a66'}`,
                            borderRadius: 3,
                            cursor: loading ? 'not-allowed' : 'pointer',
                            opacity: loading ? 0.5 : 1,
                        }}
                    >
                        {loading ? '...' : (isMerge ? 'Merge' : 'Rebase')}
                    </button>
                </div>
            </div>
        </div>
    );
};

export { BranchSelector };
