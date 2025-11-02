import { create } from 'zustand'
import { persist } from 'zustand/middleware'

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
    settingsLoaded: boolean;

    // Local Actions
    set: <K extends keyof SettingsState>(key: K, value: SettingsState[K]) => void
    toggleDeveloperMode: () => void
    isGeminiEnabled: boolean // legacy flag; remove in future
    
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
            topK: 100,
            presencePenalty: 0.0,
            frequencyPenalty: 0.0,
            minRelevanceScore: 0.25,
            currentGhostIdentity: defaultGhosts[0],
            activeModelName: '',
            availableGhostIdentities: defaultGhosts,
            systemInstructions: '',
            developerMode: false,
            settingsLoaded: false,
            isGeminiEnabled: false,

            set: (key, value) => set({ [key as string]: value } as any),

            toggleDeveloperMode: () => set((state) => ({ developerMode: !state.developerMode })),
        }),
        {
            name: 'settings-storage', // unique name
        }
    )
)