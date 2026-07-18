import React, { useState, useEffect, useRef, useCallback } from 'react';
import { Search, X, FolderOpen } from 'lucide-react';
import { useEditorStore } from '../../store/editorStore';

const apiBase = import.meta.env.VITE_API_BASE_URL || '/api';

interface SearchResult {
    path: string;
    line: number;
    text: string;
    matchIndex: number;
    matchLength: number;
}

interface GroupedResult {
    path: string;
    name: string;
    results: SearchResult[];
    collapsed: boolean;
}

interface SearchInFilesProps {
    show: boolean;
    onClose: () => void;
    onSelect: (path: string, line: number) => void;
}

const SearchInFiles: React.FC<SearchInFilesProps> = ({ show, onClose, onSelect }) => {
    const [query, setQuery] = useState('');
    const [regex, setRegex] = useState(false);
    const [caseSensitive, setCaseSensitive] = useState(false);
    const [wholeWord, setWholeWord] = useState(false);
    const [filePattern, setFilePattern] = useState('');
    const [scope, setScope] = useState<'solution' | 'directory'>('solution');
    const [scopePath, setScopePath] = useState('');
    const [results, setResults] = useState<SearchResult[]>([]);
    const [grouped, setGrouped] = useState<GroupedResult[]>([]);
    const [loading, setLoading] = useState(false);
    const [selectedIndex, setSelectedIndex] = useState(-1);
    const [elapsedMs, setElapsedMs] = useState(0);
    const inputRef = useRef<HTMLInputElement>(null);
    const debounceRef = useRef<ReturnType<typeof setTimeout> | null>(null);

    const activeTabPath = useEditorStore(state => state.activeTabPath);

    useEffect(() => {
        if (show) {
            setQuery('');
            setResults([]);
            setGrouped([]);
            setSelectedIndex(-1);
            if (activeTabPath) {
                const dir = activeTabPath.includes('/')
                    ? activeTabPath.substring(0, activeTabPath.lastIndexOf('/'))
                    : '';
                setScopePath(dir);
            }
            setTimeout(() => inputRef.current?.focus(), 50);
        }
    }, [show, activeTabPath]);

    const fetchResults = useCallback(async (q: string) => {
        if (!q.trim()) {
            setResults([]);
            setGrouped([]);
            return;
        }
        setLoading(true);
        try {
            const params = new URLSearchParams({
                query: q,
                regex: regex.toString(),
                caseSensitive: caseSensitive.toString(),
                wholeWord: wholeWord.toString(),
                excludeHidden: 'true',
            });
            if (filePattern.trim()) params.append('filePattern', filePattern.trim());
            if (scope === 'directory' && scopePath.trim()) params.append('scopePath', scopePath.trim());

            const res = await fetch(`${apiBase}/v1/files/search-content?${params}`);
            if (!res.ok) return;
            const data = await res.json();
            const searchResults: SearchResult[] = data.results || [];
            const capped = searchResults.slice(0, 2000);
            setResults(capped);
            setElapsedMs(data.elapsedMs || 0);

            const fileMap = new Map<string, SearchResult[]>();
            for (const r of capped) {
                if (!fileMap.has(r.path)) fileMap.set(r.path, []);
                fileMap.get(r.path)!.push(r);
            }

            const groupedResults: GroupedResult[] = [];
            for (const [path, fileResults] of fileMap) {
                const name = path.split('/').pop() || path;
                groupedResults.push({ path, name, results: fileResults, collapsed: false });
            }
            groupedResults.sort((a, b) => a.path.localeCompare(b.path));
            setGrouped(groupedResults);
        } catch (err) {
            console.error('[SearchInFiles] Search failed:', err);
        } finally {
            setLoading(false);
        }
    }, [regex, caseSensitive, wholeWord, filePattern, scope, scopePath]);

    const handleInputChange = (e: React.ChangeEvent<HTMLInputElement>) => {
        const val = e.target.value;
        setQuery(val);
        setSelectedIndex(-1);

        if (debounceRef.current) clearTimeout(debounceRef.current);
        debounceRef.current = setTimeout(() => fetchResults(val), 200);
    };

    const handleKeyDown = (e: React.KeyboardEvent) => {
        if (e.key === 'Escape') {
            onClose();
            return;
        }

        if (e.key === 'ArrowDown') {
            e.preventDefault();
            setSelectedIndex(prev => Math.min(prev + 1, displayResults.length - 1));
        } else if (e.key === 'ArrowUp') {
            e.preventDefault();
            setSelectedIndex(prev => Math.max(prev - 1, -1));
        } else if (e.key === 'Enter' && selectedIndex >= 0 && selectedIndex < results.length) {
            e.preventDefault();
            const selected = results[selectedIndex];
            onSelect(selected.path, selected.line);
            onClose();
        }
    };

    const toggleGroup = (groupPath: string) => {
        setGrouped(prev => prev.map(g =>
            g.path === groupPath ? { ...g, collapsed: !g.collapsed } : g
        ));
    };

    const highlightMatch = (text: string, matchIndex: number, matchLength: number) => {
        if (matchIndex < 0 || matchLength <= 0) {
            return escapeHtml(text);
        }
        const before = escapeHtml(text.substring(0, matchIndex));
        const match = escapeHtml(text.substring(matchIndex, matchIndex + matchLength));
        const after = escapeHtml(text.substring(matchIndex + matchLength));
        return `${before}<mark>${match}</mark>${after}`;
    };

    const escapeHtml = (str: string) => {
        return str
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;');
    };

    const totalFiles = grouped.length;
    const totalResults = results.length;
    const maxRendered = 500;
    const displayResults = results.slice(0, maxRendered);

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
                backgroundColor: 'rgba(0, 0, 0, 0.4)',
            }}
        >
            <div
                onClick={e => e.stopPropagation()}
                onKeyDown={handleKeyDown}
                tabIndex={-1}
                style={{
                    position: 'absolute',
                    top: 60,
                    width: 700,
                    maxHeight: 520,
                    backgroundColor: '#2d2d2d',
                    border: '1px solid #555',
                    borderRadius: 6,
                    boxShadow: '0 8px 32px rgba(0, 0, 0, 0.5)',
                    display: 'flex',
                    flexDirection: 'column',
                    overflow: 'hidden',
                    outline: 'none',
                }}
            >
                <div style={{
                    padding: '10px 12px 8px',
                    borderBottom: '1px solid #444',
                    display: 'flex',
                    flexDirection: 'column',
                    gap: 6,
                }}>
                    <div style={{ display: 'flex', gap: 6, alignItems: 'center' }}>
                        <Search size={14} style={{ opacity: 0.5, flexShrink: 0 }} />
                        <input
                            ref={inputRef}
                            value={query}
                            onChange={handleInputChange}
                            onKeyDown={handleKeyDown}
                            placeholder="Search in files..."
                            style={{
                                flex: 1,
                                backgroundColor: '#3c3c3c',
                                border: '1px solid #555',
                                borderRadius: 3,
                                color: '#e0e0e0',
                                fontSize: 13,
                                padding: '5px 8px',
                                outline: 'none',
                            }}
                        />
                        <button
                            onClick={() => { setRegex(!regex); }}
                            title="Regular expression"
                            style={{
                                background: regex ? '#094771' : 'none',
                                border: 'none',
                                cursor: 'pointer',
                                color: regex ? '#569cd6' : '#888',
                                fontSize: 11,
                                fontWeight: 'bold',
                                padding: '3px 6px',
                                borderRadius: 3,
                                fontFamily: 'monospace',
                            }}
                        >
                            .*
                        </button>
                        <button
                            onClick={() => { setCaseSensitive(!caseSensitive); }}
                            title="Match case"
                            style={{
                                background: caseSensitive ? '#094771' : 'none',
                                border: 'none',
                                cursor: 'pointer',
                                color: caseSensitive ? '#569cd6' : '#888',
                                fontSize: 12,
                                fontWeight: 'bold',
                                padding: '3px 6px',
                                borderRadius: 3,
                            }}
                        >
                            Aa
                        </button>
                        <button
                            onClick={() => { setWholeWord(!wholeWord); }}
                            title="Whole words"
                            style={{
                                background: wholeWord ? '#094771' : 'none',
                                border: 'none',
                                cursor: 'pointer',
                                color: wholeWord ? '#569cd6' : '#888',
                                fontSize: 11,
                                fontWeight: 'bold',
                                padding: '3px 6px',
                                borderRadius: 3,
                                fontFamily: 'monospace',
                            }}
                        >
                            \w
                        </button>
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
                    <div style={{ display: 'flex', gap: 6, alignItems: 'center' }}>
                        <input
                            value={filePattern}
                            onChange={e => setFilePattern(e.target.value)}
                            placeholder="File pattern (*.cs, *.ts)"
                            style={{
                                flex: 1,
                                backgroundColor: '#3c3c3c',
                                border: '1px solid #555',
                                borderRadius: 3,
                                color: '#e0e0e0',
                                fontSize: 12,
                                padding: '3px 8px',
                                outline: 'none',
                            }}
                        />
                        <div style={{ display: 'flex', gap: 2, alignItems: 'center' }}>
                            <FolderOpen size={12} style={{ opacity: 0.5 }} />
                            <select
                                value={scope}
                                onChange={e => setScope(e.target.value as 'solution' | 'directory')}
                                style={{
                                    backgroundColor: '#3c3c3c',
                                    border: '1px solid #555',
                                    borderRadius: 3,
                                    color: '#e0e0e0',
                                    fontSize: 12,
                                    padding: '3px 6px',
                                    outline: 'none',
                                    cursor: 'pointer',
                                }}
                            >
                                <option value="solution">Solution</option>
                                <option value="directory">Directory</option>
                            </select>
                        </div>
                        {scope === 'directory' && (
                            <input
                                value={scopePath}
                                onChange={e => setScopePath(e.target.value)}
                                placeholder="Directory path..."
                                style={{
                                    flex: 1,
                                    backgroundColor: '#3c3c3c',
                                    border: '1px solid #555',
                                    borderRadius: 3,
                                    color: '#e0e0e0',
                                    fontSize: 12,
                                    padding: '3px 8px',
                                    outline: 'none',
                                }}
                            />
                        )}
                    </div>
                </div>

                <div style={{
                    flex: 1,
                    overflow: 'auto',
                    padding: '4px 0',
                }}>
                    {loading && (
                        <div style={{
                            padding: '16px',
                            textAlign: 'center',
                            color: '#888',
                            fontSize: 13,
                        }}>
                            Searching...
                        </div>
                    )}
                    {!loading && query.trim() && totalResults === 0 && (
                        <div style={{
                            padding: '16px',
                            textAlign: 'center',
                            color: '#888',
                            fontSize: 13,
                        }}>
                            No results found.
                        </div>
                    )}
                    {!loading && query.trim() && totalResults > 0 && (
                        <div style={{
                            padding: '4px 12px',
                            fontSize: 11,
                            color: '#666',
                        }}>
                            {totalResults} result{totalResults !== 1 ? 's' : ''} in {totalFiles} file{totalFiles !== 1 ? 's' : ''} ({elapsedMs}ms)
                            {totalResults > maxRendered ? ` — showing first ${maxRendered}` : ''}
                        </div>
                    )}
                    {!loading && grouped.map(group => (
                        <div key={group.path}>
                            <div
                                onClick={() => toggleGroup(group.path)}
                                style={{
                                    display: 'flex',
                                    alignItems: 'center',
                                    gap: 6,
                                    padding: '3px 12px',
                                    cursor: 'pointer',
                                    fontSize: 12,
                                    color: '#dcb67a',
                                    backgroundColor: 'rgba(255, 255, 255, 0.03)',
                                    userSelect: 'none',
                                }}
                                onMouseEnter={e => {
                                    (e.currentTarget as HTMLDivElement).style.backgroundColor = 'rgba(255, 255, 255, 0.06)';
                                }}
                                onMouseLeave={e => {
                                    (e.currentTarget as HTMLDivElement).style.backgroundColor = 'rgba(255, 255, 255, 0.03)';
                                }}
                            >
                                <span style={{ fontSize: 10, opacity: 0.7 }}>
                                    {group.collapsed ? '▶' : '▼'}
                                </span>
                                <span style={{ fontWeight: 500 }}>{group.name}</span>
                                <span style={{ color: '#666', fontSize: 11 }}>
                                    ({group.results.length})
                                </span>
                                <span style={{ marginLeft: 'auto', color: '#666', fontSize: 11 }}>
                                    {group.path}
                                </span>
                            </div>
                            {!group.collapsed && group.results.slice(0, maxRendered).map((r, i) => {
                                const globalIdx = displayResults.indexOf(r);
                                const isSelected = globalIdx === selectedIndex;

                                return (
                                    <div
                                        key={i}
                                        onMouseDown={() => {
                                            onSelect(r.path, r.line);
                                            onClose();
                                        }}
                                        onMouseEnter={() => {
                                            if (globalIdx < maxRendered) setSelectedIndex(globalIdx);
                                        }}
                                        style={{
                                            display: 'flex',
                                            alignItems: 'baseline',
                                            padding: '1px 12px 1px 28px',
                                            cursor: 'pointer',
                                            fontSize: 13,
                                            fontFamily: "'Consolas', 'Courier New', monospace",
                                            color: isSelected ? '#9cdcfe' : '#cccccc',
                                            backgroundColor: isSelected ? 'rgba(0, 122, 204, 0.3)' : 'transparent',
                                            borderLeft: isSelected ? '2px solid #007acc' : '2px solid transparent',
                                            overflow: 'hidden',
                                            textOverflow: 'ellipsis',
                                            whiteSpace: 'nowrap',
                                        }}
                                    >
                                        <span style={{
                                            color: '#666',
                                            fontSize: 11,
                                            minWidth: 40,
                                            textAlign: 'right',
                                            marginRight: 12,
                                            flexShrink: 0,
                                        }}>
                                            {r.line}
                                        </span>
                                        <span
                                            style={{ flex: 1, minWidth: 0 }}
                                            dangerouslySetInnerHTML={{
                                                __html: highlightMatch(r.text, r.matchIndex, r.matchLength),
                                            }}
                                        />
                                    </div>
                                );
                            })}
                        </div>
                    ))}
                    {!loading && !query.trim() && (
                        <div style={{
                            padding: '16px',
                            textAlign: 'center',
                            color: '#666',
                            fontSize: 13,
                        }}>
                            Start typing to search file contents...
                        </div>
                    )}
                </div>
            </div>
        </div>
    );
};

export { SearchInFiles };
