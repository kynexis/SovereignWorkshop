import React, { useEffect, useState, useRef } from 'react'
import { useChatStore } from '../store/chatStore'
import { useSettingsStore } from '../store/settingsStore'
import { useGeminiStore } from '../store/geminiStore'
import * as api from '../services/api'
import { SessionList } from './SessionList'
import { SessionSummary } from '../types/chat'
import { CodexManagerModal } from './CodexManagerModal';

export const ControlPanel: React.FC = () => {
    // Hooks for chat and session state
    const { messages, lastSavedMessageCount, isSessionSaved, currentSessionId, codexContent, setCodexContent, updateSessionSystemInstructions } = useChatStore()
    const [showSessionList, setShowSessionList] = useState(false)
    const [showCodexManager, setShowCodexManager] = useState(false);
    const [sessions, setSessions] = useState<SessionSummary[]>([]);
    const [mode, setMode] = useState<string>('Mode1');

    // 1. Destructure the properties from useSettingsStore:
    const {
        temperature,
        topP,
        presencePenalty,
        frequencyPenalty,
        minRelevanceScore,
        currentGhostIdentity,
        availableGhostIdentities,
        activeModelName,
        developerMode,
        toggleDeveloperMode,
        systemInstructions,
        set,
        enableThinking,
        reasoningBudgetTokens,
        isGeminiEnabled: legacyFlag,
        isVertexAiEnabled: legacyFlag2
    } = useSettingsStore()

    // Use gemini store for vendor/tool flags
    const {
        isVertexAiEnabled,
        isGeminiEnabled,
        useGoogleSearch,
        useCodeExecution,
        useGrounding,
        useRealtime,
        useUrlContext,
        useComputerUse,
        useFileSearch,
        set: setGemini
    } = useGeminiStore()

    // Local state for UI elements
    // const [systemInstructions, setSystemInstructions] = useState<string>('')

    // Local state for context synthesis UI (persist briefly into settings store)
    const [synthTemp, setSynthTemp] = useState<number>((useSettingsStore.getState() as any).contextSynthesisTemperature ?? 0.15);
    const [synthMaxTokens, setSynthMaxTokens] = useState<number>((useSettingsStore.getState() as any).contextSynthesisMaxOutputTokens ?? 1500);
    const [synthInjectedBudget, setSynthInjectedBudget] = useState<number | undefined>((useSettingsStore.getState() as any).contextSynthesisInjectedBudget ?? undefined);
    const [synthStyle, setSynthStyle] = useState<string>((useSettingsStore.getState() as any).contextSynthesisStyle ?? 'concise');
    
    // Mode switching logic
    useEffect(() => {
        async function loadMode() {
            try {
                const m = await api.getWorkshopMode();
                setMode(m ?? 'Mode1');
            } catch (e) {
                console.warn('Failed to load workshop mode', e);
            }
        }
        loadMode();
    }, []);

    const handleModeChange = async (newMode: string) => {
        try {
            const updated = await api.setWorkshopMode(newMode);
            setMode(updated);
            // Optionally persist to settings store:
            // set('activeWorkshopMode', updated);
        } catch (e) {
            console.error('Failed to set workshop mode', e);
            alert('Failed to set mode');
        }
    }
    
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

                const llmSettingsRes = await api.getLlmSettings();
                set('activeModelName', llmSettingsRes.ActiveModelName);
                set('isGeminiEnabled', llmSettingsRes.UseGemini);
                set('settingsLoaded', true);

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
                // Fetch linked collections for the session
                await useChatStore.getState().fetchLinkedCollections(currentSessionId);
            } catch (err) {
                console.warn('Failed to load session details for system instructions', err);
            }
        }
        loadSessionLevelSettings();
    }, [currentSessionId, set]);

    return (
        <div className="control-panel p-3">
            <div className="mt-3">
                <label>
                    <input type="checkbox" checked={developerMode} onChange={toggleDeveloperMode} />
                    Developer Mode
                </label>
            </div>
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
            
            <div className="section">
                <h4>Ghost Constitution</h4>
                <label><input type="checkbox" /> Execute Safe Commands</label><br/>
                <label><input type="checkbox" /> Read Project Files</label><br/>
                <label><input type="checkbox" /> Edit Project Files</label>
            </div>

            <hr/>

            <div className="section">
                <h4>Operational Mode</h4>
                <select value={mode} onChange={(e) => handleModeChange(e.target.value)}>
                    <option value="Mode1">Mode 1 — Strategist (no illuminator)</option>
                    <option value="Mode2">Mode 2 — Artificer/Observer (no illuminator)</option>
                    <option value="Mode3">Mode 3 — Distributed / Remote Illuminator</option>
                </select>
                <div style={{ fontSize: 12, color: 'gray', marginTop: 6 }}>
                    Mode 3 will enable remote illuminator flow (AttachmentProcessor may upload to Illuminator).
                </div>
            </div>
            
            <hr/>

            <div className="section">
                <div>
                    <label><strong>Active Model:</strong></label>
                    <div style={{display: 'flex', gap: 8, alignItems: 'center', marginBottom: 8}}>
                        <span>{activeModelName}</span>
                    </div>
                </div>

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
                
            </div>

            <div className="section">
                <h4>Context Synthesis & Injection</h4>
                <div style={{marginBottom: 6}}>
                    <button onClick={() => setShowCodexManager(true)}>Manage Codex</button>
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

            {(isGeminiEnabled || isVertexAiEnabled) && (
                <div className="section">
                    <h4>Gemini / Tooling</h4>
                    <label><input type="checkbox" checked={useGoogleSearch} onChange={(e) => setGemini('useGoogleSearch', e.target.checked)} /> Enable Google Search</label><br/>
                    <label><input type="checkbox" checked={useCodeExecution} onChange={(e) => setGemini('useCodeExecution', e.target.checked)} /> Enable Code Execution</label><br/>
                    <label><input type="checkbox" checked={useGrounding} onChange={(e) => setGemini('useGrounding', e.target.checked)} /> Use Grounding (retrieval)</label><br/>
                    <label><input type="checkbox" checked={useRealtime} onChange={(e) => setGemini('useRealtime', e.target.checked)} /> Use Realtime / Streaming</label><br/>
                    <label><input type="checkbox" checked={useUrlContext} onChange={(e) => setGemini('useUrlContext', e.target.checked)} /> Use URL Context</label><br/>
                    <label><input type="checkbox" checked={useComputerUse} onChange={(e) => setGemini('useComputerUse', e.target.checked)} /> Use Computer Use</label><br/>
                    <label><input type="checkbox" checked={useFileSearch} onChange={(e) => setGemini('useFileSearch', e.target.checked)} /> Use File Search</label>
                </div>
            )}

            <div className="section">
                <h4>Ghost Identity</h4>
                <select value={currentGhostIdentity} onChange={(e) => set('currentGhostIdentity', e.target.value)}>
                    {availableGhostIdentities.map((g) => <option key={g} value={g}>{g}</option>)}
                </select>
            </div>

                        <div className="section">

                            <h4>System Instructions (Mission Briefing)</h4>

                            <textarea value={systemInstructions} onChange={(e) => set('systemInstructions', e.target.value)} rows={6} style={{ width: '100%' }} />

                            <div style={{ fontSize: 12, color: 'gray', marginTop: 6 }}>

                                Instructions provided here will be sent with the next message and saved to the session automatically.

                            </div>

                        </div>

            

            <CodexManagerModal 
                show={showCodexManager} 
                onClose={() => setShowCodexManager(false)} 
                currentSessionId={currentSessionId}
            />

                    </div>
    )
}
