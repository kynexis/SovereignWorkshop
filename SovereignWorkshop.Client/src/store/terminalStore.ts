import { create } from 'zustand'

export type TerminalState = {
    isOpen: boolean
    isConnecting: boolean
    notification: string | null
    hasUnreadNotification: boolean
    height: number
    width: number // added width
}

export type TerminalActions = {
    toggle: () => void
    setOpen: (open: boolean) => void
    setConnecting: (connecting: boolean) => void
    setNotification: (msg: string | null) => void
    setHasUnreadNotification: (hasUnread: boolean) => void
    clearUnreadNotification: () => void
    setHeight: (height: number) => void
    setWidth: (width: number) => void // added setWidth
}

export type TerminalStore = TerminalState & TerminalActions

// Helper to safely load initial width from localStorage (supports SSR)
const getInitialWidth = () => {
    if (typeof window !== 'undefined') {
        try {
            const saved = localStorage.getItem('terminal-panel-width')
            const parsed = saved ? parseInt(saved, 10) : 500
            return isNaN(parsed) ? 500 : parsed
        } catch {
            return 500
        }
    }
    return 500
}

export const useTerminalStore = create<TerminalStore>((set, get) => ({
    isOpen: false,
    isConnecting: false,
    notification: null,
    hasUnreadNotification: false,
    height: 320,
    width: getInitialWidth(),

    toggle: () => set((state) => ({ isOpen: !state.isOpen, hasUnreadNotification: false })),
    setOpen: (open) => set({ isOpen: open, hasUnreadNotification: false }),
    setConnecting: (connecting) => set({ isConnecting: connecting }),
    setNotification: (msg) => {
        if (msg && !get().isOpen) {
            set({ notification: msg, hasUnreadNotification: true })
        } else {
            set({ notification: msg })
        }
    },
    setHasUnreadNotification: (hasUnread) => set({ hasUnreadNotification: hasUnread }),
    clearUnreadNotification: () => set({ hasUnreadNotification: false }),
    setHeight: (height) => set({ height }),
    setWidth: (width) => {
        set({ width })
        if (typeof window !== 'undefined') {
            try {
                localStorage.setItem('terminal-panel-width', String(width))
            } catch (err) {
                console.warn('Failed to save terminal width to localStorage:', err)
            }
        }
    }
}))