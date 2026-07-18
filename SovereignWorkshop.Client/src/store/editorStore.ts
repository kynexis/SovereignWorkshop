import { create } from 'zustand';
import { subscribeWithSelector } from 'zustand/middleware';
import { modelCache } from '../services/modelCache';

export interface FileNode {
    name: string;
    path: string;
    kind: 'file' | 'folder';
    lastModified?: string;
    size?: number;
    children?: FileNode[];
    isLoaded?: boolean;
}

export interface TabEntry {
    path: string;
    content: string;
    language: string;
    lastModified: string;
    diskVersion: number;
    isDirty: boolean;
}

// Legacy type — kept for backward compatibility with existing consumers
export interface OpenFile {
    path: string;
    content: string;
    language: string;
    lastModified: string;
    diskVersion: number;
}

interface EditorState {
    workspaceRoot: string;
    fileTree: FileNode[];
    expandedFolders: Set<string>;
    openTabs: Record<string, TabEntry>;
    activeTabPath: string | null;
    activeFile: OpenFile | null;
    dirtyFiles: Map<string, boolean>;
    diskChangedFiles: Set<string>;
    showHidden: boolean;
    loading: boolean;
    treeLoaded: boolean;

    // Legacy actions
    setWorkspaceRoot: (root: string) => void;
    initWorkspace: () => Promise<void>;
    loadFileTree: () => Promise<void>;
    loadDeepTree: () => Promise<void>;
    getFullUri: (relativePath: string) => string;
    loadFolderChildren: (folderPath: string) => Promise<void>;
    toggleFolder: (path: string) => void;
    openFile: (path: string) => Promise<void>;
    setDirty: (path: string, dirty: boolean) => void;
    onDiskChange: (path: string) => void;
    refreshFile: (path: string) => Promise<string | null>;
    setShowHidden: (show: boolean) => void;
    overwriteLocal: (path: string) => Promise<void>;
    setDiskChanged: (path: string, changed: boolean) => void;

    // New tab actions
    openTab: (path: string) => Promise<void>;
    activateTab: (path: string) => void;
    closeTab: (path: string) => void;
    renameTab: (oldPath: string, newPath: string) => void;
    markDirty: (path: string, isDirty: boolean) => void;
    refreshTabContent: (path: string, newContent: string) => void;

    // Save actions
    saveFile: (path: string) => Promise<void>;
    saveAllDirtyFiles: () => Promise<void>;

    // Diff actions
    diffPath: string | null;
    openDiff: (path: string) => void;
    closeDiff: () => void;

    // Conflict actions
    conflictPath: string | null;
    openConflict: (path: string) => void;
    closeConflict: () => void;

    // Search navigation
    targetLine: number | null;
    openTabAtLine: (path: string, line: number) => Promise<void>;
    clearTargetLine: () => void;

    // File tree updates from SignalR
    onFileDeleted: (path: string) => void;
    onFileRenamed: (oldPath: string, newPath: string) => void;
}

const apiBase = import.meta.env.VITE_API_BASE_URL || '/api';

function detectLanguage(path: string): string {
    const ext = path.split('.').pop()?.toLowerCase() || '';
    const langMap: Record<string, string> = {
        cs: 'csharp',
        ts: 'typescript',
        tsx: 'typescriptreact',
        js: 'javascript',
        jsx: 'javascriptreact',
        json: 'json',
        css: 'css',
        scss: 'scss',
        less: 'less',
        html: 'html',
        xml: 'xml',
        csproj: 'xml',
        sln: 'ini',
        props: 'xml',
        targets: 'xml',
        md: 'markdown',
        yaml: 'yaml',
        yml: 'yaml',
        sh: 'shell',
        ps1: 'powershell',
        bat: 'bat',
        cmd: 'bat',
        py: 'python',
        rb: 'ruby',
        go: 'go',
        rs: 'rust',
        java: 'java',
        kt: 'kotlin',
        swift: 'swift',
        sql: 'sql',
        graphql: 'graphql',
        gql: 'graphql',
        proto: 'protobuf',
        toml: 'toml',
        ini: 'ini',
        cfg: 'ini',
        env: 'ini',
        vue: 'vue',
        svelte: 'html',
        txt: 'plaintext',
        log: 'plaintext',
    };
    return langMap[ext] || 'plaintext';
}

function deriveActiveFile(openTabs: Record<string, TabEntry>, activeTabPath: string | null): OpenFile | null {
    if (!activeTabPath || !openTabs[activeTabPath]) return null;
    const tab = openTabs[activeTabPath];
    return {
        path: tab.path,
        content: tab.content,
        language: tab.language,
        lastModified: tab.lastModified,
        diskVersion: tab.diskVersion,
    };
}

