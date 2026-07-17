import React, { useState, useEffect, useRef, useCallback } from 'react';
import { Search, FileCode, FileText, X } from 'lucide-react';
import { useEditorStore, type FileNode } from '../../store/editorStore';

const codeExtensions = new Set([
    '.cs', '.ts', '.tsx', '.js', '.jsx', '.py', '.rb', '.go', '.rs',
    '.java', '.kt', '.swift', '.vue', '.svelte', '.html', '.css',
    '.scss', '.less', '.sql', '.graphql', '.gql', '.proto', '.sh',
    '.ps1', '.bat', '.cmd', '.r', '.m', '.pl', '.php',
]);

const apiBase = import.meta.env.VITE_API_BASE_URL || '/api';

interface QuickOpenProps {
    show: boolean;
    onClose: () => void;
    onSelect: (path: string) => void;
}

const QuickOpen: React.FC<QuickOpenProps> = ({ show, onClose, onSelect }) => {
    const [query, setQuery] = useState('');
    const [results, setResults] = useState<FileNode[]>([]);
    const [selectedIndex, setSelectedIndex] = useState(0);
    const [loading, setLoading] = useState(false);
    const inputRef = useRef<HTMLInputElement>(null);
    const debounceRef = useRef<ReturnType<typeof setTimeout> | null>(null);

    useEffect(() => {
        if (show) {
            setQuery('');
            setSelectedIndex(0);
            fetchResults('');
            setTimeout(() => inputRef.current?.focus(), 50);
        }
    }, [show]);

    const fetchResults = useCallback(async (q: string) => {
        if (!q.trim()) {
            setResults([]);
            return;
        }
        setLoading(true);
        try {
            const res = await fetch(`${apiBase}/v1/files/search?query=${encodeURIComponent(q)}&excludeHidden=true`);
            if (!res.ok) return;
            const data: FileNode[] = await res.json();
            setResults(data.filter(n => n.kind === 'file'));
        } catch (err) {
            console.error('[QuickOpen] Search failed:', err);
        } finally {
            setLoading(false);
        }
    }, []);

    const handleInputChange = (e: React.ChangeEvent<HTMLInputElement>) => {
        const val = e.target.value;
        setQuery(val);
        setSelectedIndex(0);

        if (debounceRef.current) clearTimeout(debounceRef.current);
        debounceRef.current = setTimeout(() => fetchResults(val), 150);
    };

    const handleKeyDown = (e: React.KeyboardEvent) => {
        if (e.key === 'Escape') {
            onClose();
            return;
        }

        if (e.key === 'ArrowDown') {
            e.preventDefault();
            setSelectedIndex(prev => (prev + 1) % results.length);
            return;
        }

        if (e.key === 'ArrowUp') {
            e.preventDefault();
            setSelectedIndex(prev => (prev - 1 + results.length) % results.length);
            return;
        }

        if (e.key === 'Enter' && results.length > 0) {
            e.preventDefault();
            const selected = results[selectedIndex];
            if (selected) {
                onSelect(selected.path);
                onClose();
            }
            return;
        }
    };

    const getExtension = (name: string): string => {
        const idx = name.lastIndexOf('.');
        return idx >= 0 ? name.slice(idx) : '';
    };

    if (!show) return null;

    return (
        <div
            onClick={onClose}
            style={{
                position: 'fixed',
                inset: 0,
                zIndex: 3000,
                display: 'flex',
                justifyContent: 'center',
                paddingTop: 80,
                backgroundColor: 'rgba(0, 0, 0, 0.5)',
            }}
        >
            <div
                onClick={e => e.stopPropagation()}
                style={{
                    position: 'absolute',
                    top: 80,
                    width: 560,
                    maxHeight: 400,
                    backgroundColor: '#2d2d2d',
                    border: '1px solid #555',
                    borderRadius: 6,
                    boxShadow: '0 8px 32px rgba(0, 0, 0, 0.5)',
                    display: 'flex',
                    flexDirection: 'column',
                    overflow: 'hidden',
                }}
            >
                <div style={{
                    display: 'flex',
                    alignItems: 'center',
                    padding: '6px 10px',
                    borderBottom: '1px solid #444',
                    gap: 6,
                }}>
                    <Search size={14} style={{ opacity: 0.5, flexShrink: 0 }} />
                    <input
                        ref={inputRef}
                        value={query}
                        onChange={handleInputChange}
                        onKeyDown={handleKeyDown}
                        placeholder="Type file name to search..."
                        style={{
                            flex: 1,
                            backgroundColor: 'transparent',
                            border: 'none',
                            color: '#e0e0e0',
                            fontSize: 13,
                            padding: '4px 0',
                            outline: 'none',
                        }}
                    />
                    {loading && (
                        <span style={{ fontSize: 11, color: '#888' }}>Searching...</span>
                    )}
                    <button
                        onClick={onClose}
                        style={{
                            background: 'none',
                            border: 'none',
                            cursor: 'pointer',
                            color: '#888',
                            display: 'flex',
                            padding: '2px',
                            flexShrink: 0,
                        }}
                    >
                        <X size={14} />
                    </button>
                </div>

                <div style={{
                    flex: 1,
                    overflow: 'auto',
                    padding: '4px 0',
                }}>
                    {results.length === 0 && !loading && query.trim() && (
                        <div style={{
                            padding: '16px',
                            textAlign: 'center',
                            color: '#888',
                            fontSize: 13,
                        }}>
                            No files found.
                        </div>
                    )}
                    {results.length === 0 && !query.trim() && !loading && (
                        <div style={{
                            padding: '16px',
                            textAlign: 'center',
                            color: '#666',
                            fontSize: 13,
                        }}>
                            Start typing to search files...
                        </div>
                    )}
                    {results.map((node, idx) => {
                        const isCodeFile = codeExtensions.has(getExtension(node.name));
                        const isSelected = idx === selectedIndex;
                        const fileName = node.name;
                        const filePath = node.path;

                        return (
                            <div
                                key={node.path}
                                onMouseDown={() => {
                                    onSelect(node.path);
                                    onClose();
                                }}
                                onMouseEnter={() => setSelectedIndex(idx)}
                                style={{
                                    display: 'flex',
                                    alignItems: 'center',
                                    gap: 8,
                                    padding: '4px 12px',
                                    cursor: 'pointer',
                                    fontSize: 13,
                                    color: isSelected ? '#9cdcfe' : '#cccccc',
                                    backgroundColor: isSelected ? 'rgba(0, 122, 204, 0.3)' : 'transparent',
                                    borderLeft: isSelected ? '2px solid #007acc' : '2px solid transparent',
                                }}
                            >
                                {isCodeFile ? (
                                    <FileCode size={14} style={{ color: '#569cd6', flexShrink: 0 }} />
                                ) : (
                                    <FileText size={14} style={{ color: '#888', flexShrink: 0 }} />
                                )}
                                <span style={{ fontWeight: 500, whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                                    {fileName}
                                </span>
                                <span style={{
                                    color: '#666',
                                    fontSize: 11,
                                    whiteSpace: 'nowrap',
                                    overflow: 'hidden',
                                    textOverflow: 'ellipsis',
                                    marginLeft: 'auto',
                                    flexShrink: 0,
                                }}>
                                    {filePath.replace(fileName, '').replace(/^\//, '').replace(/\/$/, '') || '/'}
                                </span>
                            </div>
                        );
                    })}
                </div>
            </div>
        </div>
    );
};

export { QuickOpen };
