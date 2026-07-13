import React, { useEffect, useState, useRef } from 'react'
import { useChatStore } from '../../store/chatStore'
import { useSettingsStore, AGENT_CONFIGS, getAgentConfigByKey, getAgentConfigByRole } from '../../store/settingsStore'
import { listSessions, getSession, deleteSession, updateSessionMetadata } from '../../services/api'
import { mapDtoToUi } from '../../types/mappers'
import { SessionSummary } from '../../types/chat'

interface SessionListProps {
  onClose: () => void;
}

export const SessionList: React.FC<SessionListProps> = ({ onClose }) => {
    const [sessions, setSessions] = useState<SessionSummary[]>([])
    const [closing, setClosing] = useState(false) // closing animation state
    const listRef = useRef<HTMLUListElement | null>(null) // focus target
    const { setCurrentSessionId, setMessages, setIsSessionSaved, setSessionName, resetSession } = useChatStore()
    const { set: setSettings } = useSettingsStore() // Get the set function from settingsStore

    useEffect(() => {
        fetchSessions()

        // focus first item and enable Esc to close
        const handler = (e: KeyboardEvent) => {
            if (e.key === 'Escape') {
                setClosing(true)
                setTimeout(() => onClose(), 200)
            }
        }
        window.addEventListener('keydown', handler)
        // small delay so the element is mounted before focusing
        setTimeout(() => listRef.current?.querySelector('li')?.scrollIntoView({ block: 'nearest' }), 10)
        return () => {
            window.removeEventListener('keydown', handler)
        }
    }, [])

    const fetchSessions = async () => {
        try {
            const fetchedSessions = await listSessions()
            setSessions(fetchedSessions)
        } catch (e) {
            console.error('Failed to fetch sessions', e)
        }
    }

    const handleLoadSession = async (sessionId: string) => {
        try {
            const session = await getSession(sessionId)
            if (session) {
                const store = useChatStore.getState()
                store.setCurrentSessionId(session.id)
                store.setMessages(session.messages.map(mapDtoToUi))
                store.setIsSessionSaved(true)
                store.setSessionName(session.name || `Session ${session.id.substring(0, 8)}`)
                setSettings('systemInstructions', session.systemInstructions ?? '');
                setSettings('customInstructions', session.customInstructions ?? '');

                store.setLastSavedMessageCount(session.messages.length)

                // Restore agent role from session's ghost identity
                if (session.currentGhostIdentity) {
                    const matched = getAgentConfigByRole(session.currentGhostIdentity);
                    if (matched) {
                        setSettings('selectedAgentRole', matched.key);
                        setSettings('enabledCategories', matched.tools);
                    }
                }

                onClose() // Close the session list after loading
            }
        } catch (e) {
            console.error('Failed to load session', e)
            alert('Failed to load session')
        }
    }

    const handleDeleteSession = async (sessionId: string) => {
    if (window.confirm('Are you sure you want to delete this session?')) {
      try {
        await deleteSession(sessionId)
        await fetchSessions() // Refresh the list
        // If the deleted session was the current one, reset to a new ephemeral session
        if (useChatStore.getState().currentSessionId === sessionId) {
          resetSession()
        }
      } catch (e) {
        console.error('Failed to delete session', e)
        // Optionally, show an error message
      }
    }
  }

    const handleRenameSession = async (sessionId: string, currentName: string) => {
        const newName = prompt('Enter a new name for the session:', currentName);
        if (newName && newName !== currentName) {
            try {
                const { selectedAgentRole } = useSettingsStore.getState();
                const agentConfig = getAgentConfigByKey(selectedAgentRole);
                await updateSessionMetadata(sessionId, newName, agentConfig?.role ?? 'Assistant');
                await fetchSessions(); // Refresh the list to show the new name
                // If the renamed session is the current one, update the name in the chat store
                if (useChatStore.getState().currentSessionId === sessionId) {
                    useChatStore.getState().setSessionName(newName);
                }
            } catch (e) {
                console.error('Failed to rename session', e);
                alert('Failed to rename session');
            }
        }
    }

  return (
      <div className={`session-drawer ${closing ? 'closing' : ''}`} role="dialog" aria-modal="true" aria-labelledby="session-list-title">
          <h2 id="session-list-title" className="text-xl font-bold mb-4">Sessions</h2>
          <ul ref={listRef} className="flex-grow overflow-y-auto" tabIndex={0}>
      {sessions.map((session) => (
          <li key={session.id} className="flex justify-between items-center border-b py-2">
            <span className="cursor-pointer hover:text-blue-600" onClick={() => handleLoadSession(session.id)}>
              {session.name} ({new Date(session.createdUtc).toLocaleDateString()})
            </span>
            <div>
              <button
                onClick={() => handleRenameSession(session.id, session.name)}
                className="ml-2 px-2 py-1 bg-blue-500 text-white rounded hover:bg-blue-600"
              >
                Rename
              </button>
              <button
                onClick={() => handleDeleteSession(session.id)}
                className="ml-2 px-2 py-1 bg-red-500 text-white rounded hover:bg-red-600"
              >
                Delete
              </button>
            </div>
          </li>
        ))}
      </ul>
          <div style={{ display: 'flex', gap: 8 }}>
              <button onClick={() => { setClosing(true); setTimeout(() => onClose(), 200) }} className="mt-4 px-4 py-2 bg-gray-300 rounded hover:bg-gray-400">
                  Close
              </button>
              <button onClick={fetchSessions} className="mt-4 px-4 py-2 bg-gray-500 text-white rounded hover:bg-gray-600">
                  Refresh
              </button>
          </div>
      </div>
  )
}
