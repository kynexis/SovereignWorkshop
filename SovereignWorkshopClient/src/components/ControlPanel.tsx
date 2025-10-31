import React, { useEffect, useState, useRef } from 'react'
import { useChatStore } from '../store/chatStore'
import { useSettingsStore } from '../store/settingsStore'
import * as api from '../services/api'
import { SessionList } from './SessionList'
import { SessionSummary } from '../types/chat'
import { CodexManagerModal } from './CodexManagerModal';

export const ControlPanel: React.FC = () => {
    // Hooks for chat and session state
    const { messages, lastSavedMessageCount, isSessionSaved, currentSessionId, codexContent, setCodexContent } = useChatStore()
    const [showSessionList, setShowSessionList] = useState(false)
    const [showCodexManager, setShowCodexManager] = useState(false);
    const [sessions, setSessions] = useState<SessionSummary[]>([]);

    // Hooks for settings state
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
        
        // Gemini API settings
        isGeminiEnabled,
        useGoogleSearch,
        useCodeExecution,
        useGrounding,
        useRealtime,
        useUrlContext,
        useComputerUse,
        useFileSearch,
        safetySettings,
        lastSafetyAddError,
        addSafetySetting,
        removeSafetySetting,
        
    } = useSettingsStore()

    // Local state for UI elements
    // const [systemInstructions, setSystemInstructions] = useState<string>('')

    const handleSaveSession = async () => {
        if (!currentSessionId) return;
        const store = useChatStore.getState();
        const settings = useSettingsStore.getState();
        try {
            await api.updateSessionMetadata(currentSessionId, store.sessionName, settings.currentGhostIdentity);
            store.setIsSessionSaved(true);
            store.setLastSavedMessageCount(store.messages.length);
        } catch (e) {
            console.error('Failed to save session', e);
        }
    };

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
            if (!confirm('You have unsaved changes that will be lost. Are you sure you want to start a new session?')) {
                return
            }
        }
        store.resetSession()
    }



    return (
        <div className="control-panel p-3">
            {/* --- Top-level Session Controls --- */}
            <div className="d-flex justify-content-between">
                <button onClick={handleNewSession}>New Session</button>
                <button onClick={async () => {
                    const fetched = await api.listSessions()
                    setSessions(fetched || [])
                    setShowSessionList(true)
                }}>Load Session</button>
            </div>
            <div className="mt-3">
                <label>
                    <input type="checkbox" checked={developerMode} onChange={toggleDeveloperMode} />
                    Developer Mode
                </label>
            </div>
            {showSessionList && <SessionList onClose={() => setShowSessionList(false)} />}

            <hr />

            {/* --- Scaffolding UI --- */}
            <div className="section">
                <h4>Ghost Constitution</h4>
                <label><input type="checkbox" /> Execute Safe Commands</label><br/>
                <label><input type="checkbox" /> Read Project Files</label><br/>
                <label><input type="checkbox" /> Edit Project Files</label>
            </div>

            <hr/>

            <div className="section">
                <div style={{ marginBottom: 6 }}>
                    <button onClick={() => setShowCodexManager(true)}>Manage Codex</button>
                </div>

                <div>
                    <label><strong>Active Model:</strong></label>
                    <div style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
                        <span>{activeModelName}</span>
                    </div>
                </div>

                <div>
                    <label>Temperature: {temperature.toFixed(2)}</label>
                    <input type="range" min="0" max="2" step="0.01" value={temperature} onChange={(e) => set('temperature', Number(e.target.value))} />
                </div>

                <div>
                    <label>Top P: {topP.toFixed(2)}</label>
                    <input type="range" min="0" max="1" step="0.01" value={topP} onChange={(e) => set('topP', Number(e.target.value))} />
                </div>

                <div>
                    <label>Presence Penalty: {presencePenalty.toFixed(2)}</label>
                    <input type="range" min="0" max="2" step="0.01" value={presencePenalty} onChange={(e) => set('presencePenalty', Number(e.target.value))} />
                </div>

                <div>
                    <label>Frequency Penalty: {frequencyPenalty.toFixed(2)}</label>
                    <input type="range" min="0" max="2" step="0.01" value={frequencyPenalty} onChange={(e) => set('frequencyPenalty', Number(e.target.value))} />
                </div>

                <div>
                    <label>Min Relevance Score: {minRelevanceScore.toFixed(2)}</label>
                    <input type="range" min="0" max="1" step="0.01" value={minRelevanceScore} onChange={(e) => set('minRelevanceScore', Number(e.target.value))} />
                </div>
            </div>

            {isGeminiEnabled && (
                <div className="section">
                    <h4>Gemini / Tooling</h4>
                    <label><input type="checkbox" checked={useGoogleSearch} onChange={(e) => set('useGoogleSearch', e.target.checked)} /> Enable Google Search</label><br/>
                    <label><input type="checkbox" checked={useCodeExecution} onChange={(e) => set('useCodeExecution', e.target.checked)} /> Enable Code Execution</label><br/>
                    <label><input type="checkbox" checked={useGrounding} onChange={(e) => set('useGrounding', e.target.checked)} /> Use Grounding (retrieval)</label><br/>
                    <label><input type="checkbox" checked={useRealtime} onChange={(e) => set('useRealtime', e.target.checked)} /> Use Realtime / Streaming</label><br/>
                    <label><input type="checkbox" checked={useUrlContext} onChange={(e) => set('useUrlContext', e.target.checked)} /> Use URL Context</label><br/>
                    <label><input type="checkbox" checked={useComputerUse} onChange={(e) => set('useComputerUse', e.target.checked)} /> Use Computer Use</label><br/>
                    <label><input type="checkbox" checked={useFileSearch} onChange={(e) => set('useFileSearch', e.target.checked)} /> Use File Search</label>

                    <div style={{ marginTop: 8 }}>
                        <div style={{ fontWeight: 'bold' }}>Safety Settings</div>
                        <div style={{ color: 'gray', fontSize: 12 }}>Configure per-category safety thresholds.</div>
                        <div style={{ color: 'orangered' }}>{lastSafetyAddError}</div>
                        <div>
                            <button onClick={() => addSafetySetting()}>Add Safety Setting</button>
                        </div>
                        <div>
                            {safetySettings.map((s) => (
                                <div key={s.id} style={{ display: 'flex', gap: 8, alignItems: 'center', marginTop: 6 }}>
                                    <input value={s.category} onChange={(e) => {
                                        const arr = safetySettings.map(x => x.id === s.id ? { ...x, category: e.target.value } : x)
                                        set('safetySettings' as any, arr as any)
                                    }} />
                                    <select value={s.threshold} onChange={(e) => {
                                        const arr = safetySettings.map(x => x.id === s.id ? { ...x, threshold: e.target.value } : x)
                                        set('safetySettings' as any, arr as any)
                                    }}>
                                        <option>Warn</option>
                                        <option>Block</option>
                                        <option>Allow</option>
                                    </select>
                                    <button onClick={() => removeSafetySetting(s.id)}>Remove</button>
                                </div>
                            ))}
                        </div>
                    </div>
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

                                Instructions provided here are sent with every message to guide the Ghost's immediate task.

                            </div>

                        </div>

            

            <CodexManagerModal 
                show={showCodexManager} 
                onClose={() => setShowCodexManager(false)} 
                currentSessionId={currentSessionId} 
                currentSessionCodexCollectionName={sessions.find(s => s.id === currentSessionId)?.codexCollectionName || null}
            />

                    </div>
    )
}