export const useEditorStore = create<EditorState>()(
    subscribeWithSelector((set, get) => ({
        workspaceRoot: '',
        fileTree: [],
        expandedFolders: new Set<string>(),
        openTabs: {},
        activeTabPath: null,
        activeFile: null,
        dirtyFiles: new Map<string, boolean>(),
        diskChangedFiles: new Set<string>(),
        showHidden: false,
        loading: false,
        treeLoaded: false,
        diffPath: null,
        conflictPath: null,
        targetLine: null,

        setWorkspaceRoot: (root: string) => set({ workspaceRoot: root }),

        initWorkspace: async () => {
            try {
                const res = await fetch(`${apiBase}/v1/files/workspace`);
                if (!res.ok) return;
                const data = await res.json();
                set({ workspaceRoot: data.workspaceRoot });
            } catch (err) {
                console.error('[EditorStore] Failed to load workspace root:', err);
            }
        },

        getFullUri: (relativePath: string) => {
            const { workspaceRoot } = get();
            const fullPath = workspaceRoot
                ? `${workspaceRoot}/${relativePath}`.replace(/\/+/g, '/')
                : relativePath;
            return `file://${fullPath}`;
        },

        loadFileTree: async () => {
            set({ loading: true });
            try {
                const { expandedFolders, showHidden, treeLoaded } = get();
                const savedExpanded = new Set(expandedFolders);
                const deepParam = treeLoaded ? '&deep=true' : '';
                const res = await fetch(`${apiBase}/v1/files/tree?excludeHidden=${!showHidden}${deepParam}`);
                if (!res.ok) throw new Error('Failed to load file tree');
                const nodes: FileNode[] = await res.json();
                set({ fileTree: nodes, expandedFolders: savedExpanded });
            } catch (err) {
                console.error('[EditorStore] Failed to load file tree:', err);
            } finally {
                set({ loading: false });
            }
        },

        loadDeepTree: async () => {
            set({ loading: true });
            try {
                const { expandedFolders, showHidden } = get();
                const savedExpanded = new Set(expandedFolders);
                const res = await fetch(`${apiBase}/v1/files/tree?excludeHidden=${!showHidden}&deep=true`);
                if (!res.ok) throw new Error('Failed to load deep file tree');
                const nodes: FileNode[] = await res.json();
                set({ fileTree: nodes, expandedFolders: savedExpanded, treeLoaded: true });
            } catch (err) {
                console.error('[EditorStore] Failed to load deep file tree:', err);
            } finally {
                set({ loading: false });
            }
        },

        loadFolderChildren: async (folderPath: string) => {
            try {
                const showHidden = get().showHidden;
                const res = await fetch(`${apiBase}/v1/files/tree?path=${encodeURIComponent(folderPath)}&excludeHidden=${!showHidden}`);
                if (!res.ok) throw new Error('Failed to load folder children');
                const children: FileNode[] = await res.json();

                const updateTreeNodes = (nodes: FileNode[]): FileNode[] =>
                    nodes.map(node => {
                        if (node.path === folderPath && node.kind === 'folder') {
                            return { ...node, children, isLoaded: true };
                        }
                        if (node.kind === 'folder' && node.children) {
                            return { ...node, children: updateTreeNodes(node.children) };
                        }
                        return node;
                    });

                set(state => ({
                    fileTree: updateTreeNodes(state.fileTree),
                }));
            } catch (err) {
                console.error('[EditorStore] Failed to load folder children:', err);
            }
        },

        toggleFolder: (path: string) => {
            const { expandedFolders } = get();
            const next = new Set(expandedFolders);
            if (next.has(path)) {
                next.delete(path);
            } else {
                next.add(path);
                const { fileTree } = get();
                const folderNode = findFolderNode(fileTree, path);
                if (folderNode && !folderNode.isLoaded) {
                    get().loadFolderChildren(path);
                }
            }
            set({ expandedFolders: next });
        },

        // Legacy: delegates to openTab
        openFile: async (path: string) => {
            await get().openTab(path);
        },

        // New: open a tab (fetch if not cached)
        openTab: async (path: string) => {
            const { openTabs } = get();
            if (openTabs[path]) {
                set({ activeTabPath: path, activeFile: deriveActiveFile(openTabs, path) });
                return;
            }

            set({ loading: true });
            try {
                const res = await fetch(`${apiBase}/v1/files/content?path=${encodeURIComponent(path)}`);
                if (!res.ok) throw new Error('Failed to read file');
                const data = await res.json();
                const language = detectLanguage(path);
                const tab: TabEntry = {
                    path,
                    content: data.content,
                    language,
                    lastModified: data.lastModified || new Date().toISOString(),
                    diskVersion: 0,
                    isDirty: false,
                };
                set(state => {
                    const nextTabs = { ...state.openTabs, [path]: tab };
                    return {
                        openTabs: nextTabs,
                        activeTabPath: path,
                        activeFile: deriveActiveFile(nextTabs, path),
                        dirtyFiles: new Map<string, boolean>(),
                        diskChangedFiles: new Set<string>(),
                    };
                });
            } catch (err) {
                console.error('[EditorStore] Failed to open file:', err);
            } finally {
                set({ loading: false });
            }
        },

        // Activate an already-open tab
        activateTab: (path: string) => {
            const { openTabs } = get();
            if (!openTabs[path]) return;
            set({ activeTabPath: path, activeFile: deriveActiveFile(openTabs, path) });
        },

        // Close a tab
        closeTab: (path: string) => {
            set(state => {
                const tabs = { ...state.openTabs };
                delete tabs[path];

                let nextActive = state.activeTabPath;
                if (state.activeTabPath === path) {
                    const paths = Object.keys(tabs);
                    nextActive = paths.length > 0 ? paths[paths.length - 1] : null;
                }

                return {
                    openTabs: tabs,
                    activeTabPath: nextActive,
                    activeFile: nextActive ? deriveActiveFile(tabs, nextActive) : null,
                };
            });
        },

        // Rename a tab (file renamed on disk)
        renameTab: (oldPath: string, newPath: string) => {
            set(state => {
                const tab = state.openTabs[oldPath];
                if (!tab) return {};

                const nextTabs = { ...state.openTabs };
                delete nextTabs[oldPath];
                nextTabs[newPath] = { ...tab, path: newPath };

                return {
                    openTabs: nextTabs,
                    activeTabPath: state.activeTabPath === oldPath ? newPath : state.activeTabPath,
                    activeFile: deriveActiveFile(nextTabs, state.activeTabPath === oldPath ? newPath : state.activeTabPath),
                };
            });
        },

        // Mark a tab as dirty/clean
        markDirty: (path: string, isDirty: boolean) => {
            set(state => {
                const tab = state.openTabs[path];
                if (!tab) return {};
                return {
                    openTabs: {
                        ...state.openTabs,
                        [path]: { ...tab, isDirty },
                    },
                };
            });
        },

        // Refresh tab content from disk (used by overwriteLocal)
        refreshTabContent: (path: string, newContent: string) => {
            set(state => {
                const tab = state.openTabs[path];
                if (!tab) return {};
                const updated = {
                    ...tab,
                    content: newContent,
                    isDirty: false,
                };
                const nextTabs = { ...state.openTabs, [path]: updated };
                return {
                    openTabs: nextTabs,
                    activeFile: state.activeTabPath === path ? deriveActiveFile(nextTabs, path) : state.activeFile,
                };
            });
        },

        // Legacy: kept for backward compat
        setDirty: (path: string, dirty: boolean) => {
            get().markDirty(path, dirty);
            set(state => {
                const next = new Map(state.dirtyFiles);
                next.set(path, dirty);
                return { dirtyFiles: next };
            });
        },

        onDiskChange: (path: string) => {
            const { openTabs, activeTabPath, dirtyFiles } = get();
            const tab = openTabs[path];
            if (!tab) return;

            // If active tab and not dirty: auto-refresh from disk
            if (activeTabPath === path && !tab.isDirty && !dirtyFiles.get(path)) {
                get().refreshFile(path);
            } else {
                // Otherwise mark as disk-changed (works for dirty tabs too)
                set(state => {
                    const next = new Set(state.diskChangedFiles);
                    next.add(path);
                    return { diskChangedFiles: next };
                });
            }
        },

        refreshFile: async (path: string): Promise<string | null> => {
            try {
                const res = await fetch(`${apiBase}/v1/files/content?path=${encodeURIComponent(path)}`);
                if (!res.ok) throw new Error('Failed to refresh file');
                const data = await res.json();
                const newContent = data.content;

                set(state => {
                    const tab = state.openTabs[path];
                    if (tab) {
                        const updated = {
                            ...tab,
                            content: newContent,
                            lastModified: data.lastModified || tab.lastModified,
                            diskVersion: tab.diskVersion + 1,
                        };
                        const nextTabs = { ...state.openTabs, [path]: updated };
                        return {
                            openTabs: nextTabs,
                            activeFile: state.activeTabPath === path ? deriveActiveFile(nextTabs, path) : state.activeFile,
                        };
                    }
                    return {};
                });
                return newContent;
            } catch (err) {
                console.error('[EditorStore] Failed to refresh file:', err);
                return null;
            }
        },

        setShowHidden: (show: boolean) => {
            const { treeLoaded } = get();
            set({ showHidden: show });
            if (treeLoaded) {
                get().loadDeepTree();
            } else {
                get().loadFileTree();
            }
        },

        overwriteLocal: async (path: string) => {
            const newContent = await get().refreshFile(path);
            if (newContent) {
                get().refreshTabContent(path, newContent);
            }
            set(state => {
                const dirty = new Map(state.dirtyFiles);
                dirty.delete(path);
                const diskChanged = new Set(state.diskChangedFiles);
                diskChanged.delete(path);
                return { dirtyFiles: dirty, diskChangedFiles: diskChanged };
            });
        },

        setDiskChanged: (path: string, changed: boolean) => {
            set(state => {
                const next = new Set(state.diskChangedFiles);
                if (changed) {
                    next.add(path);
                } else {
                    next.delete(path);
                }
                return { diskChangedFiles: next };
            });
        },

        saveFile: async (path: string) => {
            const { openTabs, getFullUri } = get();
            const tab = openTabs[path];
            if (!tab) return;

            // Read current content from the Monaco model (has live edits), not the stale store snapshot
            const uri = getFullUri(path);
            const model = modelCache.getByUri(uri);
            const content = model ? model.getValue() : tab.content;

            try {
                const res = await fetch(`${apiBase}/v1/files/content`, {
                    method: 'PUT',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ path, content }),
                });
                if (!res.ok) throw new Error(`Save failed: ${res.status}`);
                const data = await res.json();

                set(state => {
                    const updated = {
                        ...tab,
                        content,
                        isDirty: false,
                        lastModified: data.lastModified || tab.lastModified,
                        diskVersion: tab.diskVersion + 1,
                    };
                    const nextTabs = { ...state.openTabs, [path]: updated };
                    const diskChanged = new Set(state.diskChangedFiles);
                    diskChanged.delete(path);
                    return {
                        openTabs: nextTabs,
                        activeFile: state.activeTabPath === path ? deriveActiveFile(nextTabs, path) : state.activeFile,
                        diskChangedFiles: diskChanged,
                    };
                });
            } catch (err) {
                console.error('[EditorStore] Failed to save file:', err);
            }
        },

        saveAllDirtyFiles: async () => {
            const { openTabs, saveFile } = get();
            const dirtyPaths = Object.values(openTabs)
                .filter(tab => tab.isDirty)
                .map(tab => tab.path);

            for (const path of dirtyPaths) {
                await saveFile(path);
            }
        },
        openDiff: (path: string) => set({ diffPath: path }),

        closeDiff: () => set({ diffPath: null }),

        openConflict: (path: string) => set({ conflictPath: path }),

        closeConflict: () => set({ conflictPath: null }),

        openTabAtLine: async (path: string, line: number) => {
            await get().openTab(path);
            set({ targetLine: line });
        },

        clearTargetLine: () => set({ targetLine: null }),

        onFileDeleted: (path: string) => {
            set(state => {
                const updated = removeNodeFromTree(state.fileTree, path);
                return { fileTree: updated };
            });
        },

        onFileRenamed: (oldPath: string, newPath: string) => {
            set(state => {
                const updated = renameNodeInTree(state.fileTree, oldPath, newPath);
                return { fileTree: updated };
            });
        },
    }))
);

function findFolderNode(nodes: FileNode[], path: string): FileNode | null {
    for (const node of nodes) {
        if (node.path === path && node.kind === 'folder') return node;
        if (node.children) {
            const found = findFolderNode(node.children, path);
            if (found) return found;
        }
    }
    return null;
}

function removeNodeFromTree(nodes: FileNode[], path: string): FileNode[] {
    return nodes.reduce<FileNode[]>((acc, node) => {
        if (node.path === path) return acc;
        if (node.kind === 'folder' && node.children) {
            node.children = removeNodeFromTree(node.children, path);
        }
        acc.push(node);
        return acc;
    }, []);
}

function renameNodeInTree(nodes: FileNode[], oldPath: string, newPath: string): FileNode[] {
    return nodes.map(node => {
        if (node.path === oldPath) {
            return { ...node, path: newPath, name: newPath.split('/').pop() || newPath };
        }
        if (node.kind === 'folder' && node.children) {
            node.children = renameNodeInTree(node.children, oldPath, newPath);
        }
        return node;
    });
}
