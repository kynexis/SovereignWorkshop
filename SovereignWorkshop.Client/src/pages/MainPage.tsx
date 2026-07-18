import React, { useEffect, useRef, useState } from 'react'
import { ControlPanel } from '../components/ControlPanel'
import { ActivityBar } from '../components/ActivityBar'
import { ThreeColumnLayout } from '../components/ThreeColumnLayout'
import { TerminalPanel } from '../components/terminal/TerminalPanel'
import Chat from '../components/chat/Chat'
import { useTerminalStore } from '../store/terminalStore'
import { useUIStore } from '../store/uiStore'
import { useTaskStore } from '../store/taskStore'
import { useEditorStore } from '../store/editorStore'
import { DashboardPage } from './DashboardPage'
import { TasksPage } from './TasksPage'
import { DiagnosticsPage } from './DiagnosticsPage'
import { EditorLayout } from '../components/editor/EditorLayout'
import { FileExplorer } from '../components/editor/FileExplorer'
import { QuickOpen } from '../components/editor/QuickOpen'
import { SearchInFiles } from '../components/editor/SearchInFiles'
import { startEditorHub } from '../services/editorHub'
import { startLspServices } from '../services/lspManager';

const KANBAN_STATUSES = ['backlog', 'todo', 'in_progress', 'review', 'done'];

const sidebarContent: Record<string, React.ReactNode> = {
    chat: <ControlPanel />,
    dashboard: <div className="control-panel p-3"><h4>Dashboard Settings</h4><p style={{ fontSize: 13, color: 'gray' }}>Coming soon.</p></div>,
    tasks: <TaskFilters />,
    diagnostics: <div className="control-panel p-3"><h4>Service Health</h4><p style={{ fontSize: 13, color: 'gray' }}>Coming soon.</p></div>,
    editor: <FileExplorer />,
};

const mainContent: Record<string, React.ReactNode> = {
    chat: <Chat />,
    dashboard: <DashboardPage />,
    tasks: <TasksPage />,
    diagnostics: <DiagnosticsPage />,
    editor: <EditorLayout />,
};

function TaskFilters() {
    const filters = useTaskStore(state => state.filters);
    const setFilters = useTaskStore(state => state.setFilters);
    const projects = useTaskStore(state => state.projects);

    return (
        <div className="control-panel p-3">
            <h4>Task Filters</h4>

            <div className="section">
                <div className="field">
                    <label>Project</label>
                    <select
                        value={filters.project ?? ''}
                        onChange={e => setFilters({ project: e.target.value || null })}
                    >
                        <option value="">All Projects</option>
                        {projects.map(p => (
                            <option key={p} value={p}>{p}</option>
                        ))}
                    </select>
                </div>
            </div>

            <div className="section">
                <div className="field">
                    <label>Visible Columns</label>
                    {KANBAN_STATUSES.map(status => (
                        <label key={status} className="task-filter-checkbox">
                            <input
                                type="checkbox"
                                checked={filters.status.includes(status)}
                                onChange={e => {
                                    const next = e.target.checked
                                        ? [...filters.status, status]
                                        : filters.status.filter(s => s !== status);
                                    setFilters({ status: next });
                                }}
                            />
                            {status.replace('_', ' ').replace(/\b\w/g, c => c.toUpperCase())}
                        </label>
                    ))}
                </div>
            </div>

            <div className="section">
                <div className="field">
                    <label className="task-filter-checkbox">
                        <input
                            type="checkbox"
                            checked={filters.showAbandoned}
                            onChange={e => setFilters({ showAbandoned: e.target.checked })}
                        />
                        Show Abandoned
                    </label>
                </div>
            </div>
        </div>
    );
}

