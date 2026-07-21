export interface CommandDef {
    name: string
    description: string
}

export const COMMANDS: CommandDef[] = [
    { name: '/archive-execution', description: 'Archive execution results into the Librarian knowledge base.' },
    { name: '/cache', description: 'Display llama-server token usage and KV cache diagnostics.' },
    { name: '/clear', description: 'Clear the terminal screen.' },
    { name: '/compact', description: 'Manually compact the entire session conversation into a summary.' },
    { name: '/commit-plan', description: 'Ground the draft plan with the Observer and produce an executable blueprint.' },
    { name: '/draft-plan', description: 'Generate a draft architectural plan from recent conversation history.' },
    { name: '/execute-plan', description: 'Execute the active grounded blueprint via the Artificer.' },
    { name: '/help', description: 'Show available terminal commands.' },
    { name: '/redo', description: 'Re-apply the last rolled-back milestone\'s changes.' },
    { name: '/restore-strategist', description: 'Restore Strategist KV cache state from blueprint snapshot.' },
    { name: '/resume-execution', description: 'Clear human intervention flags and safety counters to resume execution.' },
    { name: '/skip', description: 'Skip the current active milestone or blocked step to allow execution to proceed.' },
    { name: '/status', description: 'Show active blueprint milestone progress.' },
    { name: '/undo', description: 'Roll back the current milestone\'s file changes.' },
]

export function matchCommands(prefix: string): CommandDef[] {
    const normalized = prefix.toLowerCase().trim()
    if (!normalized.startsWith('/')) return []
    return COMMANDS.filter(c => c.name.toLowerCase().startsWith(normalized))
}
