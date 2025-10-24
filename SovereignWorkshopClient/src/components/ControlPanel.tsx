// TypeScript / React (tsx)
import React, { useEffect, useState } from 'react'
import { useChatStore } from '../store/chatStore'
import { mapDtoToUi } from '../types/mappers'
import { useSettingsStore, SafetySetting } from '../store/settingsStore'
import * as api from '../services/api'
import { SessionList } from './SessionList'

// Minimal session type (adapt as needed)
type SessionSummary = { id: string; name: string; createdUtc: string }

import { useChatStore } from '../store/chatStore'
import { SessionList } from './SessionList'
import { api } from '../services/api'
import { useSettingsStore } from '../store/settingsStore'

export const ControlPanel: React.FC = () => {
    const { currentSessionId, isSessionSaved, messages, lastSavedMessageCount } = useChatStore()
    const [showSessionList, setShowSessionList] = useState(false)
    const [sessions, setSessions] = useState<{ id: string; name: string }[]>([])
    const { developerMode, toggleDeveloperMode } = useSettingsStore()

    const handleSaveSession = async () => {
        const store = useChatStore.getState()
        if (!store.isSessionSaved || !store.currentSessionId) {
            // If session is not saved, or has no ID, we must "Save As"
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
            // Otherwise, just save the delta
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
        store.reset() // Resets the store to its initial state for a new session
    }


    return (
        <div className="control-panel p-3">
            <div className="d-flex justify-content-between">
                <button onClick={handleNewSession}>New Session</button>
                <button onClick={handleSaveSession} disabled={messages.length === lastSavedMessageCount && isSessionSaved}>
                    Save Session
                </button>
                <button onClick={async () => {
                    // Save As: create a new server session and append all current messages
                    const store = useChatStore.getState()
                    const name = prompt('Enter a name for the new session:', store.sessionName)
                    if (name) {
                        try {
                            const newId = await store.createAndSaveSessionFromCurrent(name)
                            if (newId) {
                                // refresh sessions list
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
            {showSessionList && <SessionList sessions={sessions} onSelect={() => setShowSessionList(false)} />}
        </div>
    )
}
    // Local UI state for session list drawer
    const [showSessionList, setShowSessionList] = useState(false)
    
    const {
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

    const [sessions, setSessions] = useState<SessionSummary[]>([])
    const [genesisContent, setGenesisContent] = useState<string>('')
    const [systemInstructions, setSystemInstructions] = useState<string>('')
    const [codexViewer, setCodexViewer] = useState<string>('')

    useEffect(() => {
        // load sessions list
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

    async function handleCreateSession() {
        try {
            const created = await api.createSession('New session')
            setSessions((s) => [created, ...s])
        } catch (e) {
            console.error(e)
            alert('Failed to create session')
        }
    }

    async function handleLoadSession(id?: string) {
        if (!id) return
        try {
            const dto = await api.getSession(id)
            // hydrate in-local placeholders
            setGenesisContent(dto.sessionData.genesisBlockContent ?? '')
            setSystemInstructions(dto.sessionData.currentGhostIdentity ?? systemInstructions)
            // apply settings from session if present (temperature, topP, selectedModel, etc)
            if (dto.sessionData.temperature != null) set('temperature', dto.sessionData.temperature)
            if (dto.sessionData.topP != null) set('topP', dto.sessionData.topP)
            if (dto.sessionData.selectedModel) set('selectedModel', dto.sessionData.selectedModel)
            if (dto.sessionData.currentGhostIdentity) set('currentGhostIdentity', dto.sessionData.currentGhostIdentity)
            // messages and other fields can be handled elsewhere
        } catch (e) {
            console.error('load session', e)
            alert('Failed to load session')
        }
    }

    async function handleSaveSessionAs() {
        // For demo: create a new session from current minimal client state
        try {
            const created = await api.createSession('Saved from client')
            // call server to append messages or save sessionData if server exposes an endpoint
            // This example only demonstrates creation
            alert(`Created session ${created.id}`)
        } catch (e) {
            console.error(e)
            alert('Failed to save session')
        }
    }

    const handleRefreshModels = async () => {
        // Example: ask server for model list if you have such endpoint; else simulate
        try {
            // imagine /api/Models -> returns string[]
            // const models = await api.listModels()
            // updateAvailableModels(models)
            // fallback: shuffle existing list for demo
            updateAvailableModels([...availableModels])
        } catch (e) {
            console.warn('refresh models failed', e)
        }
    }

    return (
        <div className="control-panel">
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
                                    // local edit: modify directly in store for demo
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
                <h4>Session Management</h4>
                <div style={{ color: 'gray' }}>{useChatStore.getState().isSessionSaved ? 'Saved on server' : 'Ephemeral / Unsaved'}</div>
                <div style={{ display: 'flex', gap: 8, marginTop: 6 }}>
                    <button onClick={async () => {
                        // New session: reset local ephemeral session and clear persisted id
                        useChatStore.getState().resetSession()
                        try { localStorage.removeItem('currentChatSessionId') } catch {}
                        // refresh sessions list
                        try {
                            const fetched = await api.listSessions()
                            setSessions(fetched || [])
                        } catch {}
                    }}>New Session</button>
                    <button onClick={() => setShowSessionList(true)}>Load Session...</button>
                    <button onClick={async () => {
                        // Save As: create a new server session and append all current messages
                        const store = useChatStore.getState()
                        const name = prompt('Enter a name for the new session:', store.sessionName)
                        if (name) {
                            try {
                                const newId = await store.createAndSaveSessionFromCurrent(name)
                                if (newId) {
                                    // refresh sessions list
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
                </div>
                <div style={{ marginTop: 8 }}>
                    <div style={{ fontWeight: 'bold', display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                        <span>Sessions</span>
                        <button onClick={async () => {
                            try {
                                const fetched = await api.listSessions()
                                setSessions(fetched || [])
                            } catch (e) { console.warn('refresh sessions', e) }
                        }}>Refresh</button>
                    </div>
                    <ul>
                        {sessions.map(s => (
                            <li key={s.id} style={{ display: 'flex', gap: 8, alignItems: 'center', marginTop: 6 }}>
                                <span style={{ cursor: 'pointer', flex: 1 }} onClick={async () => {
                                    // load and hydrate into chat store (reuses same logic as SessionList)
                                    try {
                                        const dto = await api.getSession(s.id)
                                        const store = useChatStore.getState()
                                        store.setCurrentSessionId(dto.id)
                                        store.setMessages(dto.messages.map(mapDtoToUi))
                                        store.setIsSessionSaved(true)
                                        store.setSessionName(dto.name || `Session ${dto.id.substring(0,8)}`)
                                        try { localStorage.setItem('currentChatSessionId', dto.id) } catch {}
                                        store.setLastSavedMessageCount(dto.messages.length)
                                        setShowSessionList(false)
                                    } catch (e) {
                                        console.error('Failed to load session', e)
                                        alert('Failed to load session')
                                    }
                                }}>{s.name} <small style={{ color: 'gray' }}>({new Date(s.createdUtc).toLocaleDateString()})</small></span>
                                <button onClick={async () => {
                                    if (!window.confirm('Delete this session?')) return
                                    try {
                                        await api.deleteSession(s.id)
                                        setSessions(prev => prev.filter(x => x.id !== s.id))
                                        // if user deleted the currently loaded session, reset
                                        const store = useChatStore.getState()
                                        if (store.currentSessionId === s.id) {
                                            store.resetSession()
                                            try { localStorage.removeItem('currentChatSessionId') } catch {}
                                        }
                                    } catch (e) {
                                        console.error('delete failed', e)
                                        alert('Failed to delete session')
                                    }
                                }}>Delete</button>
                            </li>
                        ))}
                    </ul>
                </div>
                {/* SessionList drawer: render existing SessionList component as a drawer/modal if needed */}
                {showSessionList && <SessionList onClose={() => setShowSessionList(false)} />}
            </div>


            <div className="section">
                <h4>Codex Viewer</h4>
                <textarea value={codexViewer} readOnly rows={6} style={{ width: '100%', background: '#2f2f34', color: '#f7f7f7', fontFamily: 'Consolas' }} />
            </div>
        </div>
    )
}