export default function MainPage() {
    const toggle = useTerminalStore(state => state.toggle)
    const activeView = useUIStore(state => state.activeView)
    const loadDeepTree = useEditorStore(state => state.loadDeepTree)
    const treeLoaded = useEditorStore(state => state.treeLoaded)
    const initWorkspace = useEditorStore(state => state.initWorkspace)
    const workspaceRoot = useEditorStore(state => state.workspaceRoot)
    const activeTabPath = useEditorStore(state => state.activeTabPath)
    const openTabs = useEditorStore(state => state.openTabs)
    const saveFile = useEditorStore(state => state.saveFile)
    const saveAllDirtyFiles = useEditorStore(state => state.saveAllDirtyFiles)
    const openTab = useEditorStore(state => state.openTab)
    const openTabAtLine = useEditorStore(state => state.openTabAtLine)
    const saveTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null)
    const [quickOpenVisible, setQuickOpenVisible] = useState(false)
    const [searchInFilesVisible, setSearchInFilesVisible] = useState(false)

    useEffect(() => {
        initWorkspace();
    }, [])

    useEffect(() => {
        if (activeView === 'editor' && !treeLoaded) {
            loadDeepTree();
        }
    }, [activeView, treeLoaded])

    useEffect(() => {
        const handleKeyDown = (e: KeyboardEvent) => {
            if (e.ctrlKey && e.key === '~') {
                e.preventDefault()
                toggle()
            }

            if (e.ctrlKey && e.key === 's' && !e.shiftKey) {
                e.preventDefault()
                e.stopPropagation()
                if (activeTabPath) {
                    saveFile(activeTabPath)
                }
            }

            if (e.ctrlKey && e.shiftKey && (e.key === 'S' || e.key === 's')) {
                e.preventDefault()
                e.stopPropagation()
                saveAllDirtyFiles()
            }

            if ((e.ctrlKey || e.metaKey) && e.key === 'p') {
                e.preventDefault()
                e.stopPropagation()
                setQuickOpenVisible(v => !v)
            }

            if ((e.ctrlKey || e.metaKey) && e.shiftKey && (e.key === 'F' || e.key === 'f')) {
                e.preventDefault()
                e.stopPropagation()
                setSearchInFilesVisible(v => !v)
            }
        }
        window.addEventListener('keydown', handleKeyDown)
        return () => window.removeEventListener('keydown', handleKeyDown)
    }, [toggle, activeTabPath, saveFile, saveAllDirtyFiles])

    useEffect(() => {
        const handleVisibilityChange = () => {
            if (document.visibilityState === 'hidden') {
                saveAllDirtyFiles()
            }
        }

        const handleBlur = () => {
            if (saveTimerRef.current) clearTimeout(saveTimerRef.current)
            saveTimerRef.current = setTimeout(() => {
                saveAllDirtyFiles()
            }, 300)
        }

        document.addEventListener('visibilitychange', handleVisibilityChange)
        window.addEventListener('blur', handleBlur)
        return () => {
            document.removeEventListener('visibilitychange', handleVisibilityChange)
            window.removeEventListener('blur', handleBlur)
            if (saveTimerRef.current) clearTimeout(saveTimerRef.current)
        }
    }, [saveAllDirtyFiles])

    useEffect(() => {
        const handleBeforeUnload = (e: BeforeUnloadEvent) => {
            const hasDirty = Object.values(openTabs).some(tab => tab.isDirty);
            if (hasDirty) {
                e.preventDefault();
                e.returnValue = '';
            }
        };

        window.addEventListener('beforeunload', handleBeforeUnload);
        return () => window.removeEventListener('beforeunload', handleBeforeUnload);
    }, [openTabs])

    useEffect(() => {
        startEditorHub();
    }, [])

    useEffect(() => {
        if (workspaceRoot) {
            startLspServices(workspaceRoot);
        }
    }, [workspaceRoot])

    return (
        <div style={{ display: 'flex', height: '100vh', width: '100vw' }}>
            <ActivityBar />
            <ThreeColumnLayout
                sidebar={sidebarContent[activeView] ?? sidebarContent.chat}
                main={mainContent[activeView] ?? mainContent.chat}
                overlay={<TerminalPanel />}
            />
            <QuickOpen
                show={quickOpenVisible}
                onClose={() => setQuickOpenVisible(false)}
                onSelect={openTab}
            />
            <SearchInFiles
                show={searchInFilesVisible}
                onClose={() => setSearchInFilesVisible(false)}
                onSelect={openTabAtLine}
            />
        </div>
    )
}
