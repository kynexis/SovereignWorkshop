import { create } from 'zustand';
import { subscribeWithSelector } from 'zustand/middleware';

export interface FileNode {
    name: string;
    path: string;
    kind: 'file' | 'folder';
    lastModified?: string;
    size?: number;
    children?: FileNode[];
    isLoaded?: boolean;
}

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
    activeFile: OpenFile | null;
    dirtyFiles: Map<string, boolean>;
    diskChangedFiles: Set<string>;
    showHidden: boolean;
    loading: boolean;

    // Actions
    setWorkspaceRoot: (root: string) => void;
    initWorkspace: () => Promise<void>;
    loadFileTree: () => Promise<void>;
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

export const useEditorStore = create<EditorState>()(
    subscribeWithSelector((set, get) => ({
        workspaceRoot: '',
        fileTree: [],
        expandedFolders: new Set<string>(),
        activeFile: null,
        dirtyFiles: new Map<string, boolean>(),
        diskChangedFiles: new Set<string>(),
        showHidden: false,
        loading: false,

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
                const showHidden = get().showHidden;
                const res = await fetch(`${apiBase}/v1/files/tree?excludeHidden=${!showHidden}`);
                if (!res.ok) throw new Error('Failed to load file tree');
                const nodes: FileNode[] = await res.json();
                set({ fileTree: nodes });
            } catch (err) {
                console.error('[EditorStore] Failed to load file tree:', err);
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

        openFile: async (path: string) => {
            set({ loading: true });
            try {
                const res = await fetch(`${apiBase}/v1/files/content?path=${encodeURIComponent(path)}`);
                if (!res.ok) throw new Error('Failed to read file');
                const data = await res.json();
                const language = detectLanguage(path);
                set({
                    activeFile: {
                        path,
                        content: data.content,
                        language,
                        lastModified: data.lastModified || new Date().toISOString(),
                        diskVersion: 0,
                    },
                    dirtyFiles: new Map<string, boolean>(),
                    diskChangedFiles: new Set<string>(),
                });
            } catch (err) {
                console.error('[EditorStore] Failed to open file:', err);
            } finally {
                set({ loading: false });
            }
        },

        setDirty: (path: string, dirty: boolean) => {
            set(state => {
                const next = new Map(state.dirtyFiles);
                next.set(path, dirty);
                return { dirtyFiles: next };
            });
        },

        onDiskChange: (path: string) => {
            const { activeFile, dirtyFiles } = get();
            console.log('[EditorStore] onDiskChange:', path, 'activeFile:', activeFile?.path, 'dirty:', !!dirtyFiles.get(path));
            if (!activeFile || activeFile.path !== path) {
                console.log('[EditorStore] Skipping: no active file or path mismatch');
                return;
            }

            if (!dirtyFiles.get(path)) {
                console.log('[EditorStore] Auto-reloading pristine file');
                get().refreshFile(path);
            } else {
                console.log('[EditorStore] File is dirty, showing banner');
                set(state => {
                    const next = new Set(state.diskChangedFiles);
                    next.add(path);
                    return { diskChangedFiles: next };
                });
            }
        },

        refreshFile: async (path: string): Promise<string | null> => {
            try {
                console.log('[EditorStore] refreshFile:', path);
                const res = await fetch(`${apiBase}/v1/files/content?path=${encodeURIComponent(path)}`);
                if (!res.ok) throw new Error('Failed to refresh file');
                const data = await res.json();
                console.log('[EditorStore] refreshFile response, lastModified:', data.lastModified);
                set(state => {
                    if (state.activeFile && state.activeFile.path === path) {
                        return {
                            activeFile: {
                                ...state.activeFile,
                                content: data.content,
                                lastModified: data.lastModified || state.activeFile.lastModified,
                                diskVersion: state.activeFile.diskVersion + 1,
                            },
                        };
                    }
                    return {};
                });
                return data.content;
            } catch (err) {
                console.error('[EditorStore] Failed to refresh file:', err);
                return null;
            }
        },

        setShowHidden: (show: boolean) => {
            set({ showHidden: show });
            get().loadFileTree();
        },

        overwriteLocal: async (path: string) => {
            await get().refreshFile(path);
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
