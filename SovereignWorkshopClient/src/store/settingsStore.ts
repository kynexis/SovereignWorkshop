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
    activeModelName: string;
    availableGhostIdentities: string[]
    systemInstructions: string
    developerMode: boolean
    
    // Gemini API settings
    isGeminiEnabled: boolean
    useGoogleSearch: boolean
    useCodeExecution: boolean
    useGrounding: boolean
    useRealtime: boolean
    useUrlContext: boolean
    useComputerUse: boolean
    useFileSearch: boolean
    safetySettings: SafetySetting[]
    lastSafetyAddError?: string | null
    settingsLoaded: boolean;

    // Local Actions
    set: <K extends keyof SettingsState>(key: K, value: SettingsState[K]) => void
    toggleDeveloperMode: () => void
    
    // External API Actions
    addSafetySetting: () => void
    removeSafetySetting: (id: string) => void
    
}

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
            activeModelName: '',
            availableGhostIdentities: defaultGhosts,
            systemInstructions: '',
            developerMode: false,
            
            // Gemini API settings
            isGeminiEnabled: false,
            useGoogleSearch: false,
            useCodeExecution: false,
            useGrounding: false,
            useRealtime: false,
            useUrlContext: false,
            useComputerUse: false,
            useFileSearch: false,
            safetySettings: [],
            lastSafetyAddError: null,
            settingsLoaded: false,

            set: (key, value) => set({ [key as string]: value } as any),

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