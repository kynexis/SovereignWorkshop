import React, { useCallback, useEffect, useState } from 'react';
import { GitCommit, RefreshCw, ChevronRight, ChevronDown } from 'lucide-react';
import { getGitLog, type GitCommitEntry } from '../../services/gitApi';
import { BranchSelector } from './BranchSelector';

interface CommitHistoryProps {
    onClose: () => void;
}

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

const formatExactDate = (dateStr: string) => {
    const date = new Date(dateStr);
    return date.toLocaleString(undefined, {
        year: 'numeric',
        month: 'short',
        day: 'numeric',
        hour: '2-digit',
        minute: '2-digit',
    });
};

const CommitHistory: React.FC<CommitHistoryProps> = ({ onClose }) => {
    const [commits, setCommits] = useState<GitCommitEntry[]>([]);
    const [expandedShas, setExpandedShas] = useState<Set<string>>(new Set());
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState<string | null>(null);

    const loadLog = useCallback(async () => {
        setLoading(true);
        setError(null);
        try {
            const resp = await getGitLog(100);
            setCommits(resp.commits);
        } catch (err: any) {
            setError(err.message || 'Failed to load commit history');
        } finally {
            setLoading(false);
        }
    }, []);

    useEffect(() => {
        loadLog();
    }, [loadLog]);

    const toggleExpand = useCallback((sha: string) => {
        setExpandedShas(prev => {
            const next = new Set(prev);
            if (next.has(sha)) {
                next.delete(sha);
            } else {
                next.add(sha);
            }
            return next;
        });
    }, []);

    return (
        <div className="control-panel" style={{ display: 'flex', flexDirection: 'column', height: '100%' }}>
            <div style={{
                display: 'flex', alignItems: 'center', justifyContent: 'space-between',
                padding: '8px 12px', borderBottom: '1px solid #333',
            }}>
                <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                    <GitCommit size={14} style={{ color: '#6796e6' }} />
                    <h4 style={{ margin: 0, fontSize: 13, fontWeight: 600 }}>Commit History</h4>
                </div>
                <div style={{ display: 'flex', gap: 4, alignItems: 'center' }}>
                    <BranchSelector onBranchChange={loadLog} />
                    <button
                        className="btn-ghost"
                        onClick={loadLog}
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
                ) : error ? (
                    <div style={{
                        padding: '8px 12px',
                        fontSize: 12,
                        color: '#f48771',
                        backgroundColor: 'rgba(224, 108, 117, 0.1)',
                        border: '1px solid rgba(224, 108, 117, 0.3)',
                        borderRadius: 4,
                        margin: '8px',
                    }}>
                        {error}
                    </div>
                ) : commits.length === 0 ? (
                    <div style={{ padding: '12px', color: '#888', fontSize: 12 }}>No commits</div>
                ) : (
                    commits.map(commit => {
                        const isExpanded = expandedShas.has(commit.sha);
                        const lines = commit.message.split('\n');
                        const firstLine = lines[0];
                        const hasBody = lines.length > 1;
                        return (
                            <div key={commit.sha}>
                                <div
                                    onClick={() => toggleExpand(commit.sha)}
                                    style={{
                                        display: 'flex',
                                        alignItems: 'flex-start',
                                        padding: '4px 12px',
                                        fontSize: 12,
                                        lineHeight: '20px',
                                        color: '#cccccc',
                                        cursor: 'pointer',
                                        userSelect: 'none',
                                    }}
                                    onMouseEnter={e => {
                                        (e.currentTarget as HTMLDivElement).style.backgroundColor = 'rgba(255, 255, 255, 0.06)';
                                    }}
                                    onMouseLeave={e => {
                                        (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
                                    }}
                                >
                                    <span style={{ width: 16, display: 'inline-flex', marginRight: 4, flexShrink: 0, marginTop: 1 }}>
                                        {isExpanded ? <ChevronDown size={11} style={{ opacity: 0.5 }} /> : <ChevronRight size={11} style={{ opacity: 0.5 }} />}
                                    </span>
                                    <span style={{
                                        fontFamily: "'Cascadia Code', 'Fira Code', monospace",
                                        fontSize: 11,
                                        color: '#6796e6',
                                        marginRight: 8,
                                        flexShrink: 0,
                                    }}>
                                        {commit.shortSha}
                                    </span>
                                    <div style={{ flex: 1, minWidth: 0 }}>
                                        <div style={{
                                            overflow: 'hidden',
                                            textOverflow: 'ellipsis',
                                            whiteSpace: 'nowrap',
                                        }}>
                                            {firstLine}
                                            {hasBody && <span style={{ color: '#555', marginLeft: 2 }}>&hellip;</span>}
                                        </div>
                                        <div style={{
                                            display: 'flex',
                                            gap: 6,
                                            marginTop: 1,
                                            fontSize: 10,
                                            color: '#666',
                                        }}>
                                            <span>{commit.authorName}</span>
                                            <span>{formatRelativeDate(commit.when)}</span>
                                        </div>
                                    </div>
                                </div>
                                {isExpanded && (
                                    <div style={{
                                        marginLeft: 32,
                                        padding: '4px 8px',
                                        fontSize: 11,
                                        lineHeight: '18px',
                                        color: '#888',
                                        backgroundColor: 'rgba(255, 255, 255, 0.02)',
                                        borderBottom: '1px solid #2a2a2a',
                                    }}>
                                        {hasBody && (
                                            <div style={{
                                                marginBottom: 6,
                                                padding: '4px 8px',
                                                backgroundColor: 'rgba(0, 0, 0, 0.2)',
                                                borderRadius: 3,
                                                whiteSpace: 'pre-wrap',
                                                fontSize: 11,
                                                color: '#aaa',
                                            }}>
                                                {commit.message}
                                            </div>
                                        )}
                                        <div>
                                            <span style={{ color: '#666' }}>SHA: </span>
                                            <span style={{ fontFamily: "'Cascadia Code', 'Fira Code', monospace" }}>{commit.sha}</span>
                                        </div>
                                        <div>
                                            <span style={{ color: '#666' }}>Author: </span>
                                            <span>{commit.authorName} &lt;{commit.authorEmail}&gt;</span>
                                        </div>
                                        <div>
                                            <span style={{ color: '#666' }}>Date: </span>
                                            <span>{formatExactDate(commit.when)}</span>
                                        </div>
                                    </div>
                                )}
                            </div>
                        );
                    })
                )}
            </div>
        </div>
    );
};

export { CommitHistory };
