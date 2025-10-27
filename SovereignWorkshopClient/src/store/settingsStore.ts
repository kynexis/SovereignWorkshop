import { create } from 'zustand'
import { persist } from 'zustand/middleware'

export type SafetySetting = { id: string; category: string; threshold: string }

type SettingsState = {
    temperature: number
    topP: number
    topK: number
    presencePenalty: number
    frequencyPenalty: number;
    minRelevanceScore: number;
    
    currentGhostIdentity: string;
    selectedModel: string
    availableModels: string[]
    availableGhostIdentities: string[]
    useGoogleSearch: boolean
    useCodeExecution: boolean
    useGrounding: boolean
    useRealtime: boolean
    useUrlContext: boolean
    useComputerUse: boolean
    useFileSearch: boolean
    safetySettings: SafetySetting[]
    lastSafetyAddError?: string | null
    developerMode: boolean

    // actions
    set: <K extends keyof SettingsState>(key: K, value: SettingsState[K]) => void
    updateAvailableModels: (models: string[]) => void
    addSafetySetting: () => void
    removeSafetySetting: (id: string) => void
    toggleDeveloperMode: () => void
}

const defaultModels = [
    // --- Gemini Models ---
    // All Gemini Models have a 1.05-Million-context window.
    // Models before 2.5 are non-reasoning/thinking models.
    'gemini-2.5-flash-latest',
    'gemini-2.5-flash', // (Input Price $0.30, Output Price $2.50)
    'gemini-2.0-flash', // (Input Price $0.15, Output Price $0.60)
    'gemini-2.0-flash-lite', // (Input Price: $0.08, Output Price: $0.30) No prompt caching. No tool calling.
    'gemini-2.5-pro-latest',
    'gemini-2.5-pro', // (Input Price $2.50, Output Price $15)
    
    // --- Open-Source Models ---
    'llama-4-scout-17b-16e-instruct-mass', // 10.5 Million context window. (Input Price $0.25, Output Price $0.70) - No prompt caching.
    'llama-4-maverick-17b-128-instruct-mass', // 10.5 Million context window. (Input Price $0.35, Output Price $1.15) - No prompt caching.
    'mistral-small-2503', // 128k context window. (Input Price $0.10, Output Price $0.30) - No prompt caching.
    'codestral-2501' // 256k context window. (Input Price $0.30, Output Price $0.90) - No prompt caching. No Image Support. No Browser Support.

    // Claude Models // Ultra Expensive. Useless
    //"claude-sonnet-4@20250514",
    //"claude-opus-4-1@20250805",
    //"claude-opus-4@20250514",
    //"claude-3-opus@20240229",
    //"claude-3-7-sonnet@20250219",
    //"claude-3-5-sonnet-v2@20241022",
    //"claude-3-5-sonnet@20240620",
    //"claude-3-5-haiku@20241022",
    //"claude-3-haiku@20240307",
]

const defaultGhosts = [
    // ================ GhostOS =====================

    // ======== Gemini Ghosts (Original) ============
    'The Ghost', // A generic fallback
    'The Council', // Council identity
    'The Wise King', // Architect identity
    'The Hand', // Technician identity
    'The Watchman', // Watchman identity
    'The Philosopher', // Philosopher identity
    'The Alchemist', // Alchemist identity

    // ======== Possibly Local? (Original) ==========
    'The Weaver', // Weaver identity

    // ======== Local Ghosts ========================
    'The Librarian', // Librarian identity? TBD
    'The Manager', // Manager identity? TBD

    // ======== Undiscovered Ghosts =================
    'The Doctor' // Doctor identity? TBD
]

export const useSettingsStore = create<SettingsState>()(
    persist(
        (set, get) => ({
            temperature: 0.7,
            topP: 0.9,
            topK: 0, // Conflicts with Top-P, so we disable it for now.
            presencePenalty: 0.0, // Not supported by Gemini 2.5 models
            frequencyPenalty: 0.0, // Not supported by Gemini 2.5 models
            minRelevanceScore: 0.25,
            currentGhostIdentity: defaultGhosts[0],
            selectedModel: defaultModels[0],
            availableModels: defaultModels,
            availableGhostIdentities: defaultGhosts,
            useGoogleSearch: false,
            useCodeExecution: false,
            useGrounding: false,
            useRealtime: false,
            useUrlContext: false,
            useComputerUse: false,
            useFileSearch: false,
            safetySettings: [],
            lastSafetyAddError: null,
            developerMode: false,

            set: (key, value) => set({ [key as string]: value } as any),

            updateAvailableModels: (models: string[]) => {
                const cleaned = (models || []).filter(Boolean)
                set((s) => {
                    const newModels = cleaned.length ? cleaned : s.availableModels
                    // If current selection not present, pick first
                    const selected = newModels.includes(s.selectedModel) ? s.selectedModel : newModels[0] ?? s.selectedModel
                    return { availableModels: newModels, selectedModel: selected }
                })
            },

            addSafetySetting: () => {
                const s = get()
                const defaultCategory = 'Hate' // example; client UI can expose real list
                if (s.safetySettings.some((x) => x.category === defaultCategory)) {
                    set({ lastSafetyAddError: `A safety setting for ${defaultCategory} already exists.` })
                    return
                }
                const id = Math.random().toString(36).slice(2, 9)
                set({ safetySettings: [...s.safetySettings, { id, category: defaultCategory, threshold: 'Block' }], lastSafetyAddError: null })
            },

            removeSafetySetting: (id) => {
                set((s) => ({ safetySettings: s.safetySettings.filter((x) => x.id !== id) }))
            },

            toggleDeveloperMode: () => set((state) => ({ developerMode: !state.developerMode })),
        }),
        {
            name: 'settings-storage', // unique name
        }
    )
)