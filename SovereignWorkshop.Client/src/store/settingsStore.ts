import { create } from 'zustand'
import { persist } from 'zustand/middleware'

export interface AgentConfig {
    key: string
    label: string
    role: string
    tools: string[]
}

export const AGENT_CONFIGS: AgentConfig[] = [
    { key: 'base-model-chat', label: 'Base Model - Chat', role: 'Assistant', tools: [] },
    { key: 'strategist-chat', label: 'Strategist - Chat', role: 'Strategist', tools: [] },
    { key: 'strategist-research', label: 'Strategist - Research', role: 'Strategist', tools: ['web', 'task'] },
    { key: 'observer-plan', label: 'Observer - Plan', role: 'Observer', tools: ['search', 'inspect', 'builtin_chat', 'task'] },
    { key: 'artificer-build', label: 'Artificer - Build', role: 'Artificer', tools: ['search', 'inspect', 'edit', 'build'] },
    { key: 'code-reviewer', label: 'Code Reviewer', role: 'CodeReviewer', tools: ['search', 'inspect', 'git'] },
    { key: 'security-auditor', label: 'Security Auditor', role: 'SecurityAuditor', tools: ['search', 'inspect'] },
]

export function getAgentConfigByKey(key: string): AgentConfig | undefined {
    return AGENT_CONFIGS.find(a => a.key === key)
}

export function getAgentConfigByRole(role: string): AgentConfig | undefined {
    return AGENT_CONFIGS.find(a => a.role === role)
}

type SettingsState = {
    chatMaxTokens?: number
    temperature: number
    topP: number
    topK: number
    presencePenalty: number
    frequencyPenalty: number;
    selectedAgentRole: string
    systemInstructions: string
    customInstructions: string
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

    // Tool categories — empty array means "no tools"
    enabledCategories: string[]

    // Tool persistence — when true, tool results are excluded from LLM context
    disableToolPersistence: boolean

    // Auto compact — when true, LLM summarizes conversation at 85k token threshold
    autoCompact: boolean

    // Local Actions
    set: <K extends keyof SettingsState>(key: K, value: SettingsState[K]) => void
    toggleDeveloperMode: () => void
}

export const useSettingsStore = create<SettingsState>()(
    persist(
        (set, get) => ({
            temperature: 0.7,
            topP: 0.9,
            topK: 20,
            presencePenalty: 0.0,
            frequencyPenalty: 0.0,
            minRelevanceScore: 0.70,
            selectedAgentRole: 'base-model-chat',
            systemInstructions: '',
            customInstructions: '',
            developerMode: false,
            settingsLoaded: false,
            streamingMode: true,
            ttsEnabled: false,

            // defaults for thinking settings
            enableThinking: false,
            reasoningBudgetTokens: 4096,

            // defaults for synthesis settings
            contextSynthesisTemperature: 0.5,
            contextSynthesisMaxOutputTokens: 2048,
            contextSynthesisInjectedBudget: undefined,
            contextSynthesisStyle: 'concise',

            // default for final output max tokens (optional)
            chatMaxTokens: 2048,

            // Tool categories — empty = no tools (opt-in)
            enabledCategories: [],

            // Tool persistence — false means tool results ARE included in context (default)
            disableToolPersistence: false,

            // Auto compact — false means no compaction (default)
            autoCompact: false,

            set: (key, value) => set({ [key as string]: value } as any),

            toggleDeveloperMode: () => set((state) => ({ developerMode: !state.developerMode })),
        }),
        {
            name: 'settings-storage',
        }
    )
)