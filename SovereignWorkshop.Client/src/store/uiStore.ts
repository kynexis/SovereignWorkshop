import { create } from 'zustand';

export type ViewName = 'chat' | 'dashboard' | 'tasks' | 'diagnostics' | 'editor';

interface UIState {
    activeView: ViewName;
    sidebarCollapsed: boolean;
    sidebarWidth: number;

    setActiveView: (view: ViewName) => void;
    toggleSidebar: () => void;
    setSidebarWidth: (width: number) => void;
}

const persisted = JSON.parse(localStorage.getItem('ui-shell') ?? '{}');

export const useUIStore = create<UIState>((set) => ({
    activeView: (persisted.activeView as ViewName) ?? 'chat',
    sidebarCollapsed: persisted.sidebarCollapsed ?? false,
    sidebarWidth: persisted.sidebarWidth ?? 400,

    setActiveView: (view) => {
        set({ activeView: view });
        localStorage.setItem('ui-shell', JSON.stringify({
            activeView: view,
            sidebarCollapsed: useUIStore.getState().sidebarCollapsed,
            sidebarWidth: useUIStore.getState().sidebarWidth,
        }));
    },

    toggleSidebar: () => {
        set((s) => {
            const next = !s.sidebarCollapsed;
            localStorage.setItem('ui-shell', JSON.stringify({
                activeView: s.activeView,
                sidebarCollapsed: next,
                sidebarWidth: s.sidebarWidth,
            }));
            return { sidebarCollapsed: next };
        });
    },

    setSidebarWidth: (width) => {
        set({ sidebarWidth: width });
        localStorage.setItem('ui-shell', JSON.stringify({
            activeView: useUIStore.getState().activeView,
            sidebarCollapsed: useUIStore.getState().sidebarCollapsed,
            sidebarWidth: width,
        }));
    },
}));
