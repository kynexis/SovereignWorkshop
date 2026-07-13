import React, { useRef, useState, useEffect, useCallback } from 'react'
import { useTerminalStore } from '../../store/terminalStore'
import { XtermTerminal } from './XtermTerminal'
import './TerminalPanel.css'

export const TerminalPanel: React.FC = () => {
    const isOpen = useTerminalStore(state => state.isOpen)
    const notification = useTerminalStore(state => state.notification)
    const hasUnread = useTerminalStore(state => state.hasUnreadNotification)
    const setOpen = useTerminalStore(state => state.setOpen)
    const clearUnread = useTerminalStore(state => state.clearUnreadNotification)
    const width = useTerminalStore(state => state.width)
    const setWidth = useTerminalStore(state => state.setWidth)

    useEffect(() => {
        if (isOpen && hasUnread) {
            clearUnread()
        }
    }, [isOpen, hasUnread, clearUnread])

    const [isDragging, setIsDragging] = useState(false)
    const dragStartRef = useRef(0)
    const startWidthRef = useRef(0)

    const handleDragStart = useCallback((e: React.MouseEvent) => {
        dragStartRef.current = e.clientX
        startWidthRef.current = width
        setIsDragging(true)
        e.preventDefault()
    }, [width])

    useEffect(() => {
        if (!isDragging) return

        const handleMouseMove = (e: MouseEvent) => {
            const deltaX = dragStartRef.current - e.clientX
            const newWidth = Math.max(300, Math.min(window.innerWidth - 100, startWidthRef.current + deltaX))
            setWidth(newWidth)
        }

        const handleMouseUp = () => {
            setIsDragging(false)
        }

        window.addEventListener('mousemove', handleMouseMove)
        window.addEventListener('mouseup', handleMouseUp)
        return () => {
            window.removeEventListener('mousemove', handleMouseMove)
            window.removeEventListener('mouseup', handleMouseUp)
        }
    }, [isDragging, setWidth])

    return (
        <>
            {hasUnread && !isOpen && (
                <div className="terminal-notification-badge" title="Terminal notification — press Ctrl+~ to open" />
            )}
            <div
                className={`terminal-panel ${isDragging ? 'is-dragging' : ''} ${!isOpen ? 'is-closed' : ''} ${notification && isOpen ? 'has-notification' : ''}`}
                style={{ width: `${width}px` }}
            >
            <div
                className="terminal-drag-handle"
                onMouseDown={isOpen ? handleDragStart : undefined}
            />
            <div className="terminal-header">
                <span className="terminal-title">Terminal</span>
                <div className="terminal-header-actions">
                    {notification && (
                        <span className="terminal-notification">{notification}</span>
                    )}
                    <button
                        className="terminal-close-btn"
                        onClick={() => setOpen(false)}
                        title="Close terminal"
                    >
                        &times;
                    </button>
                </div>
            </div>
            <div className="terminal-body">
                <XtermTerminal />
            </div>
        </div>
        </>
    )
}