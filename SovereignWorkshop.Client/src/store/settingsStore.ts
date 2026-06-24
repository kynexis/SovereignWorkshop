import { create } from 'zustand'
import { persist } from 'zustand/middleware'

type SettingsState = {
    chatMaxTokens?: number
    temperature: number
    topP: number
    topK: number
    presencePenalty: number
    frequencyPenalty: number;
    currentGhostIdentity: string;
    activeModelName: string;
    availableGhostIdentities: string[]
    systemInstructions: string
    developerMode: boolean
    settingsLoaded: boolean;
    streamingMode: boolean
    ttsEnabled: boolean

    // Qwen Thinking Settings
    enableThinking: boolean
    reasoningBudgetTokens?: number

    // typed fields for context synthesis settings (client -> server)
    minRelevanceScore: number;
    contextSynthesisTemperature: number
    contextSynthesisMaxOutputTokens: number
    contextSynthesisInjectedBudget?: number
    contextSynthesisStyle: string

    // Tool categories — null means "use server default"
    enabledCategories: string[] | null

    // Local Actions
    set: <K extends keyof SettingsState>(key: K, value: SettingsState[K]) => void
    toggleDeveloperMode: () => void
    isGeminiEnabled: boolean // legacy flag; remove in future
    isVertexAiEnabled: boolean // legacy flag; remove in future
}

const defaultGhosts = [
    // ================ GhostOS =====================

    // ======== Gemini Ghosts (Original) ============
    'The Ghost', // A generic fallback
    'The Council', // Council identity
    'The Strategist', // Architect identity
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
            topK: 25,
            presencePenalty: 0.0,
            frequencyPenalty: 0.0,
            minRelevanceScore: 0.25,
            currentGhostIdentity: defaultGhosts[0],
            activeModelName: '',
            availableGhostIdentities: defaultGhosts,
            systemInstructions: '',
            developerMode: false,
            settingsLoaded: false,
            streamingMode: false,
            ttsEnabled: false,
            isGeminiEnabled: false,
            isVertexAiEnabled: false,

            // defaults for thinking settings
            enableThinking: false,
            reasoningBudgetTokens: 1024,

            // defaults for synthesis settings
            contextSynthesisTemperature: 0.45,
            contextSynthesisMaxOutputTokens: 1500,
            contextSynthesisInjectedBudget: undefined,
            contextSynthesisStyle: 'concise',

            // default for final output max tokens (optional)
            chatMaxTokens: 2480,

            // Tool categories — null = use server default (StrategistDefault: all workspace tools)
            enabledCategories: null,

            set: (key, value) => set({ [key as string]: value } as any),

            toggleDeveloperMode: () => set((state) => ({ developerMode: !state.developerMode })),
        }),
        {
            name: 'settings-storage',
        }
    )
)