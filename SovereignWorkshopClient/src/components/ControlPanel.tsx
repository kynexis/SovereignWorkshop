import React, { useEffect, useState } from 'react'
import { useChatStore } from '../store/chatStore'
import { useSettingsStore } from '../store/settingsStore'
import * as api from '../services/api'
import { SessionList } from './SessionList'
import { mapDtoToUi } from '../types/mappers'

type SessionSummary = { id: string; name: string; createdUtc: string }

export const ControlPanel: React.FC = () => {
    // Hooks for chat and session state
    const { messages, lastSavedMessageCount, isSessionSaved } = useChatStore()
    const [showSessionList, setShowSessionList] = useState(false)
    const [sessions, setSessions] = useState<SessionSummary[]>([])

    // Hooks for settings state
    const {
        developerMode,
        toggleDeveloperMode,
        temperature,
        topP,
        presencePenalty,
        frequencyPenalty,
        currentGhostIdentity,
        selectedModel,
        availableModels,
        availableGhostIdentities,
        useGoogleSearch,
        useCodeExecution,
        useGrounding,
        useRealtime,
        safetySettings,
        lastSafetyAddError,
        set,
        updateAvailableModels,
        addSafetySetting,
        removeSafetySetting,
    } = useSettingsStore()

    // Local state for UI elements
    const [genesisContent, setGenesisContent] = useState<string>('')
    const [systemInstructions, setSystemInstructions] = useState<string>('')
    const [codexViewer, setCodexViewer] = useState<string>('')

    // Effect to load sessions on component mount
    useEffect(() => {
        async function loadSessions() {
            try {
                const res = await api.listSessions()
                setSessions(res || [])
            } catch (e) {
                console.warn('Failed to list sessions', e)
            }
        }
        loadSessions()
    }, [])

    // Corrected Session Management Handlers
    const handleSaveSession = async () => {
        const store = useChatStore.getState()
        if (!store.isSessionSaved || !store.currentSessionId) {
            const name = prompt('Enter a name for the new session:', store.sessionName)
            if (name) {
                try {
                    await store.createAndSaveSessionFromCurrent(name)
                    alert('Session saved.')
                } catch (e) {
                    console.error('Save as failed', e)
                    alert('Failed to save session')
                }
            }
        } else {
            try {
                await store.saveSessionDelta()
                alert('Session progress saved.')
            } catch (e) {
                console.error('Save failed', e)
                alert('Failed to save session progress')
            }
        }
    }

    const handleNewSession = () => {
        const store = useChatStore.getState()
        if (store.messages.length > store.lastSavedMessageCount && store.isSessionSaved) {
            if (!confirm('You have unsaved changes that will be lost. Are you sure you want to start a new session?')) {
                return
            }
        }
        store.resetSession()
    }

    const handleRefreshModels = async () => {
        try {
            // Placeholder for fetching models from an API
            updateAvailableModels([...availableModels])
        } catch (e) {
            console.warn('refresh models failed', e)
        }
    }

    return (
        <div className="control-panel p-3">
            {/* --- Top-level Session Controls --- */}
            <div className="d-flex justify-content-between">
                <button onClick={handleNewSession}>New Session</button>
                <button onClick={handleSaveSession} disabled={messages.length === lastSavedMessageCount && isSessionSaved}>
                    Save Session
                </button>
                <button onClick={async () => {
                    const store = useChatStore.getState()
                    const name = prompt('Enter a name for the new session:', store.sessionName)
                    if (name) {
                        try {
                            const newId = await store.createAndSaveSessionFromCurrent(name)
                            if (newId) {
                                const fetched = await api.listSessions()
                                setSessions(fetched || [])
                                alert('Session saved.')
                            }
                        } catch (e) {
                            console.error('Save as failed', e)
                            alert('Failed to save session')
                        }
                    }
                }}>Save Session As...</button>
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
                    <div style={{ color: 'gray' }}>{genesisContent ? genesisContent.slice(0, 240) : 'Genesis block not loaded'}</div>
                    <button onClick={() => { /* open file dialog later */ }}>Load Genesis Block...</button>
                </div>

                <div>
                    <label><strong>Model:</strong></label>
                    <div style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
                        <select value={selectedModel} onChange={(e) => set('selectedModel', e.target.value)}>
                            {availableModels.map((m) => <option key={m} value={m}>{m}</option>)}
                        </select>
                        <button onClick={handleRefreshModels}>Refresh</button>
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
            </div>

            <div className="section">
                <h4>Gemini / Tooling</h4>
                <label><input type="checkbox" checked={useGoogleSearch} onChange={(e) => set('useGoogleSearch', e.target.checked)} /> Enable Google Search</label><br/>
                <label><input type="checkbox" checked={useCodeExecution} onChange={(e) => set('useCodeExecution', e.target.checked)} /> Enable Code Execution</label><br/>
                <label><input type="checkbox" checked={useGrounding} onChange={(e) => set('useGrounding', e.target.checked)} /> Use Grounding (retrieval)</label><br/>
                <label><input type="checkbox" checked={useRealtime} onChange={(e) => set('useRealtime', e.target.checked)} /> Use Realtime / Streaming</label>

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

            <div className="section">
                <h4>Ghost Identity</h4>
                <select value={currentGhostIdentity} onChange={(e) => set('currentGhostIdentity', e.target.value)}>
                    {availableGhostIdentities.map((g) => <option key={g} value={g}>{g}</option>)}
                </select>
            </div>

            <div className="section">
                <h4>System Instructions (Mission Briefing)</h4>
                <textarea value={systemInstructions} onChange={(e) => setSystemInstructions(e.target.value)} rows={6} style={{ width: '100%' }} />
                <div style={{ fontSize: 12, color: 'gray', marginTop: 6 }}>
                    Instructions provided here are sent with every message to guide the Ghost's immediate task.
                </div>
            </div>

            <div className="section">
                <h4>Codex Viewer</h4>
                <textarea value={codexViewer} readOnly rows={6} style={{ width: '100%', background: '#2f2f34', color: '#f7f7f7', fontFamily: 'Consolas' }} />
            </div>
        </div>
    )
}
