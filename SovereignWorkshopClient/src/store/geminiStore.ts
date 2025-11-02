import { create } from 'zustand'
import { persist } from 'zustand/middleware'

type GeminiState = {
    isVertexAiEnabled: boolean
    isGeminiEnabled: boolean
    useGoogleSearch: boolean
    useCodeExecution: boolean
    useGrounding: boolean
    useRealtime: boolean
    useUrlContext: boolean
    useComputerUse: boolean
    useFileSearch: boolean

    // Actions
    set: <K extends keyof GeminiState>(key: K, value: GeminiState[K]) => void
}

export const useGeminiStore = create<GeminiState>()(
    persist(
        (set, get) => ({
            isVertexAiEnabled: false,
            isGeminiEnabled: false,
            useGoogleSearch: false,
            useCodeExecution: false,
            useGrounding: false,
            useRealtime: false,
            useUrlContext: false,
            useComputerUse: false,
            useFileSearch: false,

            set: (key, value) => set({ [key as string]: value } as any),
            
        }),
        { name: 'gemini-settings' }
    )
)