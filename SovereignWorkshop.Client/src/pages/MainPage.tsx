import React, { useEffect } from 'react'
import Chat from '../components/Chat'
import { ControlPanel } from '../components/ControlPanel'
import { TwoColumnLayout } from '../components/TwoColumnLayout'
import { TerminalPanel } from '../components/TerminalPanel'
import { useTerminalStore } from '../store/terminalStore'

export default function MainPage() {
    const toggle = useTerminalStore(state => state.toggle)

    useEffect(() => {
        const handleKeyDown = (e: KeyboardEvent) => {
            if (e.ctrlKey && e.key === '~') {
                e.preventDefault()
                toggle()
            }
        }
        window.addEventListener('keydown', handleKeyDown)
        return () => window.removeEventListener('keydown', handleKeyDown)
    }, [toggle])

    return (
        <TwoColumnLayout
            left={<ControlPanel />}
            right={<Chat />}
            overlay={<TerminalPanel />}
        />
    )
}