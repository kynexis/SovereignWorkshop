import React, { useEffect, useState, useRef } from 'react'
import { useChatStore } from '../store/chatStore'
import { useSettingsStore, AGENT_CONFIGS, getAgentConfigByKey } from '../store/settingsStore'
import * as api from '../services/api'
import { SessionList } from './chat/SessionList'
import { SessionSummary } from '../types/chat'
import { CollectionManagerModal } from './chat/CollectionManagerModal';
import { SystemInstructionsModal } from './chat/SystemInstructionsModal';
import type { ToolCategoryDto } from '../services/api';

export const ControlPanel: React.FC = () => {
    // Hooks for chat and session state
    const { messages, lastSavedMessageCount, isSessionSaved, currentSessionId, collectionContent, setCollectionContent } = useChatStore()
    const [showSessionList, setShowSessionList] = useState(false)
    const [showCollectionManager, setShowCollectionManager] = useState(false);
    const [showSystemInstructions, setShowSystemInstructions] = useState(false);
    const [sessions, setSessions] = useState<SessionSummary[]>([]);
    const [agentChanging, setAgentChanging] = useState(false);

    // 1. Destructure the properties from useSettingsStore:
    const {
        temperature,
        topP,
        presencePenalty,
        frequencyPenalty,
        minRelevanceScore,
        selectedAgentRole,
        developerMode,
        toggleDeveloperMode,
        set,
        enableThinking,
        reasoningBudgetTokens,
    } = useSettingsStore()

    // Tool categories — fetched from server on mount
    const [toolCategories, setToolCategories] = useState<ToolCategoryDto[]>([]);
    const { enabledCategories, set: setSettings } = useSettingsStore();

    const toggleCategory = (cat: string) => {
        const current = enabledCategories;
        const next = current.includes(cat)
            ? current.filter(c => c !== cat)
            : [...current, cat];
        setSettings('enabledCategories', next);
    };

    // Collapsible section state — persisted to localStorage
    const lsGet = (key: string, fallback: boolean) => {
        try {
            const v = localStorage.getItem(key);
            return v !== null ? JSON.parse(v) : fallback;
        } catch { return fallback; }
    };
    const [modelSettingsOpen, setModelSettingsOpen] = useState(() => lsGet('cp_modelSettingsOpen', true));
    const [advancedSettingsOpen, setAdvancedSettingsOpen] = useState(() => lsGet('cp_advancedSettingsOpen', false));
    const [toolCategoriesOpen, setToolCategoriesOpen] = useState(() => lsGet('cp_toolCategoriesOpen', false));
    const [contextSynthesisOpen, setContextSynthesisOpen] = useState(() => lsGet('cp_contextSynthesisOpen', false));

    useEffect(() => { localStorage.setItem('cp_modelSettingsOpen', JSON.stringify(modelSettingsOpen)); }, [modelSettingsOpen]);
    useEffect(() => { localStorage.setItem('cp_advancedSettingsOpen', JSON.stringify(advancedSettingsOpen)); }, [advancedSettingsOpen]);
    useEffect(() => { localStorage.setItem('cp_toolCategoriesOpen', JSON.stringify(toolCategoriesOpen)); }, [toolCategoriesOpen]);
    useEffect(() => { localStorage.setItem('cp_contextSynthesisOpen', JSON.stringify(contextSynthesisOpen)); }, [contextSynthesisOpen]);

    // Local state for context synthesis UI (persist briefly into settings store)
    const [synthTemp, setSynthTemp] = useState<number>((useSettingsStore.getState() as any).contextSynthesisTemperature ?? 0.15);
    const [synthMaxTokens, setSynthMaxTokens] = useState<number>((useSettingsStore.getState() as any).contextSynthesisMaxOutputTokens ?? 1500);
    const [synthInjectedBudget, setSynthInjectedBudget] = useState<number | undefined>((useSettingsStore.getState() as any).contextSynthesisInjectedBudget ?? undefined);
    const [synthStyle, setSynthStyle] = useState<string>((useSettingsStore.getState() as any).contextSynthesisStyle ?? 'concise');

    // Persist synthesis settings to store whenever changed so api builder can read them
    useEffect(() => {
        // store arbitrary keys via generic setter
        set('contextSynthesisTemperature' as any, synthTemp as any);
        set('contextSynthesisMaxOutputTokens' as any, synthMaxTokens as any);
        set('contextSynthesisInjectedBudget' as any, synthInjectedBudget as any);
        set('contextSynthesisStyle' as any, synthStyle as any);
    }, [synthTemp, synthMaxTokens, synthInjectedBudget, synthStyle]);

    // Effect to load sessions and LLM settings on component mount
    useEffect(() => {
        async function loadData() {
            try {
                const sessionsRes = await api.listSessions()
                setSessions(sessionsRes || [])

                set('settingsLoaded', true);

                // Load tool categories
                const categories = await api.getToolCategories();
                const catList = Array.isArray(categories) ? categories : [];
                setToolCategories(catList);


            } catch (e) {
                console.warn('Failed to load initial data', e)
            }
        }
        loadData()
    }, [])

    // Session Management Handlers
    const handleNewSession = () => {
        const store = useChatStore.getState()
        if (store.messages.length > store.lastSavedMessageCount && store.isSessionSaved) {
            if (!confirm('Are you sure you want to start a new session?')) {
                return
            }
        }
        store.resetSession()
    }

    // When a session is selected/changed, fetch its session-level settings including systemInstructions
    useEffect(() => {
        async function loadSessionLevelSettings() {
            if (!currentSessionId) return;
            try {
                const session = await api.getSession(currentSessionId);
                // If session contains a session-level systemInstructions value, populate settings store
                if (session?.systemInstructions !== undefined) {
                    set('systemInstructions', session.systemInstructions ?? '');
                }
                if (session?.customInstructions !== undefined) {
                    set('customInstructions', session.customInstructions ?? '');
                }
                // Restore agent role from session's ghost identity
                if (session?.currentGhostIdentity) {
                    const matched = AGENT_CONFIGS.find(a => a.role === session.currentGhostIdentity);
                    if (matched) {
                        set('selectedAgentRole', matched.key);
                        set('enabledCategories', matched.tools);
                    }
                }
                // Fetch linked collections for the session
                await useChatStore.getState().fetchLinkedCollections(currentSessionId);
            } catch (err) {
                console.warn('Failed to load session details for system instructions', err);
            }
        }
        loadSessionLevelSettings();
    }, [currentSessionId, set]);

    // Agent selection handler
    const handleAgentChange = async (newAgentKey: string) => {
        const agentConfig = getAgentConfigByKey(newAgentKey);
        if (!agentConfig) return;

        setAgentChanging(true);
        set('selectedAgentRole', newAgentKey);
        set('enabledCategories', agentConfig.tools);

        // Always compose the system prompt for the new agent role
        try {
            const custom = useSettingsStore.getState().customInstructions;
            const result = await api.composePrompt(agentConfig.role, custom || undefined);
            if (result.systemInstructions) {
                set('systemInstructions', result.systemInstructions);
            }

            // Also persist to session if we have an active session
            if (currentSessionId) {
                await api.changeSessionAgent(
                    currentSessionId,
                    agentConfig.role,
                    custom || undefined
                );
            }
        } catch (err) {
            console.warn('Failed to compose agent prompt', err);
        }
        setAgentChanging(false);
    };

    const collapsibleHeaderStyle: React.CSSProperties = {
        display: 'flex',
        justifyContent: 'space-between',
        alignItems: 'center',
        cursor: 'pointer',
        userSelect: 'none',
        padding: '4px 0',
    };

    const nestedCollapsibleHeaderStyle: React.CSSProperties = {
        ...collapsibleHeaderStyle,
        paddingLeft: 16,
    };

    return (
        <div className="control-panel p-3">
            {/* Session Management */}
            <div className="d-flex justify-content-between">
                <h4>Session Management</h4>
                <button onClick={handleNewSession}>New Session</button>
                <button onClick={async () => {
                    const fetched = await api.listSessions()
                    setSessions(fetched || [])
                    setShowSessionList(true)
                }}>Load Session</button>
            </div>
            {showSessionList && <SessionList onClose={() => setShowSessionList(false)} />}

            <hr />

            {/* Agent Dropdown */}
            <div className="section">
                <h4>Agent</h4>
                <select
                    value={selectedAgentRole}
                    onChange={(e) => handleAgentChange(e.target.value)}
                    disabled={agentChanging}
                    style={{ width: '100%' }}
                >
                    {AGENT_CONFIGS.map((agent) => (
                        <option key={agent.key} value={agent.key}>{agent.label}</option>
                    ))}
                </select>
                {agentChanging && (
                    <div style={{ fontSize: 11, color: 'gray', marginTop: 4 }}>
                        Composing prompt...
                    </div>
                )}
                {(() => {
                    const cfg = getAgentConfigByKey(selectedAgentRole);
                    if (cfg && cfg.tools.length > 0) {
                        return (
                            <div style={{ fontSize: 11, color: 'gray', marginTop: 4 }}>
                                Tools: {cfg.tools.join(', ')}
                            </div>
                        );
                    }
                    return null;
                })()}
            </div>

            <hr />

            {/* Model Settings — collapsible, open by default */}
            <div className="section">
                <div style={collapsibleHeaderStyle} onClick={() => setModelSettingsOpen(!modelSettingsOpen)}>
                    <h4 style={{ margin: 0 }}>Model Settings</h4>
                    <span style={{ fontSize: 14, color: 'gray' }}>{modelSettingsOpen ? '▾' : '▸'}</span>
                </div>
                {modelSettingsOpen && (
                    <>
                        <div>
                            <label>Max Reply Tokens:</label>
                            <input
                                type="number"
                                min={100}
                                max={50000}
                                value={useSettingsStore.getState().chatMaxTokens ?? ''}
                                onChange={(e) => set('chatMaxTokens', e.target.value ? Number(e.target.value) : undefined)}
                                style={{width: 120}}
                            />
                            <div style={{fontSize: 12, color: 'gray'}}>
                                Controls maximum tokens the primary LLM may output for replies. Leave empty to use server default.
                            </div>
                        </div>

                        <div>
                            <label style={{ marginLeft: 12 }}>
                                <input type="checkbox" checked={useSettingsStore.getState().streamingMode ?? false} onChange={(e) => set('streamingMode' as any, e.target.checked as any)} />
                                Streaming Mode
                            </label>
                        </div>

                        <div>
                            <label style={{ marginLeft: 12 }}>
                                <input type="checkbox" checked={useSettingsStore.getState().ttsEnabled ?? false} onChange={(e) => set('ttsEnabled' as any, e.target.checked as any)} />
                                TTS + Avatar
                            </label>
                        </div>

                        <div style={{ marginTop: 12 }}>
                            <label style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                                <input
                                    type="checkbox"
                                    checked={enableThinking}
                                    onChange={(e) => set('enableThinking', e.target.checked)}
                                />
                                <strong>Enable Thinking (Reasoning)</strong>
                            </label>
                        </div>

                        {enableThinking && (
                            <div style={{ marginTop: 8, paddingLeft: 20 }}>
                                <label style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
                                    <span>Reasoning Budget Tokens:</span>
                                    <input
                                        type="number"
                                        min={0}
                                        max={16384}
                                        value={reasoningBudgetTokens ?? ''}
                                        onChange={(e) => set('reasoningBudgetTokens', e.target.value ? Number(e.target.value) : undefined)}
                                        style={{ width: 120 }}
                                        placeholder="e.g. 1024"
                                    />
                                    <span style={{ fontSize: 11, color: 'gray' }}>
                                        Limit thinking loops on the server. Leave blank for server default.
                                    </span>
                                </label>
                            </div>
                        )}

                        <div>
                            <label>Temperature: {temperature.toFixed(2)}</label>
                            <input type="range" min="0" max="2" step="0.01" value={temperature}
                                   onChange={(e) => set('temperature', Number(e.target.value))}/>
                        </div>

                        <div>
                            <label>Top P: {topP.toFixed(2)}</label>
                            <input type="range" min="0" max="1" step="0.01" value={topP}
                                   onChange={(e) => set('topP', Number(e.target.value))}/>
                        </div>

                        <div>
                            <label>Presence Penalty: {presencePenalty.toFixed(2)}</label>
                            <input type="range" min="0" max="2" step="0.01" value={presencePenalty}
                                   onChange={(e) => set('presencePenalty', Number(e.target.value))}/>
                        </div>

                        <div>
                            <label>Frequency Penalty: {frequencyPenalty.toFixed(2)}</label>
                            <input type="range" min="0" max="2" step="0.01" value={frequencyPenalty}
                                   onChange={(e) => set('frequencyPenalty', Number(e.target.value))}/>
                        </div>
                    </>
                )}
            </div>

            <hr />

            {/* System Instructions */}
            <div className="section">
                <h4>System Instructions</h4>
                <button onClick={() => setShowSystemInstructions(true)}>
                    Edit System Instructions
                </button>
                <div style={{ fontSize: 12, color: 'gray', marginTop: 6 }}>
                    Opens a modal showing the composed prompt (agent + custom + context) and lets you edit custom instructions.
                </div>
            </div>

            <hr />

            {/* Advanced Settings — collapsible, closed by default */}
            <div className="section">
                <div style={collapsibleHeaderStyle} onClick={() => setAdvancedSettingsOpen(!advancedSettingsOpen)}>
                    <h4 style={{ margin: 0 }}>Advanced Settings</h4>
                    <span style={{ fontSize: 14, color: 'gray' }}>{advancedSettingsOpen ? '▾' : '▸'}</span>
                </div>
                {advancedSettingsOpen && (
                    <>
                        {/* Developer Mode */}
                        <div style={{ marginBottom: 8 }}>
                            <label>
                                <input type="checkbox" checked={developerMode} onChange={toggleDeveloperMode} />
                                Developer Mode
                            </label>
                        </div>

                        {/* Disable Tool Persistence */}
                        <div style={{ marginBottom: 8 }}>
                            <label>
                                <input type="checkbox" checked={useSettingsStore.getState().disableToolPersistence ?? false}
                                    onChange={(e) => set('disableToolPersistence' as any, e.target.checked as any)} />
                                Disable Tool Persistence
                            </label>
                            <div style={{ fontSize: 11, color: 'gray', marginTop: 2, paddingLeft: 18 }}>
                                When checked, tool call results won't be included in the model's context for follow-up turns.
                            </div>
                        </div>

                        {/* Auto Compact */}
                        <div style={{ marginBottom: 8 }}>
                            <label>
                                <input type="checkbox" checked={useSettingsStore.getState().autoCompact ?? false}
                                    onChange={(e) => set('autoCompact' as any, e.target.checked as any)} />
                                Auto Compact
                            </label>
                            <div style={{ fontSize: 11, color: 'gray', marginTop: 2, paddingLeft: 18 }}>
                                When context exceeds 85k tokens, the LLM summarizes the conversation to reclaim space.
                            </div>
                        </div>

                        {/* Tool Categories — nested collapsible, closed by default */}
                        <div>
                            <div style={nestedCollapsibleHeaderStyle} onClick={() => setToolCategoriesOpen(!toolCategoriesOpen)}>
                                <strong style={{ fontSize: 13 }}>Tool Categories</strong>
                                <span style={{ fontSize: 13, color: 'gray' }}>{toolCategoriesOpen ? '▾' : '▸'}</span>
                            </div>
                            {toolCategoriesOpen && (
                                <div style={{ paddingLeft: 16 }}>
                                    {toolCategories.length === 0 ? (
                                        <span style={{ fontSize: 12, color: 'gray' }}>Loading...</span>
                                    ) : (
                                        toolCategories.map(cat => {
                                            const checked = enabledCategories.includes(cat.category);
                                            return (
                                                <div key={cat.category} style={{ marginBottom: 4 }}>
                                                    <label style={{ display: 'flex', alignItems: 'flex-start', gap: 6 }}>
                                                        <input
                                                            type="checkbox"
                                                            checked={checked}
                                                            onChange={() => toggleCategory(cat.category)}
                                                        />
                                                        <div>
                                                            <strong>{cat.category}</strong>
                                                            <span style={{ marginLeft: 6, fontSize: 11, color: 'gray' }}>({cat.tools.length} tools)</span>
                                                            <div style={{ fontSize: 11, color: 'gray' }}>{cat.description}</div>
                                                        </div>
                                                    </label>
                                                </div>
                                            );
                                        })
                                    )}
                                    <div style={{ fontSize: 11, color: 'gray', marginTop: 6 }}>
                                        Check categories to enable their tools. All unchecked = no tools.
                                    </div>
                                </div>
                            )}
                        </div>

                        {/* Context Synthesis & Injection — nested collapsible, closed by default */}
                        <div>
                            <div style={nestedCollapsibleHeaderStyle} onClick={() => setContextSynthesisOpen(!contextSynthesisOpen)}>
                                <strong style={{ fontSize: 13 }}>Context Synthesis & Injection</strong>
                                <span style={{ fontSize: 13, color: 'gray' }}>{contextSynthesisOpen ? '▾' : '▸'}</span>
                            </div>
                            {contextSynthesisOpen && (
                                <div style={{ paddingLeft: 16 }}>
                                    <div style={{marginBottom: 6}}>
                                        <button onClick={() => setShowCollectionManager(true)}>Manage Collection</button>
                                    </div>
                                    <div>
                                        <label>Min Relevance Score: {minRelevanceScore.toFixed(2)}</label>
                                        <input type="range" min="0" max="1" step="0.01" value={minRelevanceScore}
                                               onChange={(e) => set('minRelevanceScore', Number(e.target.value))}/>
                                    </div>
                                    <div>
                                        <label> Synthesis Temperature: {synthTemp.toFixed(2)}</label>
                                        <input type="range" min="0" max="1" step="0.01" value={synthTemp}
                                               onChange={(e) => setSynthTemp(Number(e.target.value))}/>
                                    </div>
                                    <div>
                                        <label> Max Synthesis Tokens: </label>
                                        <input type="number" min={64} max={5000} value={synthMaxTokens}
                                               onChange={(e) => setSynthMaxTokens(Number(e.target.value))}/>
                                    </div>
                                    <div>
                                        <label> Injected Context Token Budget (optional): </label>
                                        <input type="number" min={0} max={5000} value={synthInjectedBudget ?? ''} onChange={(e) => setSynthInjectedBudget(e.target.value ? Number(e.target.value) : undefined)} />
                                    </div>
                                    <div>
                                        <label> Style: </label>
                                        <select value={synthStyle} onChange={(e) => setSynthStyle(e.target.value)}>
                                            <option value="concise">Concise</option>
                                            <option value="detailed">Detailed</option>
                                            <option value="bullet">Bulleted</option>
                                        </select>
                                    </div>
                                </div>
                            )}
                        </div>
                    </>
                )}
            </div>

            <CollectionManagerModal
                show={showCollectionManager}
                onClose={() => setShowCollectionManager(false)}
                currentSessionId={currentSessionId}
            />
            <SystemInstructionsModal
                show={showSystemInstructions}
                onClose={() => setShowSystemInstructions(false)}
            />
        </div>
    )
}
