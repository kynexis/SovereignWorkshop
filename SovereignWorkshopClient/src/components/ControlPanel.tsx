// TypeScript / React (tsx)
import React, { useEffect, useState } from 'react'
import { useChatStore } from '../store/chatStore'
import { mapDtoToUi } from '../types/mappers'
import { useSettingsStore, SafetySetting } from '../store/settingsStore'
import * as api from '../services/api'
import { SessionList } from './SessionList'

// Minimal session type (adapt as needed)
type SessionSummary = { id: string; name: string; createdUtc: string }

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
        store.resetSession() // Resets the store to its initial state for a new session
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
            {showSessionList && <SessionList onClose={() => setShowSessionList(false)} />}
        </div>
    )
}