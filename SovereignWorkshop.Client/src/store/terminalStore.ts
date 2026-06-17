import { create } from 'zustand'

export type TerminalState = {
    isOpen: boolean
    isConnecting: boolean
    notification: string | null
    height: number
    width: number // added width
}

export type TerminalActions = {
    toggle: () => void
    setOpen: (open: boolean) => void
    setConnecting: (connecting: boolean) => void
    setNotification: (msg: string | null) => void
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

export const useTerminalStore = create<TerminalStore>((set) => ({
    isOpen: false,
    isConnecting: false,
    notification: null,
    height: 320,
    width: getInitialWidth(),

    toggle: () => set((state) => ({ isOpen: !state.isOpen })),
    setOpen: (open) => set({ isOpen: open }),
    setConnecting: (connecting) => set({ isConnecting: connecting }),
    setNotification: (msg) => set({ notification: msg }),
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